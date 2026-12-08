using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace AgentDesk.Mcp
{
    /// <summary>Moves JSON-RPC messages between this app and an MCP server.</summary>
    public interface IMcpTransport : IDisposable
    {
        /// <summary>Raised for every incoming message. May fire on a background thread.</summary>
        event Action<JObject> MessageReceived;
        event Action<string> Log;
        event Action<string> Closed;

        Task StartAsync(CancellationToken ct);
        Task SendAsync(JObject message, CancellationToken ct);
        void SetProtocolVersion(string version);
    }

    // ====================================================================== stdio

    /// <summary>
    /// Launches the server as a child process and speaks newline-delimited JSON-RPC over stdin/stdout,
    /// exactly like Claude Desktop does for "command"/"args" entries.
    /// </summary>
    public class StdioTransport : IMcpTransport
    {
        readonly McpServerConfig _cfg;
        readonly string _name;
        Process _proc;
        StreamWriter _stdin;
        readonly object _writeLock = new object();
        volatile bool _disposed;

        public event Action<JObject> MessageReceived;
        public event Action<string> Log;
        public event Action<string> Closed;

        public StdioTransport(string name, McpServerConfig cfg) { _name = name; _cfg = cfg; }

        public void SetProtocolVersion(string version) { }

        public Task StartAsync(CancellationToken ct)
        {
            var (file, args) = CommandResolver.Resolve(_cfg.Command, _cfg.Args);
            var psi = new ProcessStartInfo
            {
                FileName = file,
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = new UTF8Encoding(false),
                StandardErrorEncoding = new UTF8Encoding(false),
            };
            if (!string.IsNullOrWhiteSpace(_cfg.Cwd)) psi.WorkingDirectory = Environment.ExpandEnvironmentVariables(_cfg.Cwd);
            foreach (var kv in _cfg.Env) psi.EnvironmentVariables[kv.Key] = AppSettings.ResolveSecret(kv.Value);
            // Python servers: make stdout unbuffered UTF-8 so messages arrive promptly.
            if (!psi.EnvironmentVariables.ContainsKey("PYTHONUNBUFFERED")) psi.EnvironmentVariables["PYTHONUNBUFFERED"] = "1";
            if (!psi.EnvironmentVariables.ContainsKey("PYTHONIOENCODING")) psi.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8";

            Log?.Invoke($"$ {file} {args}");
            _proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
            try
            {
                if (!_proc.Start()) throw new InvalidOperationException("Process did not start.");
            }
            catch (Exception e)
            {
                throw new InvalidOperationException($"Could not start '{_cfg.Command}': {e.Message}. Is it installed and on PATH?", e);
            }

            _stdin = new StreamWriter(_proc.StandardInput.BaseStream, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
            _proc.Exited += (s, e) =>
            {
                if (_disposed) return;
                int code = -1;
                try { code = _proc.ExitCode; } catch { /* ignore */ }
                Closed?.Invoke($"process exited (code {code})");
            };

            var outThread = new Thread(ReadStdout) { IsBackground = true, Name = $"MCP-{_name}-out" };
            var errThread = new Thread(ReadStderr) { IsBackground = true, Name = $"MCP-{_name}-err" };
            outThread.Start();
            errThread.Start();
            return Task.CompletedTask;
        }

        void ReadStdout()
        {
            try
            {
                string line;
                while (!_disposed && (line = _proc.StandardOutput.ReadLine()) != null)
                {
                    line = line.Trim();
                    if (line.Length == 0) continue;
                    if (line[0] != '{')
                    {
                        Log?.Invoke("[stdout] " + line);
                        continue;
                    }
                    JObject msg;
                    try { msg = JObject.Parse(line); }
                    catch (JsonException) { Log?.Invoke("[stdout] " + line); continue; }
                    MessageReceived?.Invoke(msg);
                }
            }
            catch (Exception e)
            {
                if (!_disposed) Log?.Invoke("stdout reader stopped: " + e.Message);
            }
        }

        void ReadStderr()
        {
            try
            {
                string line;
                while (!_disposed && (line = _proc.StandardError.ReadLine()) != null)
                    if (line.Trim().Length > 0) Log?.Invoke(line);
            }
            catch { /* process gone */ }
        }

        public Task SendAsync(JObject message, CancellationToken ct)
        {
            if (_disposed || _proc == null || _proc.HasExited) throw new IOException($"MCP server '{_name}' is not running.");
            var line = message.ToString(Formatting.None);
            return Task.Run(() =>
            {
                lock (_writeLock) { _stdin.WriteLine(line); }
            }, ct);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _stdin?.Dispose(); } catch { /* ignore */ }
            try
            {
                if (_proc != null && !_proc.HasExited)
                {
                    if (CommandResolver.IsWindows)
                    {
                        // Kill the whole tree (uvx -> python) so no orphan server keeps the Unity port busy.
                        var kill = Process.Start(new ProcessStartInfo("taskkill", $"/T /F /PID {_proc.Id}") { CreateNoWindow = true, UseShellExecute = false });
                        kill?.WaitForExit(3000);
                    }
                    if (!_proc.HasExited) _proc.Kill();
                }
            }
            catch { /* already gone */ }
            try { _proc?.Dispose(); } catch { /* ignore */ }
        }
    }

    /// <summary>Finds executables the way a shell would, so configs copied from Claude Desktop work.</summary>
    public static class CommandResolver
    {
        public static bool IsWindows => Environment.OSVersion.Platform == PlatformID.Win32NT;

        public static (string file, string args) Resolve(string command, IList<string> args)
        {
            if (string.IsNullOrWhiteSpace(command)) throw new ArgumentException("MCP server has no \"command\".");
            command = Environment.ExpandEnvironmentVariables(command.Trim());
            var argString = string.Join(" ", (args ?? new List<string>()).Select(a => Quote(Environment.ExpandEnvironmentVariables(a ?? ""))));

            var full = FindOnPath(command) ?? command;
            if (IsWindows)
            {
                var ext = Path.GetExtension(full).ToLowerInvariant();
                if (ext == ".cmd" || ext == ".bat")
                    return ("cmd.exe", $"/d /s /c \"{Quote(full)} {argString}\"");
            }
            return (full, argString);
        }

        static string FindOnPath(string command)
        {
            if (Path.IsPathRooted(command)) return File.Exists(command) ? command : null;

            var exts = IsWindows
                ? new[] { "" }.Concat((Environment.GetEnvironmentVariable("PATHEXT") ?? ".EXE;.CMD;.BAT").Split(';').Where(e => e.Length > 0)).ToArray()
                : new[] { "" };

            var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).ToList();
            // Common install folders that GUI-launched apps may not have on PATH (uv, pipx, npm, cargo).
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            dirs.Add(Path.Combine(home, ".local", "bin"));
            dirs.Add(Path.Combine(home, ".cargo", "bin"));
            if (IsWindows) dirs.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm"));
            else { dirs.Add("/usr/local/bin"); dirs.Add("/opt/homebrew/bin"); }

            foreach (var dir in dirs.Where(d => !string.IsNullOrWhiteSpace(d)))
            {
                foreach (var ext in exts)
                {
                    try
                    {
                        var candidate = Path.Combine(dir.Trim('"'), command + ext);
                        if (File.Exists(candidate)) return candidate;
                    }
                    catch (ArgumentException) { /* bad PATH entry */ }
                }
            }
            return null;
        }

        /// <summary>Windows command-line quoting (CommandLineToArgvW rules).</summary>
        public static string Quote(string arg)
        {
            if (arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '"', '\n' }) < 0) return arg;
            var sb = new StringBuilder("\"");
            int backslashes = 0;
            foreach (var c in arg)
            {
                if (c == '\\') { backslashes++; continue; }
                if (c == '"') { sb.Append('\\', backslashes * 2 + 1); sb.Append('"'); }
                else { sb.Append('\\', backslashes); sb.Append(c); }
                backslashes = 0;
            }
            sb.Append('\\', backslashes * 2);
            sb.Append('"');
            return sb.ToString();
        }
    }

    // ====================================================================== Streamable HTTP

    /// <summary>
    /// MCP "Streamable HTTP" transport: every message is a POST; the reply is JSON or an SSE stream.
    /// Used for "url" entries (e.g. MCP for Unity in HTTP mode: http://localhost:8080/mcp).
    /// </summary>
    public class StreamableHttpTransport : IMcpTransport
    {
        readonly McpServerConfig _cfg;
        readonly string _name;
        string _sessionId;
        string _protocolVersion;
        volatile bool _disposed;

        public event Action<JObject> MessageReceived;
        public event Action<string> Log;
        public event Action<string> Closed;

        public StreamableHttpTransport(string name, McpServerConfig cfg) { _name = name; _cfg = cfg; }

        public void SetProtocolVersion(string version) { _protocolVersion = version; }

        public Task StartAsync(CancellationToken ct)
        {
            Log?.Invoke("POST " + _cfg.Url);
            return Task.CompletedTask;
        }

        Dictionary<string, string> Headers()
        {
            var h = _cfg.Headers.ToDictionary(kv => kv.Key, kv => AppSettings.ResolveSecret(kv.Value));
            if (!string.IsNullOrEmpty(_sessionId)) h["Mcp-Session-Id"] = _sessionId;
            if (!string.IsNullOrEmpty(_protocolVersion)) h["MCP-Protocol-Version"] = _protocolVersion;
            return h;
        }

        public async Task SendAsync(JObject message, CancellationToken ct)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(StreamableHttpTransport));

            using (var req = Http.JsonRequest(HttpMethod.Post, _cfg.Url, message, Headers(), "application/json, text/event-stream"))
            using (var resp = await Http.Client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                if (resp.Headers.TryGetValues("Mcp-Session-Id", out var sid)) _sessionId = sid.FirstOrDefault() ?? _sessionId;

                if ((int)resp.StatusCode == 404 && _sessionId != null)
                {
                    Closed?.Invoke("session expired (HTTP 404)");
                    throw new IOException($"MCP server '{_name}' session expired.");
                }
                await Http.EnsureOk(resp, $"MCP '{_name}'");
                if ((int)resp.StatusCode == 202 || resp.Content == null) return;

                if (Http.IsEventStream(resp))
                {
                    using (var s = await resp.Content.ReadAsStreamAsync())
                    {
                        await Sse.ReadAsync(s, (evt, data) =>
                        {
                            Dispatch(data);
                            return true;
                        }, ct);
                    }
                }
                else
                {
                    var text = await resp.Content.ReadAsStringAsync();
                    if (!string.IsNullOrWhiteSpace(text)) Dispatch(text);
                }
            }
        }

        void Dispatch(string json)
        {
            JToken tok;
            try { tok = JToken.Parse(json); }
            catch (JsonException) { Log?.Invoke("non-JSON reply: " + json); return; }
            if (tok is JArray batch)
                foreach (var m in batch.OfType<JObject>()) MessageReceived?.Invoke(m);
            else if (tok is JObject o)
                MessageReceived?.Invoke(o);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (string.IsNullOrEmpty(_sessionId)) return;
            try
            {
                // Best effort: tell the server we're done with this session.
                var req = new HttpRequestMessage(HttpMethod.Delete, _cfg.Url);
                req.Headers.TryAddWithoutValidation("Mcp-Session-Id", _sessionId);
                Http.Client.SendAsync(req).ContinueWith(t => req.Dispose());
            }
            catch { /* ignore */ }
        }
    }
}
