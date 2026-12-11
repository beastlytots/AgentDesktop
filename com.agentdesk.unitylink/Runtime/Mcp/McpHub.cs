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

        // ------------------------------------------------------------------ built-in tools

        /// <summary>Built-in tools the app adds itself (read-only, never need approval).</summary>
        public const string BuiltInPrefix = "klink" + Separator;
        public const string ListResourcesTool = BuiltInPrefix + "list_resources";
        public const string ReadResourceTool = BuiltInPrefix + "read_resource";

        public static bool IsBuiltIn(string exposedName) => exposedName != null && exposedName.StartsWith(BuiltInPrefix, StringComparison.Ordinal);

        bool AnyResources => _clients.Values.Any(c => c.IsConnected && c.HasResources);

        static IEnumerable<ToolSpec> BuiltInSpecs()
        {
            yield return new ToolSpec
            {
                Name = ListResourcesTool,
                Description = "List the readable MCP resources: live Unity editor state, project info, scene, prefab, camera and test data. " +
                              "Resources are cheap, read-only and up to date - read them to check the situation before using tools. " +
                              "URIs with {placeholders} are templates: fill them in before reading.",
                InputSchema = JObject.Parse(@"{""type"":""object"",""properties"":{""server"":{""type"":""string"",""description"":""Optional: only list this MCP server's resources""}}}")
            };
            yield return new ToolSpec
            {
                Name = ReadResourceTool,
                Description = "Read an MCP resource by URI. Useful ones for MCP for Unity: mcpforunity://editor/state (is Unity compiling? ready for tools? why not?), " +
                              "mcpforunity://project/info (project folder, Unity version, render pipeline, installed UI/input packages), mcpforunity://menu-items. " +
                              "Call " + ListResourcesTool + " to see everything available.",
                InputSchema = JObject.Parse(@"{""type"":""object"",""properties"":{""uri"":{""type"":""string"",""description"":""Resource URI, e.g. mcpforunity://editor/state""},""server"":{""type"":""string"",""description"":""Optional: MCP server name if several servers are connected""}},""required"":[""uri""]}")
            };
        }

        /// <summary>
        /// Tools for the model, names prefixed with their server. include(server, tool) can hide tools
        /// (Settings tool filter, essentials-only providers). Resource tools are added when a server has resources.
        /// </summary>
        public List<ToolSpec> GetToolSpecs(Func<string, string, bool> include = null)
        {
            var list = new List<ToolSpec>();
            foreach (var kv in _toolMap)
            {
                if (!_clients.TryGetValue(kv.Value.server, out var c) || !c.IsConnected) continue;
                if (include != null && !include(kv.Value.server, kv.Value.tool)) continue;
                var tool = c.Tools.FirstOrDefault(t => t.Name == kv.Value.tool);
                if (tool == null) continue;
                list.Add(new ToolSpec { Name = kv.Key, Description = tool.Description, InputSchema = tool.InputSchema });
            }
            if (AnyResources) list.AddRange(BuiltInSpecs());
            return list;
        }

        /// <summary>Every connected server's tools (for the Settings tool filter).</summary>
        public Dictionary<string, List<McpTool>> ToolsByServer() =>
            _clients.Values.Where(c => c.IsConnected).ToDictionary(c => c.Name, c => c.Tools.ToList());

        /// <summary>Names of a connected server's tools (empty if not connected).</summary>
        public List<string> ToolNames(string server) =>
            _clients.TryGetValue(server, out var c) && c.IsConnected ? c.Tools.Select(t => t.Name).ToList() : new List<string>();

        /// <summary>True if this server has a tool with that name (e.g. "read_console" means MCP for Unity).</summary>
        public bool ServerHasTool(string server, string tool) =>
            _clients.TryGetValue(server, out var c) && c.IsConnected && c.Tools.Any(t => t.Name == tool);

        /// <summary>Calls a tool on a specific server directly (used by the app itself, e.g. the compile check).</summary>
        public async Task<McpToolResult> CallOnServerAsync(string server, string tool, JObject args, CancellationToken ct)
        {
            if (!_clients.TryGetValue(server, out var client) || !client.IsConnected)
                return new McpToolResult { IsError = true, Text = $"MCP server '{server}' is not connected." };
            return await client.CallToolAsync(tool, args ?? new JObject(), ct);
        }

        /// <summary>Reads a resource from a specific server.</summary>
        public async Task<McpToolResult> ReadResourceOnServerAsync(string server, string uri, CancellationToken ct)
        {
            if (!_clients.TryGetValue(server, out var client) || !client.IsConnected)
                return new McpToolResult { IsError = true, Text = $"MCP server '{server}' is not connected." };
            return await client.ReadResourceAsToolResultAsync(uri, ct);
        }

        readonly Dictionary<string, List<McpResource>> _resourceCache = new Dictionary<string, List<McpResource>>();

        async Task<McpToolResult> CallBuiltInAsync(string name, JObject args, CancellationToken ct)
        {
            var only = (string)args?["server"];
            var servers = _clients.Values.Where(c => c.IsConnected && c.HasResources && (string.IsNullOrEmpty(only) || c.Name == only)).ToList();
            if (servers.Count == 0)
                return new McpToolResult { IsError = true, Text = string.IsNullOrEmpty(only) ? "No connected MCP server offers resources." : $"MCP server '{only}' is not connected or has no resources." };

            if (name == ListResourcesTool)
            {
                var sb = new StringBuilder();
                foreach (var c in servers)
                {
                    List<McpResource> res;
                    try { res = await c.ListResourcesAsync(ct); _resourceCache[c.Name] = res; }
                    catch (Exception e) when (!(e is OperationCanceledException)) { sb.AppendLine($"## {c.Name}: could not list resources ({e.Message})"); continue; }
                    sb.AppendLine($"## Server '{c.Name}' ({res.Count} resources)");
                    foreach (var r in res.OrderBy(r => r.IsTemplate).ThenBy(r => r.Uri))
                    {
                        var desc = (r.Description ?? r.Name ?? "").Split('\n')[0].Trim();
                        if (desc.Length > 160) desc = desc.Substring(0, 160) + "...";
                        sb.AppendLine($"- {r.Uri}{(r.IsTemplate ? " (template)" : "")}{(desc.Length > 0 ? " - " + desc : "")}");
                    }
                    sb.AppendLine();
                }
                return new McpToolResult { Text = sb.ToString().TrimEnd() };
            }

            if (name == ReadResourceTool)
            {
                var uri = ((string)args?["uri"] ?? "").Trim();
                if (uri.Length == 0) return new McpToolResult { IsError = true, Text = "Missing \"uri\"." };

                // Prefer the server that listed this URI (or a matching template); otherwise try each one.
                var ordered = servers.OrderByDescending(c => _resourceCache.TryGetValue(c.Name, out var rs) && rs.Any(r =>
                    r.Uri == uri || (r.IsTemplate && r.Uri != null && r.Uri.IndexOf('{') > 0 && uri.StartsWith(r.Uri.Substring(0, r.Uri.IndexOf('{')), StringComparison.Ordinal)))).ToList();
                Exception last = null;
                foreach (var c in ordered)
                {
                    try { return await c.ReadResourceAsToolResultAsync(uri, ct); }
                    catch (Exception e) when (!(e is OperationCanceledException)) { last = e; }
                }
                return new McpToolResult { IsError = true, Text = $"Could not read {uri}: {last?.Message}. Call {ListResourcesTool} to see valid URIs." };
            }

            return new McpToolResult { IsError = true, Text = $"Unknown built-in tool '{name}'." };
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
            if (IsBuiltIn(exposedName)) return await CallBuiltInAsync(exposedName, args, ct);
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
            _resourceCache.Clear();
            _toolMap.Clear();
        }

        public void Dispose() => DisconnectAll();
    }
}
