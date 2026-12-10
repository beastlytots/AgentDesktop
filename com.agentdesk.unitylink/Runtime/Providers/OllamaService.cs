using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace AgentDesk
{
    public class OllamaModelInfo
    {
        public string Name;
        public long SizeBytes;
        public string ParameterSize;
        public string Quantization;
        public string Family;

        public string SizeText => SizeBytes <= 0 ? "" : SizeBytes >= 1L << 30 ? $"{SizeBytes / (double)(1L << 30):0.0} GB" : $"{SizeBytes / (double)(1L << 20):0} MB";
    }

    public class OllamaModelDetails
    {
        public List<string> Capabilities = new List<string>();
        public int ContextLength;
        public bool SupportsTools => Capabilities.Contains("tools");
        public bool SupportsThinking => Capabilities.Contains("thinking");
    }

    /// <summary>
    /// Talks to a local Ollama install: is it running, which models are installed, download (pull)
    /// and delete models, and start the server if it isn't running.
    /// </summary>
    public static class OllamaService
    {
        public const string DefaultUrl = "http://localhost:11434";
        public const string DownloadPage = "https://ollama.com/download";
        public const string LibraryPage = "https://ollama.com/library";
        /// <summary>Official Windows installer (always the latest release).</summary>
        public const string WindowsInstallerUrl = "https://ollama.com/download/OllamaSetup.exe";

        public static bool CanInstallFromApp => Environment.OSVersion.Platform == PlatformID.Win32NT;

        /// <summary>Downloads the official Ollama installer to the temp folder. progress: 0..1, or -1 if size unknown.</summary>
        public static async Task<string> DownloadInstallerAsync(Action<double, long> progress, CancellationToken ct)
        {
            var target = Path.Combine(Path.GetTempPath(), "OllamaSetup.exe");
            var part = target + ".part";
            using (var resp = await Http.Client.GetAsync(WindowsInstallerUrl, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                await Http.EnsureOk(resp, "Ollama download");
                var total = resp.Content.Headers.ContentLength ?? -1;
                using (var src = await resp.Content.ReadAsStreamAsync())
                using (var dst = File.Create(part))
                {
                    var buffer = new byte[1 << 16];
                    long done = 0;
                    int read;
                    var lastReport = DateTime.MinValue;
                    while ((read = await src.ReadAsync(buffer, 0, buffer.Length, ct)) > 0)
                    {
                        await dst.WriteAsync(buffer, 0, read, ct);
                        done += read;
                        if ((DateTime.UtcNow - lastReport).TotalMilliseconds > 200)
                        {
                            lastReport = DateTime.UtcNow;
                            progress?.Invoke(total > 0 ? done / (double)total : -1, done);
                        }
                    }
                }
            }
            if (File.Exists(target)) File.Delete(target);
            File.Move(part, target);
            return target;
        }

        /// <summary>Opens the installer's normal setup window (the user clicks through it).</summary>
        public static bool RunInstaller(string installerPath, out string message)
        {
            try
            {
                Process.Start(new ProcessStartInfo(installerPath) { UseShellExecute = true });
                message = "Ollama setup is open - finish it, then " + AppInfo.Name + " will detect Ollama.";
                return true;
            }
            catch (Exception e)
            {
                message = "Could not start the Ollama installer: " + e.Message;
                return false;
            }
        }

        /// <summary>Polls until Ollama is installed and answering, or the timeout passes.</summary>
        public static async Task<bool> WaitForInstallAsync(string baseUrl, TimeSpan timeout, CancellationToken ct)
        {
            var end = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < end && !ct.IsCancellationRequested)
            {
                if (await GetVersionAsync(baseUrl, 1500) != null) return true;
                if (IsInstalled && TryStartServer(out _))
                {
                    for (int i = 0; i < 20 && !ct.IsCancellationRequested; i++)
                    {
                        await Task.Delay(500, ct);
                        if (await GetVersionAsync(baseUrl, 1000) != null) return true;
                    }
                }
                await Task.Delay(2000, ct);
            }
            return false;
        }

        static Process _startedServer;

        /// <summary>"http://host:11434/v1/" or ".../api" -> "http://host:11434".</summary>
        public static string Root(string baseUrl)
        {
            var u = string.IsNullOrWhiteSpace(baseUrl) ? DefaultUrl : baseUrl.Trim().TrimEnd('/');
            foreach (var suffix in new[] { "/v1", "/api" })
                if (u.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) u = u.Substring(0, u.Length - suffix.Length);
            return u;
        }

        /// <summary>Returns the Ollama version, or null if it isn't reachable.</summary>
        public static async Task<string> GetVersionAsync(string baseUrl, int timeoutMs = 2500)
        {
            try
            {
                using (var cts = new CancellationTokenSource(timeoutMs))
                using (var resp = await Http.Client.GetAsync(Root(baseUrl) + "/api/version", cts.Token))
                {
                    if (!resp.IsSuccessStatusCode) return null;
                    var json = JObject.Parse(await resp.Content.ReadAsStringAsync());
                    return (string)json["version"] ?? "unknown";
                }
            }
            catch
            {
                return null;
            }
        }

        public static async Task<List<OllamaModelInfo>> ListModelsAsync(string baseUrl)
        {
            using (var cts = new CancellationTokenSource(10000))
            using (var resp = await Http.Client.GetAsync(Root(baseUrl) + "/api/tags", cts.Token))
            {
                await Http.EnsureOk(resp, "Ollama");
                var json = JObject.Parse(await resp.Content.ReadAsStringAsync());
                return (json["models"] as JArray ?? new JArray()).Select(m => new OllamaModelInfo
                {
                    Name = (string)m["name"] ?? (string)m["model"],
                    SizeBytes = (long?)m["size"] ?? 0,
                    ParameterSize = (string)m["details"]?["parameter_size"],
                    Quantization = (string)m["details"]?["quantization_level"],
                    Family = (string)m["details"]?["family"]
                }).Where(m => !string.IsNullOrEmpty(m.Name)).OrderBy(m => m.Name).ToList();
            }
        }

        public static async Task<OllamaModelDetails> ShowAsync(string baseUrl, string model)
        {
            var details = new OllamaModelDetails();
            using (var cts = new CancellationTokenSource(10000))
            using (var req = Http.JsonRequest(HttpMethod.Post, Root(baseUrl) + "/api/show", new JObject { ["model"] = model }, null, "application/json"))
            using (var resp = await Http.Client.SendAsync(req, cts.Token))
            {
                await Http.EnsureOk(resp, "Ollama");
                var json = JObject.Parse(await resp.Content.ReadAsStringAsync());
                if (json["capabilities"] is JArray caps) details.Capabilities = caps.Select(c => (string)c).ToList();
                if (json["model_info"] is JObject info)
                {
                    var ctxProp = info.Properties().FirstOrDefault(p => p.Name.EndsWith(".context_length"));
                    if (ctxProp != null && ctxProp.Value.Type == JTokenType.Integer) details.ContextLength = (int)ctxProp.Value;
                }
            }
            return details;
        }

        /// <summary>Downloads a model. progress(status, fraction 0..1 or -1 when unknown).</summary>
        public static async Task PullAsync(string baseUrl, string model, Action<string, double> progress, CancellationToken ct)
        {
            using (var req = Http.JsonRequest(HttpMethod.Post, Root(baseUrl) + "/api/pull", new JObject { ["model"] = model, ["stream"] = true }, null, "application/x-ndjson"))
            using (var resp = await Http.Client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                await Http.EnsureOk(resp, "Ollama pull");
                using (var s = await resp.Content.ReadAsStreamAsync())
                {
                    await Ndjson.ReadAsync(s, line =>
                    {
                        if (line["error"] != null) throw new ProviderException("Ollama pull: " + line["error"]);
                        var status = (string)line["status"] ?? "";
                        var total = (long?)line["total"] ?? 0;
                        var done = (long?)line["completed"] ?? 0;
                        progress?.Invoke(status, total > 0 ? done / (double)total : -1);
                        return true;
                    }, ct);
                }
            }
        }

        public static async Task DeleteAsync(string baseUrl, string model)
        {
            using (var req = Http.JsonRequest(HttpMethod.Delete, Root(baseUrl) + "/api/delete", new JObject { ["model"] = model }, null, "application/json"))
            using (var resp = await Http.Client.SendAsync(req))
                await Http.EnsureOk(resp, "Ollama delete");
        }

        /// <summary>Finds ollama(.exe) on PATH or in its default install folders.</summary>
        public static string FindExecutable()
        {
            var isWin = Environment.OSVersion.Platform == PlatformID.Win32NT;
            var exe = isWin ? "ollama.exe" : "ollama";
            var candidates = new List<string>();
            foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
                if (!string.IsNullOrWhiteSpace(dir)) candidates.Add(Path.Combine(dir.Trim('"'), exe));
            if (isWin)
            {
                candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Ollama", exe));
                candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Ollama", exe));
            }
            else
            {
                candidates.Add("/usr/local/bin/ollama");
                candidates.Add("/usr/bin/ollama");
                candidates.Add("/opt/homebrew/bin/ollama");
                candidates.Add("/Applications/Ollama.app/Contents/Resources/ollama");
            }
            foreach (var c in candidates)
            {
                try { if (File.Exists(c)) return c; }
                catch { /* bad PATH entry */ }
            }
            return null;
        }

        public static bool IsInstalled => FindExecutable() != null;

        /// <summary>Starts "ollama serve" in the background (hidden window). It keeps running after AgentDesk closes.</summary>
        public static bool TryStartServer(out string message)
        {
            var exe = FindExecutable();
            if (exe == null)
            {
                message = "Ollama is not installed. Download it from " + DownloadPage;
                return false;
            }
            try
            {
                if (_startedServer != null && !_startedServer.HasExited)
                {
                    message = "Ollama is already starting.";
                    return true;
                }
                _startedServer = Process.Start(new ProcessStartInfo(exe, "serve")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = false,
                    RedirectStandardError = false
                });
                message = "Starting Ollama...";
                return _startedServer != null;
            }
            catch (Exception e)
            {
                message = "Could not start Ollama: " + e.Message;
                return false;
            }
        }

        /// <summary>Checks Ollama is up; optionally starts it and waits up to ~20 s.</summary>
        public static async Task<(bool running, string message)> EnsureRunningAsync(string baseUrl, bool autoStart)
        {
            var v = await GetVersionAsync(baseUrl);
            if (v != null) return (true, $"Ollama {v} is running.");
            if (!autoStart) return (false, "Ollama is not running.");

            var root = Root(baseUrl);
            if (!root.Contains("localhost") && !root.Contains("127.0.0.1"))
                return (false, $"Ollama at {root} is not reachable.");

            if (!TryStartServer(out var msg)) return (false, msg);
            for (int i = 0; i < 40; i++)
            {
                await Task.Delay(500);
                v = await GetVersionAsync(baseUrl, 1000);
                if (v != null) return (true, $"Started Ollama {v}.");
            }
            return (false, "Started Ollama but it didn't answer within 20 seconds.");
        }
    }
}
