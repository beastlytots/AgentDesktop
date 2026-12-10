using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace AgentDesk
{
    /// <summary>
    /// Talks to any OpenAI-style /v1/chat/completions endpoint with streaming and function calling.
    /// Used for Poolside Laguna (inference.poolside.ai), Gemma via Ollama / LM Studio / vLLM,
    /// OpenRouter, NVIDIA NIM, etc.
    /// </summary>
    public class OpenAICompatibleProvider : IChatProvider
    {
        public ProviderConfig Config { get; }
        public bool SupportsNativeTools => true;

        public OpenAICompatibleProvider(ProviderConfig config) { Config = config; }

        public async Task<ChatResult> CompleteAsync(ChatRequest request, StreamHandlers stream, CancellationToken ct)
        {
            stream ??= new StreamHandlers();
            var url = Config.BaseUrl.TrimEnd('/') + "/chat/completions";
            var headers = new Dictionary<string, string>(Config.ExtraHeaders ?? new Dictionary<string, string>());
            var key = AppSettings.ResolveSecret(Config.ApiKey);
            if (!string.IsNullOrEmpty(key)) headers["Authorization"] = "Bearer " + key;

            var body = BuildBody(request);
            var result = new ChatResult();

            using (var req = Http.JsonRequest(HttpMethod.Post, url, body, headers, "text/event-stream, application/json"))
            using (var resp = await Http.Client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                await Http.EnsureOk(resp, Config.DisplayName);

                if (!Http.IsEventStream(resp))
                {
                    // Server ignored stream=true: parse a normal JSON completion.
                    var text = await resp.Content.ReadAsStringAsync();
                    ParseFullResponse(JObject.Parse(text), result, stream);
                    return result;
                }

                var content = new StringBuilder();
                var reasoning = new StringBuilder();
                var builders = new SortedDictionary<int, ToolCallBuilder>();

                using (var s = await resp.Content.ReadAsStreamAsync())
                {
                    await Sse.ReadAsync(s, (evt, data) =>
                    {
                        if (data.Trim() == "[DONE]") return false;
                        JObject chunk;
                        try { chunk = JObject.Parse(data); }
                        catch (JsonException) { return true; }

                        if (chunk["error"] != null)
                            throw new ProviderException($"{Config.DisplayName}: {Http.ExtractError(data)}");

                        ReadUsage(chunk["usage"] as JObject, result);

                        if (!(chunk["choices"] is JArray choices) || choices.Count == 0) return true;
                        var choice = choices[0];
                        var delta = choice["delta"] as JObject ?? choice["message"] as JObject;
                        if (delta != null)
                        {
                            var r = Str(delta["reasoning_content"]) ?? Str(delta["reasoning"]);
                            if (!string.IsNullOrEmpty(r)) { reasoning.Append(r); stream.Reason(r); }

                            var c = Str(delta["content"]);
                            if (!string.IsNullOrEmpty(c)) { content.Append(c); stream.Text(c); }

                            if (delta["tool_calls"] is JArray tcs)
                                foreach (var tc in tcs) MergeToolCallDelta(builders, tc);
                        }

                        var fr = Str(choice["finish_reason"]);
                        if (!string.IsNullOrEmpty(fr)) result.FinishReason = fr;
                        return true;
                    }, ct);
                }

                result.Content = content.ToString();
                result.Reasoning = reasoning.ToString();
                result.ToolCalls = builders.Values.Where(b => !string.IsNullOrEmpty(b.Name)).Select(b => b.Build()).ToList();
                return result;
            }
        }

        // ------------------------------------------------------------------ request

        JObject BuildBody(ChatRequest r)
        {
            var msgs = new JArray();
            var sys = r.SystemPrompt;
            bool fold = Config.FoldSystemIntoUser && !string.IsNullOrWhiteSpace(sys);
            bool folded = false;

            if (!string.IsNullOrWhiteSpace(sys) && !fold)
                msgs.Add(new JObject { ["role"] = "system", ["content"] = sys });

            var toolImages = new List<ChatImage>();
            for (int idx = 0; idx < r.Messages.Count; idx++)
            {
                var m = r.Messages[idx];
                switch (m.Role)
                {
                    case ChatRole.System:
                        msgs.Add(new JObject { ["role"] = "system", ["content"] = m.Content ?? "" });
                        break;

                    case ChatRole.User:
                        var text = m.Content ?? "";
                        if (fold && !folded) { text = sys + "\n\n---\n\n" + text; folded = true; }
                        msgs.Add(new JObject { ["role"] = "user", ["content"] = UserContent(text, m.Images) });
                        break;

                    case ChatRole.Assistant:
                        var a = new JObject { ["role"] = "assistant", ["content"] = m.Content ?? "" };
                        if (m.HasToolCalls)
                        {
                            a["tool_calls"] = new JArray(m.ToolCalls.Select(tc => new JObject
                            {
                                ["id"] = tc.Id,
                                ["type"] = "function",
                                ["function"] = new JObject { ["name"] = tc.Name, ["arguments"] = string.IsNullOrWhiteSpace(tc.ArgumentsJson) ? "{}" : tc.ArgumentsJson }
                            }));
                        }
                        msgs.Add(a);
                        break;

                    case ChatRole.Tool:
                        msgs.Add(new JObject { ["role"] = "tool", ["tool_call_id"] = m.ToolCallId ?? "", ["content"] = m.Content ?? "" });
                        if (m.HasImages) toolImages.AddRange(m.Images);
                        break;
                }

                // Tool messages can only hold text: images they returned go in one user message after the run of results.
                bool runEnds = m.Role == ChatRole.Tool && (idx + 1 >= r.Messages.Count || r.Messages[idx + 1].Role != ChatRole.Tool);
                if (runEnds && toolImages.Count > 0)
                {
                    msgs.Add(new JObject { ["role"] = "user", ["content"] = UserContent(ImageNote.ToolImages, toolImages) });
                    toolImages.Clear();
                }
            }

            var body = new JObject
            {
                ["model"] = Config.Model,
                ["messages"] = msgs,
                ["stream"] = true
            };
            if (Config.Temperature >= 0) body["temperature"] = Config.Temperature;
            if (Config.MaxTokens > 0) body["max_tokens"] = Config.MaxTokens;

            if (r.Tools != null && r.Tools.Count > 0)
            {
                body["tools"] = new JArray(r.Tools.Select(t => new JObject
                {
                    ["type"] = "function",
                    ["function"] = new JObject
                    {
                        ["name"] = t.Name,
                        ["description"] = t.Description ?? "",
                        ["parameters"] = SchemaUtil.ForOpenAI(t.InputSchema)
                    }
                }));
            }
            return body;
        }

        /// <summary>Plain string, or an array of text + image_url parts when the message has pictures.</summary>
        static JToken UserContent(string text, List<ChatImage> images)
        {
            if (images == null || images.Count == 0) return text ?? "";
            var parts = new JArray();
            if (!string.IsNullOrEmpty(text)) parts.Add(new JObject { ["type"] = "text", ["text"] = text });
            foreach (var img in images)
            {
                var url = ImageStore.DataUrl(img);
                if (url == null) { parts.Add(new JObject { ["type"] = "text", ["text"] = ImageNote.Missing(img) }); continue; }
                parts.Add(new JObject { ["type"] = "image_url", ["image_url"] = new JObject { ["url"] = url } });
            }
            if (parts.Count == 0) parts.Add(new JObject { ["type"] = "text", ["text"] = "" });
            return parts;
        }

        // ------------------------------------------------------------------ response

        void ParseFullResponse(JObject json, ChatResult result, StreamHandlers stream)
        {
            if (json["error"] != null) throw new ProviderException($"{Config.DisplayName}: {Http.ExtractError(json.ToString())}");
            ReadUsage(json["usage"] as JObject, result);
            var choice = (json["choices"] as JArray)?.FirstOrDefault();
            var msg = choice?["message"] as JObject;
            if (msg == null) return;

            result.Reasoning = Str(msg["reasoning_content"]) ?? Str(msg["reasoning"]) ?? "";
            result.Content = Str(msg["content"]) ?? "";
            result.FinishReason = Str(choice["finish_reason"]);
            stream.Reason(result.Reasoning);
            stream.Text(result.Content);

            if (msg["tool_calls"] is JArray tcs)
            {
                var builders = new SortedDictionary<int, ToolCallBuilder>();
                foreach (var tc in tcs) MergeToolCallDelta(builders, tc);
                result.ToolCalls = builders.Values.Where(b => !string.IsNullOrEmpty(b.Name)).Select(b => b.Build()).ToList();
            }
        }

        static void MergeToolCallDelta(SortedDictionary<int, ToolCallBuilder> builders, JToken tc)
        {
            var id = Str(tc["id"]);
            int index;
            if (tc["index"] != null && tc["index"].Type == JTokenType.Integer)
            {
                index = (int)tc["index"];
            }
            else
            {
                // Some servers omit "index": a new id means a new call, otherwise continue the last one.
                var existing = builders.FirstOrDefault(kv => id != null && kv.Value.Id == id);
                if (existing.Value != null) index = existing.Key;
                else if (id != null || builders.Count == 0) index = builders.Count;
                else index = builders.Keys.Max();
            }

            if (!builders.TryGetValue(index, out var b)) builders[index] = b = new ToolCallBuilder();
            if (!string.IsNullOrEmpty(id)) b.Id = id;

            var fn = tc["function"];
            if (fn != null)
            {
                var name = Str(fn["name"]);
                if (!string.IsNullOrEmpty(name)) b.Name = name;
                var args = fn["arguments"];
                if (args != null)
                {
                    if (args.Type == JTokenType.String) b.Args.Append((string)args);
                    else if (args.Type != JTokenType.Null) b.Args.Append(args.ToString(Formatting.None));
                }
            }
        }

        static void ReadUsage(JObject usage, ChatResult result)
        {
            if (usage == null) return;
            result.InputTokens = (int?)usage["prompt_tokens"] ?? result.InputTokens;
            result.OutputTokens = (int?)usage["completion_tokens"] ?? result.OutputTokens;
        }

        internal static string Str(JToken t) => t != null && t.Type == JTokenType.String ? (string)t : null;

        class ToolCallBuilder
        {
            public string Id;
            public string Name;
            public readonly StringBuilder Args = new StringBuilder();

            public ToolCall Build() => new ToolCall
            {
                Id = string.IsNullOrEmpty(Id) ? Ids.New("call_") : Id,
                Name = Name,
                ArgumentsJson = Args.Length == 0 ? "{}" : Args.ToString()
            };
        }
    }

    internal static class SchemaUtil
    {
        /// <summary>OpenAI-style "parameters": must be an object schema; drop "$schema".</summary>
        public static JObject ForOpenAI(JObject schema)
        {
            var s = schema != null ? (JObject)schema.DeepClone() : new JObject();
            s.Remove("$schema");
            if (s["type"] == null) s["type"] = "object";
            if (s["properties"] == null) s["properties"] = new JObject();
            return s;
        }

        static readonly HashSet<string> GeminiKeys = new HashSet<string>
        {
            "type", "description", "properties", "required", "items", "enum", "nullable",
            "format", "anyOf", "minimum", "maximum", "minItems", "maxItems", "minLength", "maxLength", "pattern"
        };

        /// <summary>
        /// Gemini's function "parameters" accepts only an OpenAPI subset. Remove unsupported keywords
        /// ($schema, additionalProperties, $ref, default, title...) and collapse ["string","null"] types.
        /// </summary>
        public static JObject ForGemini(JObject schema)
        {
            var cleaned = CleanGemini(schema ?? new JObject()) as JObject ?? new JObject();
            if (cleaned["type"] == null) cleaned["type"] = "object";
            if ((string)cleaned["type"] == "object" && (cleaned["properties"] as JObject)?.Count == 0)
            {
                // Gemini rejects OBJECT with empty properties: give it nothing instead.
                cleaned.Remove("properties");
            }
            return cleaned;
        }

        static JToken CleanGemini(JToken token)
        {
            if (!(token is JObject o)) return token?.DeepClone();
            var r = new JObject();
            foreach (var p in o.Properties())
            {
                if (!GeminiKeys.Contains(p.Name)) continue;
                switch (p.Name)
                {
                    case "type":
                        if (p.Value is JArray types)
                        {
                            var nonNull = types.Select(t => (string)t).Where(t => t != "null").ToList();
                            r["type"] = nonNull.FirstOrDefault() ?? "string";
                            if (types.Any(t => (string)t == "null")) r["nullable"] = true;
                        }
                        else r["type"] = p.Value.DeepClone();
                        break;
                    case "properties":
                        var props = new JObject();
                        if (p.Value is JObject po)
                            foreach (var pp in po.Properties()) props[pp.Name] = CleanGemini(pp.Value);
                        r["properties"] = props;
                        break;
                    case "items":
                        r["items"] = CleanGemini(p.Value);
                        break;
                    case "anyOf":
                        if (p.Value is JArray any)
                            r["anyOf"] = new JArray(any.Select(CleanGemini).Where(x => !(x is JObject jo && (string)jo["type"] == "null")));
                        break;
                    case "format":
                        var f = (string)p.Value;
                        if (f == "enum" || f == "date-time") r["format"] = f;
                        break;
                    case "enum":
                        r["enum"] = new JArray(((p.Value as JArray) ?? new JArray()).Select(v => v.ToString()));
                        break;
                    default:
                        r[p.Name] = p.Value.DeepClone();
                        break;
                }
            }
            if (r["type"] == null && r["anyOf"] == null)
                r["type"] = r["properties"] != null ? "object" : r["items"] != null ? "array" : "string";
            if (r["required"] is JArray req && r["properties"] is JObject props2)
                r["required"] = new JArray(req.Where(x => props2[(string)x] != null));
            return r;
        }
    }
}
