using System;
using System.Collections.Generic;
using System.IO;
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
    /// Ollama's native /api/chat endpoint (newline-delimited JSON streaming).
    /// Compared with Ollama's OpenAI-compatible /v1 endpoint this lets us set the context window
    /// (num_ctx): MCP tool lists are large, and Ollama's small default context silently cuts them off.
    /// Falls back to prompted tool calling automatically if the model has no tool support.
    /// </summary>
    public class OllamaProvider : IChatProvider
    {
        public ProviderConfig Config { get; }
        public bool SupportsNativeTools => true;

        // Remembered per model for this session so we don't retry a failing feature every turn.
        static readonly HashSet<string> NoToolModels = new HashSet<string>();
        static readonly HashSet<string> NoThinkModels = new HashSet<string>();

        public OllamaProvider(ProviderConfig config) { Config = config; }

        public async Task<ChatResult> CompleteAsync(ChatRequest request, StreamHandlers stream, CancellationToken ct)
        {
            stream ??= new StreamHandlers();
            var key = Config.Model ?? "";

            if (request.Tools != null && request.Tools.Count > 0 && NoToolModels.Contains(key))
                return await new PromptedToolsProvider(this).CompleteAsync(request, stream, ct);

            try
            {
                return await SendAsync(request, stream, ct, think: Config.Think && !NoThinkModels.Contains(key));
            }
            catch (ProviderException e) when (e.Message.IndexOf("does not support tools", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                NoToolModels.Add(key);
                return await new PromptedToolsProvider(this).CompleteAsync(request, stream, ct);
            }
            catch (ProviderException e) when (e.Message.IndexOf("does not support thinking", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                NoThinkModels.Add(key);
                return await SendAsync(request, stream, ct, think: false);
            }
        }

        async Task<ChatResult> SendAsync(ChatRequest request, StreamHandlers stream, CancellationToken ct, bool think)
        {
            var url = OllamaService.Root(Config.BaseUrl) + "/api/chat";
            var headers = new Dictionary<string, string>(Config.ExtraHeaders ?? new Dictionary<string, string>());
            var apiKey = AppSettings.ResolveSecret(Config.ApiKey);
            if (!string.IsNullOrEmpty(apiKey)) headers["Authorization"] = "Bearer " + apiKey; // remote/proxied Ollama

            var result = new ChatResult();
            var content = new StringBuilder();
            var reasoning = new StringBuilder();

            HttpResponseMessage resp;
            using (var req = Http.JsonRequest(HttpMethod.Post, url, BuildBody(request, think), headers, "application/x-ndjson, application/json"))
            {
                try
                {
                    resp = await Http.Client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
                }
                catch (HttpRequestException e)
                {
                    throw new ProviderException($"{Config.DisplayName}: can't reach Ollama at {OllamaService.Root(Config.BaseUrl)}. Is Ollama running? ({e.Message})");
                }
            }

            using (resp)
            {
                if ((int)resp.StatusCode == 404)
                {
                    var body = await resp.Content.ReadAsStringAsync();
                    throw new ProviderException($"{Config.DisplayName}: {Http.ExtractError(body)} - pull it first (Settings > Ollama > Download a model).", 404);
                }
                await Http.EnsureOk(resp, Config.DisplayName);

                using (var s = await resp.Content.ReadAsStreamAsync())
                {
                    await Ndjson.ReadAsync(s, line =>
                    {
                        if (line["error"] != null)
                            throw new ProviderException($"{Config.DisplayName}: {line["error"]}");

                        if (line["message"] is JObject msg)
                        {
                            var th = OpenAICompatibleProvider.Str(msg["thinking"]);
                            if (!string.IsNullOrEmpty(th)) { reasoning.Append(th); stream.Reason(th); }

                            var c = OpenAICompatibleProvider.Str(msg["content"]);
                            if (!string.IsNullOrEmpty(c)) { content.Append(c); stream.Text(c); }

                            if (msg["tool_calls"] is JArray tcs)
                            {
                                foreach (var tc in tcs)
                                {
                                    var fn = tc["function"];
                                    var name = (string)fn?["name"];
                                    if (string.IsNullOrEmpty(name)) continue;
                                    var args = fn["arguments"];
                                    result.ToolCalls.Add(new ToolCall
                                    {
                                        Id = (string)tc["id"] ?? Ids.New("call_"),
                                        Name = name,
                                        ArgumentsJson = args == null ? "{}" : args.Type == JTokenType.String ? (string)args : args.ToString(Formatting.None)
                                    });
                                }
                            }
                        }

                        if (line["done"]?.Type == JTokenType.Boolean && (bool)line["done"])
                        {
                            result.FinishReason = (string)line["done_reason"] ?? "stop";
                            result.InputTokens = (int?)line["prompt_eval_count"] ?? 0;
                            result.OutputTokens = (int?)line["eval_count"] ?? 0;
                            return false;
                        }
                        return true;
                    }, ct);
                }
            }

            result.Content = content.ToString();
            result.Reasoning = reasoning.ToString();

            if (result.InputTokens > 0 && Config.ContextLength > 0 && result.InputTokens >= Config.ContextLength - 16)
                result.Content += $"\n\n(Note: the prompt filled the whole {Config.ContextLength}-token context, so Ollama may have cut off the start. Raise \"Context length\" in Settings.)";
            return result;
        }

        /// <summary>Ollama takes pictures as a list of raw base64 strings on the message (vision models such as Gemma 3/4).</summary>
        static JObject UserMessage(string text, List<ChatImage> images)
        {
            var msg = new JObject { ["role"] = "user", ["content"] = text ?? "" };
            if (images != null && images.Count > 0)
            {
                var arr = new JArray();
                foreach (var img in images)
                {
                    var b64 = ImageStore.ReadBase64(img);
                    if (b64 != null) arr.Add(b64);
                    else msg["content"] = (string)msg["content"] + "\n" + ImageNote.Missing(img);
                }
                if (arr.Count > 0) msg["images"] = arr;
            }
            return msg;
        }

        JObject BuildBody(ChatRequest r, bool think)
        {
            var msgs = new JArray();
            var sys = r.SystemPrompt;
            bool fold = Config.FoldSystemIntoUser && !string.IsNullOrWhiteSpace(sys);
            bool folded = false;
            if (!string.IsNullOrWhiteSpace(sys) && !fold) msgs.Add(new JObject { ["role"] = "system", ["content"] = sys });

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
                        msgs.Add(UserMessage(text, m.Images));
                        break;
                    case ChatRole.Assistant:
                        var a = new JObject { ["role"] = "assistant", ["content"] = m.Content ?? "" };
                        if (m.HasToolCalls)
                            a["tool_calls"] = new JArray(m.ToolCalls.Select(tc => new JObject
                            {
                                ["id"] = tc.Id,
                                ["function"] = new JObject { ["name"] = tc.Name, ["arguments"] = tc.ParseArguments() }
                            }));
                        msgs.Add(a);
                        break;
                    case ChatRole.Tool:
                        msgs.Add(new JObject
                        {
                            ["role"] = "tool",
                            ["content"] = m.Content ?? "",
                            ["tool_name"] = m.ToolName ?? "",
                            ["tool_call_id"] = m.ToolCallId ?? ""
                        });
                        if (m.HasImages) toolImages.AddRange(m.Images);
                        break;
                }

                bool runEnds = m.Role == ChatRole.Tool && (idx + 1 >= r.Messages.Count || r.Messages[idx + 1].Role != ChatRole.Tool);
                if (runEnds && toolImages.Count > 0)
                {
                    msgs.Add(UserMessage(ImageNote.ToolImages, toolImages));
                    toolImages.Clear();
                }
            }

            var options = new JObject();
            if (Config.Temperature >= 0) options["temperature"] = Config.Temperature;
            if (Config.ContextLength > 0) options["num_ctx"] = Config.ContextLength;
            if (Config.MaxTokens > 0) options["num_predict"] = Config.MaxTokens;

            var body = new JObject
            {
                ["model"] = Config.Model,
                ["messages"] = msgs,
                ["stream"] = true,
                ["options"] = options
            };
            if (!string.IsNullOrWhiteSpace(Config.KeepAlive)) body["keep_alive"] = Config.KeepAlive;
            if (think) body["think"] = true;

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
    }

    /// <summary>Reads newline-delimited JSON (Ollama's streaming format).</summary>
    internal static class Ndjson
    {
        /// <param name="onLine">Return false to stop.</param>
        public static async Task ReadAsync(Stream stream, Func<JObject, bool> onLine, CancellationToken ct)
        {
            using (var reader = new StreamReader(stream, new UTF8Encoding(false)))
            using (ct.Register(() => { try { stream.Dispose(); } catch { /* ignore */ } }))
            {
                while (true)
                {
                    string line;
                    try { line = await reader.ReadLineAsync(); }
                    catch (Exception) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
                    if (line == null) break;
                    line = line.Trim();
                    if (line.Length == 0) continue;
                    if (line.StartsWith("data:")) line = line.Substring(5).Trim(); // tolerate SSE-style proxies
                    JObject obj;
                    try { obj = JObject.Parse(line); }
                    catch (JsonException) { continue; }
                    if (!onLine(obj)) return;
                }
                ct.ThrowIfCancellationRequested();
            }
        }
    }
}
