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
    /// Google AI Studio native API (generativelanguage.googleapis.com) with SSE streaming.
    /// Works for hosted Gemma models (e.g. gemma-3-27b-it) and Gemini models.
    /// Hosted Gemma does not accept systemInstruction or function declarations, so its preset uses
    /// FoldSystemIntoUser = true and ToolMode = Prompted. Gemini models can use ToolMode = Native.
    /// </summary>
    public class GeminiProvider : IChatProvider
    {
        public ProviderConfig Config { get; }
        public bool SupportsNativeTools => true;

        public GeminiProvider(ProviderConfig config) { Config = config; }

        public async Task<ChatResult> CompleteAsync(ChatRequest request, StreamHandlers stream, CancellationToken ct)
        {
            stream ??= new StreamHandlers();
            var model = Config.Model.StartsWith("models/") ? Config.Model.Substring(7) : Config.Model;
            var url = $"{Config.BaseUrl.TrimEnd('/')}/models/{Uri.EscapeDataString(model)}:streamGenerateContent?alt=sse";

            var headers = new Dictionary<string, string>(Config.ExtraHeaders ?? new Dictionary<string, string>());
            var key = AppSettings.ResolveSecret(Config.ApiKey);
            if (!string.IsNullOrEmpty(key)) headers["x-goog-api-key"] = key;

            var result = new ChatResult();
            var content = new StringBuilder();
            var reasoning = new StringBuilder();

            using (var req = Http.JsonRequest(HttpMethod.Post, url, BuildBody(request), headers, "text/event-stream"))
            using (var resp = await Http.Client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                await Http.EnsureOk(resp, Config.DisplayName);
                using (var s = await resp.Content.ReadAsStreamAsync())
                {
                    await Sse.ReadAsync(s, (evt, data) =>
                    {
                        JObject chunk;
                        try { chunk = JObject.Parse(data); }
                        catch (JsonException) { return true; }
                        if (chunk["error"] != null)
                            throw new ProviderException($"{Config.DisplayName}: {Http.ExtractError(data)}");

                        if (chunk["usageMetadata"] is JObject usage)
                        {
                            result.InputTokens = (int?)usage["promptTokenCount"] ?? result.InputTokens;
                            result.OutputTokens = (int?)usage["candidatesTokenCount"] ?? result.OutputTokens;
                        }

                        var cand = (chunk["candidates"] as JArray)?.FirstOrDefault();
                        if (cand == null) return true;
                        var fr = (string)cand["finishReason"];
                        if (!string.IsNullOrEmpty(fr)) result.FinishReason = fr;

                        if (cand["content"]?["parts"] is JArray parts)
                        {
                            foreach (var part in parts)
                            {
                                var text = OpenAICompatibleProvider.Str(part["text"]);
                                bool thought = part["thought"]?.Type == JTokenType.Boolean && (bool)part["thought"];
                                if (!string.IsNullOrEmpty(text))
                                {
                                    if (thought) { reasoning.Append(text); stream.Reason(text); }
                                    else { content.Append(text); stream.Text(text); }
                                }

                                // Image-capable Gemini models return pictures as inline data.
                                if (part["inlineData"] is JObject inline && OpenAICompatibleProvider.Str(inline["data"]) is string inlineB64)
                                {
                                    var img = ImageStore.SaveBase64(inlineB64, (string)inline["mimeType"], "model", "generated image");
                                    if (img != null) result.Images.Add(img);
                                }

                                if (part["functionCall"] is JObject fc)
                                {
                                    result.ToolCalls.Add(new ToolCall
                                    {
                                        Id = (string)fc["id"] ?? Ids.New("call_"),
                                        Name = (string)fc["name"],
                                        ArgumentsJson = (fc["args"] as JObject ?? new JObject()).ToString(Formatting.None)
                                    });
                                }
                            }
                        }
                        return true;
                    }, ct);
                }
            }

            if (result.FinishReason == "SAFETY" && content.Length == 0 && result.Images.Count == 0)
                throw new ProviderException($"{Config.DisplayName}: response blocked by safety filters.");

            result.Content = content.ToString();
            result.Reasoning = reasoning.ToString();
            return result;
        }

        JObject BuildBody(ChatRequest r)
        {
            var sys = r.SystemPrompt;
            bool fold = Config.FoldSystemIntoUser && !string.IsNullOrWhiteSpace(sys);
            bool folded = false;
            var contents = new JArray();

            void AddPart(string role, JObject part)
            {
                // Gemini requires alternating turns: merge consecutive parts of the same role.
                var last = contents.LastOrDefault() as JObject;
                if (last != null && (string)last["role"] == role) ((JArray)last["parts"]).Add(part);
                else contents.Add(new JObject { ["role"] = role, ["parts"] = new JArray(part) });
            }

            void AddImages(List<ChatImage> images)
            {
                if (images == null) return;
                foreach (var img in images)
                {
                    var b64 = ImageStore.ReadBase64(img);
                    AddPart("user", b64 == null
                        ? new JObject { ["text"] = ImageNote.Missing(img) }
                        : new JObject { ["inlineData"] = new JObject { ["mimeType"] = img.MimeType, ["data"] = b64 } });
                }
            }

            foreach (var m in r.Messages)
            {
                switch (m.Role)
                {
                    case ChatRole.User:
                    case ChatRole.System:
                        var text = m.Content ?? "";
                        if (fold && !folded) { text = sys + "\n\n---\n\n" + text; folded = true; }
                        AddPart("user", new JObject { ["text"] = text });
                        AddImages(m.Images);
                        break;

                    case ChatRole.Assistant:
                        if (!string.IsNullOrEmpty(m.Content)) AddPart("model", new JObject { ["text"] = m.Content });
                        if (m.HasToolCalls)
                            foreach (var tc in m.ToolCalls)
                                AddPart("model", new JObject { ["functionCall"] = new JObject { ["name"] = tc.Name, ["args"] = tc.ParseArguments() } });
                        if (string.IsNullOrEmpty(m.Content) && !m.HasToolCalls) AddPart("model", new JObject { ["text"] = " " });
                        break;

                    case ChatRole.Tool:
                        AddPart("user", new JObject
                        {
                            ["functionResponse"] = new JObject
                            {
                                ["name"] = m.ToolName ?? "tool",
                                ["response"] = new JObject { ["content"] = m.Content ?? "", ["isError"] = m.IsError }
                            }
                        });
                        AddImages(m.Images);
                        break;
                }
            }

            var body = new JObject { ["contents"] = contents };
            if (!string.IsNullOrWhiteSpace(sys) && !fold)
                body["systemInstruction"] = new JObject { ["parts"] = new JArray(new JObject { ["text"] = sys }) };

            var gen = new JObject();
            if (Config.Temperature >= 0) gen["temperature"] = Config.Temperature;
            if (Config.MaxTokens > 0) gen["maxOutputTokens"] = Config.MaxTokens;
            if (gen.Count > 0) body["generationConfig"] = gen;

            if (r.Tools != null && r.Tools.Count > 0)
            {
                body["tools"] = new JArray(new JObject
                {
                    ["functionDeclarations"] = new JArray(r.Tools.Select(t =>
                    {
                        var decl = new JObject { ["name"] = t.Name, ["description"] = t.Description ?? "" };
                        var p = SchemaUtil.ForGemini(t.InputSchema);
                        if (p["properties"] != null) decl["parameters"] = p;
                        return decl;
                    }))
                });
            }
            return body;
        }
    }
}
