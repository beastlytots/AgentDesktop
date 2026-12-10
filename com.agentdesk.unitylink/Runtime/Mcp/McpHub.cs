using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace AgentDesk.Mcp
{
    public enum McpServerState { Disabled, Connecting, Connected, Failed }

    public class McpServerStatus
    {
        public string Name;
        public McpServerState State;
        public string Error;
        public int ToolCount;
        public string ServerInfo;
        public readonly List<string> Log = new List<string>();
    }

    /// <summary>
    /// Owns every configured MCP server, exposes their tools to the model as "server__tool",
    /// and routes calls back. All events are raised on the Unity main thread.
    /// </summary>
    public class McpHub : IDisposable
    {
        public const string Separator = "__";
        const int MaxLogLines = 400;

        readonly Dictionary<string, McpClient> _clients = new Dictionary<string, McpClient>();
        readonly Dictionary<string, McpServerStatus> _status = new Dictionary<string, McpServerStatus>();
        readonly Dictionary<string, (string server, string tool)> _toolMap = new Dictionary<string, (string, string)>();
        readonly SynchronizationContext _main;
        CancellationTokenSource _cts = new CancellationTokenSource();

        public event Action Changed;

        public McpHub()
        {
            _main = SynchronizationContext.Current;
        }

        public IReadOnlyCollection<McpServerStatus> Statuses => _status.Values;
        public int ToolCount => _toolMap.Count;

        public async Task ConnectAllAsync(Dictionary<string, McpServerConfig> servers)
        {
            DisconnectAll();
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;

            var tasks = new List<Task>();
            foreach (var kv in servers)
            {
                var st = new McpServerStatus { Name = kv.Key };
                _status[kv.Key] = st;
                if (kv.Value.Disabled) { st.State = McpServerState.Disabled; continue; }
                tasks.Add(ConnectOneAsync(kv.Key, kv.Value, st, ct));
            }
            RaiseChanged();
            await Task.WhenAll(tasks);
            RebuildToolMap();
        }

        public Task ReconnectAsync(string name, McpServerConfig cfg)
        {
            if (_clients.TryGetValue(name, out var old)) { old.Dispose(); _clients.Remove(name); }
            var st = new McpServerStatus { Name = name };
            _status[name] = st;
            RebuildToolMap();
            return ConnectOneAsync(name, cfg, st, _cts.Token).ContinueWith(_ => RebuildToolMap(), TaskScheduler.FromCurrentSynchronizationContext());
        }

        async Task ConnectOneAsync(string name, McpServerConfig cfg, McpServerStatus st, CancellationToken ct)
        {
            st.State = McpServerState.Connecting;
            st.Error = null;
            RaiseChanged();

            var client = new McpClient(name, cfg);
            client.Log += line => Post(() => AddLog(st, line));
            client.Disconnected += reason => Post(() =>
            {
                st.State = McpServerState.Failed;
                st.Error = "Disconnected: " + reason;
                AddLog(st, st.Error);
                RebuildToolMap();
            });
            client.ToolsChanged += () => Post(async () =>
            {
                try { await client.RefreshToolsAsync(ct); st.ToolCount = client.Tools.Count; RebuildToolMap(); }
                catch (Exception e) { AddLog(st, "tool refresh failed: " + e.Message); }
            });
            _clients[name] = client;

            try
            {
                await client.ConnectAsync(ct);
                st.State = McpServerState.Connected;
                st.ToolCount = client.Tools.Count;
                st.ServerInfo = $"{client.ServerName} {client.ServerVersion}".Trim();
                AddLog(st, $"connected: {st.ServerInfo}, {st.ToolCount} tools");
            }
            catch (Exception e)
            {
                st.State = McpServerState.Failed;
                st.Error = e.Message;
                AddLog(st, "connect failed: " + e.Message);
                Debug.LogWarning($"[AgentDesk] MCP '{name}' failed: {e.Message}");
            }
            RebuildToolMap();
        }

        /// <summary>Tools for the model, names prefixed with their server.</summary>
        public List<ToolSpec> GetToolSpecs()
        {
            var list = new List<ToolSpec>();
            foreach (var kv in _toolMap)
            {
                if (!_clients.TryGetValue(kv.Value.server, out var c) || !c.IsConnected) continue;
                var tool = c.Tools.FirstOrDefault(t => t.Name == kv.Value.tool);
                if (tool == null) continue;
                list.Add(new ToolSpec { Name = kv.Key, Description = tool.Description, InputSchema = tool.InputSchema });
            }
            return list;
        }

        /// <summary>Extra guidance servers send during initialize (MCP "instructions").</summary>
        public string GetServerInstructions()
        {
            var sb = new StringBuilder();
            foreach (var c in _clients.Values.Where(c => c.IsConnected && !string.IsNullOrWhiteSpace(c.Instructions)))
                sb.AppendLine($"## MCP server '{c.Name}'\n{c.Instructions.Trim()}\n");
            return sb.ToString();
        }

        public bool TryResolve(string exposedName, out string server, out string tool)
        {
            server = tool = null;
            if (exposedName == null) return false;
            if (_toolMap.TryGetValue(exposedName, out var t)) { server = t.server; tool = t.tool; return true; }
            // Models sometimes drop the prefix: accept a bare tool name if it is unique.
            var matches = _toolMap.Where(kv => kv.Value.tool == exposedName).ToList();
            if (matches.Count == 1) { server = matches[0].Value.server; tool = matches[0].Value.tool; return true; }
            return false;
        }

        public async Task<McpToolResult> CallAsync(string exposedName, JObject args, CancellationToken ct)
        {
            if (!TryResolve(exposedName, out var server, out var tool))
                return new McpToolResult { IsError = true, Text = $"Unknown tool '{exposedName}'. Available: {string.Join(", ", _toolMap.Keys)}" };
            if (!_clients.TryGetValue(server, out var client) || !client.IsConnected)
                return new McpToolResult { IsError = true, Text = $"MCP server '{server}' is not connected." };
            return await client.CallToolAsync(tool, args, ct);
        }

        // ------------------------------------------------------------------ Unity project folder

        readonly Dictionary<string, string> _projectRoots = new Dictionary<string, string>();

        /// <summary>
        /// Folders of the Unity projects behind the connected servers, read from MCP for Unity's
        /// "mcpforunity://project/info" resource. Used to show images tools save as "Assets/...png".
        /// </summary>
        public async Task<List<string>> GetProjectRootsAsync(CancellationToken ct)
        {
            foreach (var c in _clients.Values.Where(c => c.IsConnected && c.HasResources).ToList())
            {
                if (_projectRoots.ContainsKey(c.Name)) continue;
                try
                {
                    var text = await c.ReadResourceTextAsync("mcpforunity://project/info", TimeSpan.FromSeconds(10), ct);
                    if (string.IsNullOrWhiteSpace(text)) continue;
                    var tok = JToken.Parse(text);
                    var root = tok.SelectTokens("$..projectRoot").Select(t => (string)t).FirstOrDefault(r => !string.IsNullOrWhiteSpace(r));
                    if (root == null) continue;
                    root = root.Replace('/', System.IO.Path.DirectorySeparatorChar).TrimEnd(System.IO.Path.DirectorySeparatorChar);
                    if (string.Equals(System.IO.Path.GetFileName(root), "Assets", StringComparison.OrdinalIgnoreCase))
                        root = System.IO.Path.GetDirectoryName(root);
                    _projectRoots[c.Name] = root;
                }
                catch (Exception e) when (!(e is OperationCanceledException) || !ct.IsCancellationRequested)
                {
                    // Not MCP for Unity, or Unity isn't attached yet: try again next time.
                }
            }
            return _projectRoots.Values.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        void RebuildToolMap()
        {
            _toolMap.Clear();
            foreach (var c in _clients.Values.Where(c => c.IsConnected))
            {
                foreach (var t in c.Tools)
                {
                    var exposed = MakeName(c.Name, t.Name);
                    int n = 2;
                    var unique = exposed;
                    while (_toolMap.ContainsKey(unique)) unique = exposed.Substring(0, Math.Min(exposed.Length, 60)) + "_" + n++;
                    _toolMap[unique] = (c.Name, t.Name);
                }
            }
            RaiseChanged();
        }

        static readonly Regex Invalid = new Regex("[^a-zA-Z0-9_-]", RegexOptions.Compiled);

        /// <summary>Function names must match ^[a-zA-Z0-9_-]{1,64}$ for most APIs.</summary>
        static string MakeName(string server, string tool)
        {
            var name = Invalid.Replace(server, "_") + Separator + Invalid.Replace(tool, "_");
            return name.Length <= 64 ? name : name.Substring(0, 64);
        }

        void AddLog(McpServerStatus st, string line)
        {
            st.Log.Add($"{DateTime.Now:HH:mm:ss} {line}");
            if (st.Log.Count > MaxLogLines) st.Log.RemoveRange(0, st.Log.Count - MaxLogLines);
            RaiseChanged();
        }

        void Post(Action a)
        {
            if (_main == null || SynchronizationContext.Current == _main) a();
            else _main.Post(_ => a(), null);
        }

        void RaiseChanged() => Post(() => Changed?.Invoke());

        public void DisconnectAll()
        {
            try { _cts?.Cancel(); } catch { /* ignore */ }
            foreach (var c in _clients.Values)
            {
                try { c.Dispose(); } catch { /* ignore */ }
            }
            _clients.Clear();
            _status.Clear();
            _projectRoots.Clear();
            _toolMap.Clear();
        }

        public void Dispose() => DisconnectAll();
    }
}
