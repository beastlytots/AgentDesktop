using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace AgentDesk
{
    public interface IChatProvider
    {
        ProviderConfig Config { get; }
        /// <summary>True when the provider passes Tools to the API itself (false for prompted/none).</summary>
        bool SupportsNativeTools { get; }
        Task<ChatResult> CompleteAsync(ChatRequest request, StreamHandlers stream, CancellationToken ct);
    }

    public static class ProviderFactory
    {
        public static IChatProvider Create(ProviderConfig cfg)
        {
            IChatProvider inner = cfg.Kind switch
            {
                ProviderKind.Gemini => new GeminiProvider(cfg),
                ProviderKind.Ollama => new OllamaProvider(cfg),
                ProviderKind.OpenAIResponses => new OpenAIResponsesProvider(cfg),
                _ => new OpenAICompatibleProvider(cfg),
            };

            return cfg.ToolMode switch
            {
                ToolMode.Prompted => new PromptedToolsProvider(inner),
                ToolMode.None => new NoToolsProvider(inner),
                _ => inner
            };
        }
    }

    /// <summary>Strips tools so the model only chats.</summary>
    internal class NoToolsProvider : IChatProvider
    {
        readonly IChatProvider _inner;
        public NoToolsProvider(IChatProvider inner) { _inner = inner; }
        public ProviderConfig Config => _inner.Config;
        public bool SupportsNativeTools => false;

        public Task<ChatResult> CompleteAsync(ChatRequest request, StreamHandlers stream, CancellationToken ct)
        {
            var copy = PromptedToolsProvider.FlattenToolHistory(request, includeToolInstructions: false);
            return _inner.CompleteAsync(copy, stream, ct);
        }
    }

    /// <summary>Shared wording for images in requests.</summary>
    internal static class ImageNote
    {
        public const string ToolImages = "Images returned by the tool call(s) above:";
        public static string Missing(ChatImage img) => $"[image {img?.Name ?? ""} is no longer on disk]";
    }

    internal static class Http
    {
        public static readonly HttpClient Client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };

        public static HttpRequestMessage JsonRequest(HttpMethod method, string url, JToken body, IDictionary<string, string> headers, string accept)
        {
            var req = new HttpRequestMessage(method, url);
            if (body != null)
                req.Content = new StringContent(body.ToString(Formatting.None), new UTF8Encoding(false), "application/json");
            if (!string.IsNullOrEmpty(accept)) req.Headers.TryAddWithoutValidation("Accept", accept);
            if (headers != null)
                foreach (var kv in headers)
                    if (!string.IsNullOrEmpty(kv.Key) && kv.Value != null)
                        req.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
            return req;
        }

        /// <summary>Throws a ProviderException with the server's error message if the response is not 2xx.</summary>
        public static async Task EnsureOk(HttpResponseMessage resp, string who)
        {
            if (resp.IsSuccessStatusCode) return;
            string body = "";
            try { body = await resp.Content.ReadAsStringAsync(); } catch { /* ignore */ }
            throw new ProviderException($"{who}: HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}. {ExtractError(body)}", (int)resp.StatusCode);
        }

        public static string ExtractError(string body)
        {
            if (string.IsNullOrWhiteSpace(body)) return "";
            try
            {
                var tok = JToken.Parse(body);
                if (tok is JArray arr && arr.Count > 0) tok = arr[0];
                var err = tok["error"];
                if (err is JObject eo) return (string)eo["message"] ?? eo.ToString(Formatting.None);
                if (err != null) return err.ToString();
                if (tok["message"] != null) return (string)tok["message"];
                if (tok["detail"] != null) return tok["detail"].ToString();
            }
            catch (JsonException) { }
            return body.Length > 600 ? body.Substring(0, 600) + "..." : body;
        }

        public static bool IsEventStream(HttpResponseMessage resp)
        {
            var mt = resp.Content?.Headers?.ContentType?.MediaType;
            return mt != null && mt.IndexOf("event-stream", StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }

    /// <summary>Minimal Server-Sent Events reader.</summary>
    internal static class Sse
    {
        /// <param name="onEvent">(eventName, data). Return false to stop reading.</param>
        public static async Task ReadAsync(Stream stream, Func<string, string, bool> onEvent, CancellationToken ct)
        {
            using (var reader = new StreamReader(stream, new UTF8Encoding(false)))
            using (ct.Register(() => { try { stream.Dispose(); } catch { /* ignore */ } }))
            {
                string evt = null;
                var data = new StringBuilder();
                while (true)
                {
                    string line;
                    try
                    {
                        line = await reader.ReadLineAsync();
                    }
                    catch (Exception) when (ct.IsCancellationRequested)
                    {
                        throw new OperationCanceledException(ct);
                    }

                    if (line == null) break;

                    if (line.Length == 0)
                    {
                        if (data.Length > 0)
                        {
                            if (!onEvent(evt, data.ToString())) return;
                        }
                        evt = null;
                        data.Clear();
                        continue;
                    }

                    if (line[0] == ':') continue; // comment / keep-alive

                    int colon = line.IndexOf(':');
                    var field = colon < 0 ? line : line.Substring(0, colon);
                    var value = colon < 0 ? "" : line.Substring(colon + 1);
                    if (value.StartsWith(" ")) value = value.Substring(1);

                    if (field == "data")
                    {
                        if (data.Length > 0) data.Append('\n');
                        data.Append(value);
                    }
                    else if (field == "event")
                    {
                        evt = value;
                    }
                }

                if (data.Length > 0) onEvent(evt, data.ToString());
                ct.ThrowIfCancellationRequested();
            }
        }
    }
}
