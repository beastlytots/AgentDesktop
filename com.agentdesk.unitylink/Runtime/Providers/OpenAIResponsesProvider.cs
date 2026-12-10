using System;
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
    /// OpenAI's Responses API (POST /v1/responses) with streaming. Used by the ChatGPT and Codex presets:
    /// current OpenAI models only do tool calling through this API, not /chat/completions.
    ///
    /// Runs stateless (store=false). Reasoning models return their chain of thought as encrypted
    /// "reasoning" items; those are saved on the assistant message (ChatMessage.ProviderItems) and sent
    /// back on the next request so the model keeps its train of thought across tool calls.
    /// </summary>
    public class OpenAIResponsesProvider : IChatProvider
    {
        public const string ItemsSource = "openai-responses";

        public ProviderConfig Config { get; }
        public bool SupportsNativeTools => true;

        // Remembered per model for this session so a rejected feature isn't retried every turn.
        static readonly HashSet<string> NoReasoning = new HashSet<string>();
        static readonly HashSet<string> NoSummary = new HashSet<string>();

        public OpenAIResponsesProvider(ProviderConfig config) { Config = config; }

        public async Task<ChatResult> CompleteAsync(ChatRequest request, StreamHandlers stream, CancellationToken ct)
        {
            stream ??= new StreamHandlers();
            var model = Config.Model ?? "";
            bool dropReplayedReasoning = false;
            for (int attempt = 0; ; attempt++)
            {
                bool reasoning = !string.IsNullOrWhiteSpace(Config.ReasoningEffort) && !NoReasoning.Contains(model);
                bool summary = reasoning && Config.Think && !NoSummary.Contains(model);
                try
                {
                    return await SendAsync(request, stream, reasoning, summary, dropReplayedReasoning, ct);
                }
                catch (ProviderException e) when (attempt < 3 && e.StatusCode == 400 && !dropReplayedReasoning && Mentions(e, "encrypted", "decrypt", "Item with id"))
                {
                    dropReplayedReasoning = true; // saved reasoning from another model/org: continue without it
                }
                catch (ProviderException e) when (attempt < 3 && summary && Mentions(e, "summary", "verif"))
                {
                    NoSummary.Add(model); // e.g. "organization must be verified to generate reasoning summaries"
                }
                catch (ProviderException e) when (attempt < 3 && reasoning && e.StatusCode == 400 && Mentions(e, "reasoning.effort", "parameter: 'reasoning", "reasoning is not supported", "include"))
                {
                    NoReasoning.Add(model); // non-reasoning model (gpt-4.1 etc.)
                }
            }
        }

        static bool Mentions(Exception e, params string[] words) =>
            words.Any(w => e.Message.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0);

        async Task<ChatResult> SendAsync(ChatRequest request, StreamHandlers stream, bool reasoning, bool summary, bool dropReplayedReasoning, CancellationToken ct)
        {
            var url = Config.BaseUrl.TrimEnd('/') + "/responses";
            var headers = new Dictionary<string, string>(Config.ExtraHeaders ?? new Dictionary<string, string>());
            var key = AppSettings.ResolveSecret(Config.ApiKey);
            if (!string.IsNullOrEmpty(key)) headers["Authorization"] = "Bearer " + key;

            var result = new ChatResult();
            var content = new StringBuilder();
            var thinking = new StringBuilder();
            var items = new List<JObject>();

            using (var req = Http.JsonRequest(HttpMethod.Post, url, BuildBody(request, reasoning, summary, dropReplayedReasoning), headers, "text/event-stream, application/json"))
            using (var resp = await Http.Client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                await Http.EnsureOk(resp, Config.DisplayName);

                if (!Http.IsEventStream(resp))
                {
                    var json = JObject.Parse(await resp.Content.ReadAsStringAsync());
                    ReadFinalResponse(json, result);
                    foreach (var it in (json["output"] as JArray ?? new JArray()).OfType<JObject>()) items.Add(it);
                }
                else
                {
                    using (var s = await resp.Content.ReadAsStreamAsync())
                    {
                        await Sse.ReadAsync(s, (evt, data) =>
                        {
                            if (data.Trim() == "[DONE]") return false;
                            JObject e;
                            try { e = JObject.Parse(data); }
                            catch (JsonException) { return true; }
                            var type = (string)e["type"] ?? evt ?? "";

                            switch (type)
                            {
                                case "response.output_text.delta":
                                    var d = OpenAICompatibleProvider.Str(e["delta"]);
                                    if (!string.IsNullOrEmpty(d)) { content.Append(d); stream.Text(d); }
                                    break;
                                case "response.reasoning_summary_text.delta":
                                case "response.reasoning_text.delta":
                                    var r = OpenAICompatibleProvider.Str(e["delta"]);
                                    if (!string.IsNullOrEmpty(r)) { thinking.Append(r); stream.Reason(r); }
                                    break;
                                case "response.reasoning_summary_part.done":
                                    thinking.Append("\n\n");
                                    stream.Reason("\n\n");
                                    break;
                                case "response.output_item.done":
                                    if (e["item"] is JObject item) items.Add(item);
                                    break;
                                case "response.completed":
                                case "response.incomplete":
                                    if (e["response"] is JObject done) ReadFinalResponse(done, result);
                                    return false;
                                case "response.failed":
                                    var err = e["response"]?["error"];
                                    throw new ProviderException($"{Config.DisplayName}: {(string)err?["message"] ?? "the response failed."}");
                                case "error":
                                    throw new ProviderException($"{Config.DisplayName}: {(string)e["message"] ?? (string)e["error"]?["message"] ?? data}");
                            }
                            return true;
                        }, ct);
                    }
                }
            }

            // Final text and tool calls come from the completed output items (authoritative even if deltas were missed).
            var text = new StringBuilder();
            foreach (var item in items)
            {
                switch ((string)item["type"])
                {
                    case "message":
                        foreach (var part in (item["content"] as JArray ?? new JArray()).OfType<JObject>())
                        {
                            if ((string)part["type"] == "output_text") text.Append((string)part["text"]);
                            else if ((string)part["type"] == "refusal") text.Append((string)part["refusal"]);
                        }
                        break;
                    case "function_call":
                        result.ToolCalls.Add(new ToolCall
                        {
                            Id = (string)item["call_id"] ?? Ids.New("call_"),
                            Name = (string)item["name"],
                            ArgumentsJson = string.IsNullOrWhiteSpace((string)item["arguments"]) ? "{}" : (string)item["arguments"]
                        });
                        break;
                    case "reasoning":
                        if (thinking.Length == 0)
                            foreach (var sm in (item["summary"] as JArray ?? new JArray()).OfType<JObject>())
                                thinking.Append((string)sm["text"]).Append("\n\n");
                        break;
                }
            }

            result.Content = text.Length > 0 ? text.ToString() : content.ToString();
            if (content.Length == 0 && result.Content.Length > 0) stream.Text(result.Content);
            result.Reasoning = thinking.ToString().Trim();

            var replay = new JArray();
            foreach (var item in items)
            {
                var t = (string)item["type"];
                if (t != "reasoning" && t != "message" && t != "function_call") continue;
                var copy = (JObject)item.DeepClone();
                // With store=false items can't be looked up by id; send them inline without it.
                copy.Remove("id");
                copy.Remove("status");
                replay.Add(copy);
            }
            if (replay.Count > 0)
            {
                result.ProviderItems = replay;
                result.ProviderItemsSource = ItemsSource;
            }
            return result;
        }

        void ReadFinalResponse(JObject response, ChatResult result)
        {
            if (response["error"] is JObject err && err.HasValues)
                throw new ProviderException($"{Config.DisplayName}: {(string)err["message"] ?? err.ToString(Formatting.None)}");
            if (response["usage"] is JObject usage)
            {
                result.InputTokens = (int?)usage["input_tokens"] ?? result.InputTokens;
                result.OutputTokens = (int?)usage["output_tokens"] ?? result.OutputTokens;
            }
            var status = (string)response["status"];
            var why = (string)response["incomplete_details"]?["reason"];
            result.FinishReason = why == "max_output_tokens" ? "length" : why ?? status ?? "stop";
        }

        // ------------------------------------------------------------------ request

        JObject BuildBody(ChatRequest r, bool reasoning, bool summary, bool dropReplayedReasoning)
        {
            var input = new JArray();
            var sys = r.SystemPrompt;
            // A developer message first in the input is cacheable across turns (top-level "instructions" is not).
            if (!string.IsNullOrWhiteSpace(sys))
                input.Add(new JObject { ["role"] = "developer", ["content"] = sys });

            var toolImages = new List<ChatImage>();
            for (int idx = 0; idx < r.Messages.Count; idx++)
            {
                var m = r.Messages[idx];
                switch (m.Role)
                {
                    case ChatRole.System:
                        input.Add(new JObject { ["role"] = "developer", ["content"] = m.Content ?? "" });
                        break;

                    case ChatRole.User:
                        input.Add(UserItem(m.Content, m.Images));
                        break;

                    case ChatRole.Assistant:
                        if (m.ProviderItems != null && m.ProviderItemsSource == ItemsSource && m.ProviderItems.Count > 0)
                        {
                            foreach (var item in m.ProviderItems.OfType<JObject>())
                            {
                                if ((!reasoning || dropReplayedReasoning) && (string)item["type"] == "reasoning") continue;
                                input.Add(item.DeepClone());
                            }
                            break;
                        }
                        if (!string.IsNullOrEmpty(m.Content))
                            input.Add(new JObject { ["role"] = "assistant", ["content"] = m.Content });
                        if (m.HasToolCalls)
                            foreach (var tc in m.ToolCalls)
                                input.Add(new JObject
                                {
                                    ["type"] = "function_call",
                                    ["call_id"] = tc.Id,
                                    ["name"] = tc.Name,
                                    ["arguments"] = string.IsNullOrWhiteSpace(tc.ArgumentsJson) ? "{}" : tc.ArgumentsJson
                                });
                        break;

                    case ChatRole.Tool:
                        input.Add(new JObject
                        {
                            ["type"] = "function_call_output",
                            ["call_id"] = m.ToolCallId ?? "",
                            ["output"] = m.Content ?? ""
                        });
                        if (m.HasImages) toolImages.AddRange(m.Images);
                        break;
                }

                bool runEnds = m.Role == ChatRole.Tool && (idx + 1 >= r.Messages.Count || r.Messages[idx + 1].Role != ChatRole.Tool);
                if (runEnds && toolImages.Count > 0)
                {
                    input.Add(UserItem(ImageNote.ToolImages, toolImages));
                    toolImages.Clear();
                }
            }

            var body = new JObject
            {
                ["model"] = Config.Model,
                ["input"] = input,
                ["stream"] = true,
                ["store"] = false
            };
            if (Config.MaxTokens > 0) body["max_output_tokens"] = Config.MaxTokens;

            if (reasoning)
            {
                var rObj = new JObject { ["effort"] = Config.ReasoningEffort.Trim().ToLowerInvariant() };
                if (summary) rObj["summary"] = "auto";
                body["reasoning"] = rObj;
                body["include"] = new JArray("reasoning.encrypted_content");
            }
            else if (Config.Temperature >= 0)
            {
                body["temperature"] = Config.Temperature; // reasoning models reject temperature
            }

            if (r.Tools != null && r.Tools.Count > 0)
            {
                body["tools"] = new JArray(r.Tools.Select(t => new JObject
                {
                    ["type"] = "function",
                    ["name"] = t.Name,
                    ["description"] = t.Description ?? "",
                    ["parameters"] = SchemaUtil.ForOpenAI(t.InputSchema),
                    ["strict"] = false
                }));
                body["tool_choice"] = "auto";
                body["parallel_tool_calls"] = true;
            }
            return body;
        }

        static JObject UserItem(string text, List<ChatImage> images)
        {
            if (images == null || images.Count == 0)
                return new JObject { ["role"] = "user", ["content"] = text ?? "" };

            var parts = new JArray();
            if (!string.IsNullOrEmpty(text)) parts.Add(new JObject { ["type"] = "input_text", ["text"] = text });
            foreach (var img in images)
            {
                var url = ImageStore.DataUrl(img);
                parts.Add(url == null
                    ? new JObject { ["type"] = "input_text", ["text"] = ImageNote.Missing(img) }
                    : new JObject { ["type"] = "input_image", ["image_url"] = url, ["detail"] = "auto" });
            }
            return new JObject { ["role"] = "user", ["content"] = parts };
        }
    }
}
