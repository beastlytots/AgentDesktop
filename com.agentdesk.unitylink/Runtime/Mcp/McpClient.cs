using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace AgentDesk.Mcp
{
    public class McpTool
    {
        public string Name;
        public string Description;
        public JObject InputSchema;
    }

    /// <summary>A readable MCP resource (or a URI template such as mcpforunity://scene/{name}).</summary>
    public class McpResource
    {
        public string Uri;
        public string Name;
        public string Description;
        public string MimeType;
        public bool IsTemplate;
    }

    public class McpToolResult
    {
        public string Text;
        public bool IsError;
        public JObject Raw;

        /// <summary>Base64 images in the result: "image" blocks and embedded image resources.</summary>
        public List<(string base64, string mime)> InlineImages()
        {
            var list = new List<(string, string)>();
            if (!(Raw?["content"] is JArray content)) return list;
            foreach (var block in content.OfType<JObject>())
            {
                var type = (string)block["type"];
                if (type == "image" && block["data"] != null)
                    list.Add(((string)block["data"], (string)block["mimeType"] ?? "image/png"));
                else if (type == "resource" && block["resource"] is JObject r && r["blob"] != null && ((string)r["mimeType"] ?? "").StartsWith("image/"))
                    list.Add(((string)r["blob"], (string)r["mimeType"]));
            }
            return list;
        }
    }

    public class McpException : Exception
    {
        public int Code { get; }
        public McpException(string message, int code = 0) : base(message) { Code = code; }
    }

    /// <summary>
    /// A Model Context Protocol client: initialize handshake, tools/list, tools/call.
    /// Transport-agnostic (stdio or Streamable HTTP).
    /// </summary>
    public class McpClient : IDisposable
    {
        public const string ProtocolVersion = "2025-06-18";
        const string ClientName = AppInfo.Name;
        const string ClientVersion = "1.0.0";

        readonly IMcpTransport _transport;
        readonly ConcurrentDictionary<long, TaskCompletionSource<JObject>> _pending = new ConcurrentDictionary<long, TaskCompletionSource<JObject>>();
        long _nextId;
        bool _disposed;

        public string Name { get; }
        public McpServerConfig Config { get; }
        public string ServerName { get; private set; }
        public string ServerVersion { get; private set; }
        public string Instructions { get; private set; }
        public JObject Capabilities { get; private set; } = new JObject();
        public bool HasResources => Capabilities?["resources"] != null;
        public List<McpTool> Tools { get; private set; } = new List<McpTool>();
        public bool IsConnected { get; private set; }

        /// <summary>Server said its tool list changed. Fired on a background thread.</summary>
        public event Action ToolsChanged;
        public event Action<string> Log;
        public event Action<string> Disconnected;

        public McpClient(string name, McpServerConfig cfg)
        {
            Name = name;
            Config = cfg;
            _transport = !cfg.IsHttp ? new StdioTransport(name, cfg)
                : LegacySseTransport.Wants(cfg) ? new LegacySseTransport(name, cfg)
                : (IMcpTransport)new StreamableHttpTransport(name, cfg);
            _transport.MessageReceived += OnMessage;
            _transport.Log += s => Log?.Invoke(s);
            _transport.Closed += reason =>
            {
                IsConnected = false;
                FailAll(new McpException($"MCP server '{Name}' closed: {reason}"));
                Disconnected?.Invoke(reason);
            };
        }

        public async Task ConnectAsync(CancellationToken ct)
        {
            await _transport.StartAsync(ct);

            var init = await RequestAsync("initialize", new JObject
            {
                ["protocolVersion"] = ProtocolVersion,
                ["capabilities"] = new JObject { ["roots"] = new JObject { ["listChanged"] = false } },
                ["clientInfo"] = new JObject { ["name"] = ClientName, ["version"] = ClientVersion }
            }, TimeSpan.FromSeconds(Math.Max(60, Config.TimeoutSeconds)), ct);

            var negotiated = (string)init["protocolVersion"] ?? ProtocolVersion;
            _transport.SetProtocolVersion(negotiated);
            ServerName = (string)init["serverInfo"]?["name"] ?? Name;
            ServerVersion = (string)init["serverInfo"]?["version"] ?? "";
            Instructions = (string)init["instructions"];
            Capabilities = init["capabilities"] as JObject ?? new JObject();

            await NotifyAsync("notifications/initialized", null, ct);
            IsConnected = true;
            await RefreshToolsAsync(ct);
        }

        public async Task RefreshToolsAsync(CancellationToken ct)
        {
            var tools = new List<McpTool>();
            string cursor = null;
            do
            {
                var p = new JObject();
                if (cursor != null) p["cursor"] = cursor;
                var res = await RequestAsync("tools/list", p, TimeSpan.FromSeconds(60), ct);
                if (res["tools"] is JArray arr)
                {
                    foreach (var t in arr.OfType<JObject>())
                    {
                        tools.Add(new McpTool
                        {
                            Name = (string)t["name"],
                            Description = (string)t["description"] ?? "",
                            InputSchema = t["inputSchema"] as JObject ?? new JObject { ["type"] = "object" }
                        });
                    }
                }
                cursor = (string)res["nextCursor"];
            } while (!string.IsNullOrEmpty(cursor));
            Tools = tools;
        }

        public async Task<McpToolResult> CallToolAsync(string tool, JObject args, CancellationToken ct)
        {
            var res = await RequestAsync("tools/call", new JObject
            {
                ["name"] = tool,
                ["arguments"] = args ?? new JObject()
            }, TimeSpan.FromSeconds(Config.TimeoutSeconds), ct);

            return new McpToolResult
            {
                Raw = res,
                IsError = res["isError"]?.Type == JTokenType.Boolean && (bool)res["isError"],
                Text = ContentToText(res)
            };
        }

        /// <summary>resources/list and resources/templates/list (both paged). Templates are skipped if unsupported.</summary>
        public async Task<List<McpResource>> ListResourcesAsync(CancellationToken ct)
        {
            var list = new List<McpResource>();
            foreach (var (method, key, uriKey, template) in new[]
            {
                ("resources/list", "resources", "uri", false),
                ("resources/templates/list", "resourceTemplates", "uriTemplate", true)
            })
            {
                string cursor = null;
                try
                {
                    do
                    {
                        var p = new JObject();
                        if (cursor != null) p["cursor"] = cursor;
                        var res = await RequestAsync(method, p, TimeSpan.FromSeconds(30), ct);
                        foreach (var r in (res[key] as JArray ?? new JArray()).OfType<JObject>())
                            list.Add(new McpResource
                            {
                                Uri = (string)r[uriKey],
                                Name = (string)r["name"] ?? (string)r["title"],
                                Description = (string)r["description"],
                                MimeType = (string)r["mimeType"],
                                IsTemplate = template
                            });
                        cursor = (string)res["nextCursor"];
                    } while (!string.IsNullOrEmpty(cursor));
                }
                catch (McpException) when (template)
                {
                    // Server has no templates.
                }
            }
            return list;
        }

        /// <summary>
        /// resources/read as a tool-style result: text contents become text blocks and image blobs become
        /// image blocks, so the agent shows and forwards pictures the same way as for tool results.
        /// </summary>
        public async Task<McpToolResult> ReadResourceAsToolResultAsync(string uri, CancellationToken ct)
        {
            var res = await RequestAsync("resources/read", new JObject { ["uri"] = uri }, TimeSpan.FromSeconds(Math.Max(30, Config.TimeoutSeconds)), ct);
            var blocks = new JArray();
            foreach (var c in (res["contents"] as JArray ?? new JArray()).OfType<JObject>())
            {
                var mime = (string)c["mimeType"] ?? "";
                if (c["text"] != null)
                    blocks.Add(new JObject { ["type"] = "text", ["text"] = (string)c["text"] });
                else if (c["blob"] != null && mime.StartsWith("image/"))
                    blocks.Add(new JObject { ["type"] = "image", ["data"] = (string)c["blob"], ["mimeType"] = mime });
                else if (c["blob"] != null)
                    blocks.Add(new JObject { ["type"] = "text", ["text"] = $"[binary resource {(string)c["uri"]} ({mime}) not shown]" });
            }
            var raw = new JObject { ["content"] = blocks };
            return new McpToolResult { Raw = raw, Text = blocks.Count == 0 ? "(empty resource)" : ContentToText(raw) };
        }

        /// <summary>resources/read: returns the text of the first content entry (null if none).</summary>
        public async Task<string> ReadResourceTextAsync(string uri, TimeSpan timeout, CancellationToken ct)
        {
            var res = await RequestAsync("resources/read", new JObject { ["uri"] = uri }, timeout, ct);
            var first = (res["contents"] as JArray)?.OfType<JObject>().FirstOrDefault();
            return (string)first?["text"];
        }

        /// <summary>Flattens MCP content blocks into text an LLM can read.</summary>
        public static string ContentToText(JObject result)
        {
            var sb = new StringBuilder();
            if (result["content"] is JArray content)
            {
                foreach (var block in content.OfType<JObject>())
                {
                    var type = (string)block["type"];
                    switch (type)
                    {
                        case "text":
                            sb.AppendLine((string)block["text"]);
                            break;
                        case "image":
                            var img = (string)block["data"] ?? "";
                            sb.AppendLine($"[image: {(string)block["mimeType"]}, ~{img.Length * 3 / 4 / 1024} KB - attached to this result as a picture]");
                            break;
                        case "audio":
                            var data = (string)block["data"] ?? "";
                            sb.AppendLine($"[{type}: {(string)block["mimeType"]}, ~{data.Length * 3 / 4 / 1024} KB - binary content not shown]");
                            break;
                        case "resource":
                            var r = block["resource"];
                            var rMime = (string)r?["mimeType"] ?? "";
                            if (r?["blob"] != null && rMime.StartsWith("image/"))
                                sb.AppendLine($"[image resource {(string)r?["uri"]} ({rMime}) - attached to this result as a picture]");
                            else
                                sb.AppendLine((string)r?["text"] ?? $"[resource {(string)r?["uri"]}]");
                            break;
                        case "resource_link":
                            sb.AppendLine($"[resource link: {(string)block["uri"]}]");
                            break;
                        default:
                            sb.AppendLine(block.ToString(Formatting.None));
                            break;
                    }
                }
            }
            if (sb.Length == 0 && result["structuredContent"] != null)
                sb.Append(result["structuredContent"].ToString(Formatting.Indented));
            return sb.ToString().TrimEnd();
        }

        // ------------------------------------------------------------------ JSON-RPC plumbing

        public async Task<JObject> RequestAsync(string method, JObject @params, TimeSpan timeout, CancellationToken ct)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(McpClient));
            var id = Interlocked.Increment(ref _nextId);
            var tcs = new TaskCompletionSource<JObject>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending[id] = tcs;

            var msg = new JObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method };
            if (@params != null) msg["params"] = @params;

            using (var timeoutCts = new CancellationTokenSource(timeout))
            using (var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token))
            using (linked.Token.Register(() => tcs.TrySetCanceled()))
            {
                try
                {
                    // For HTTP the reply arrives while SendAsync reads the response; for stdio it arrives later.
                    await _transport.SendAsync(msg, linked.Token);
                    return await tcs.Task;
                }
                catch (OperationCanceledException)
                {
                    _ = NotifyAsync("notifications/cancelled", new JObject { ["requestId"] = id, ["reason"] = "cancelled by client" }, CancellationToken.None);
                    if (timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested)
                        throw new TimeoutException($"MCP '{Name}' {method} timed out after {timeout.TotalSeconds:0}s.");
                    throw;
                }
                finally
                {
                    _pending.TryRemove(id, out _);
                }
            }
        }

        public async Task NotifyAsync(string method, JObject @params, CancellationToken ct)
        {
            var msg = new JObject { ["jsonrpc"] = "2.0", ["method"] = method };
            if (@params != null) msg["params"] = @params;
            try { await _transport.SendAsync(msg, ct); }
            catch (Exception e) { Log?.Invoke($"notify {method} failed: {e.Message}"); }
        }

        void OnMessage(JObject msg)
        {
            var hasId = msg.TryGetValue("id", out var idTok) && idTok.Type != JTokenType.Null;
            var method = (string)msg["method"];

            if (method == null && hasId)
            {
                // Response to one of our requests.
                if (idTok.Type == JTokenType.Integer && _pending.TryGetValue((long)idTok, out var tcs))
                {
                    if (msg["error"] is JObject err)
                        tcs.TrySetException(new McpException((string)err["message"] ?? err.ToString(Formatting.None), (int?)err["code"] ?? 0));
                    else
                        tcs.TrySetResult(msg["result"] as JObject ?? new JObject());
                }
                return;
            }

            if (method != null && hasId)
            {
                // Server -> client request.
                _ = Task.Run(() => HandleServerRequest(idTok, method, msg["params"] as JObject));
                return;
            }

            switch (method)
            {
                case "notifications/tools/list_changed":
                    ToolsChanged?.Invoke();
                    break;
                case "notifications/message":
                    var p = msg["params"];
                    Log?.Invoke($"[{(string)p?["level"]}] {p?["data"]}");
                    break;
            }
        }

        async Task HandleServerRequest(JToken id, string method, JObject @params)
        {
            JObject reply = new JObject { ["jsonrpc"] = "2.0", ["id"] = id.DeepClone() };
            switch (method)
            {
                case "ping":
                    reply["result"] = new JObject();
                    break;
                case "roots/list":
                    reply["result"] = new JObject { ["roots"] = new JArray() };
                    break;
                default:
                    reply["error"] = new JObject { ["code"] = -32601, ["message"] = $"Client does not support '{method}'." };
                    break;
            }
            try { await _transport.SendAsync(reply, CancellationToken.None); }
            catch (Exception e) { Log?.Invoke($"reply to {method} failed: {e.Message}"); }
        }

        void FailAll(Exception e)
        {
            foreach (var kv in _pending) kv.Value.TrySetException(e);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            IsConnected = false;
            FailAll(new ObjectDisposedException(nameof(McpClient)));
            _transport.Dispose();
        }
    }
}
