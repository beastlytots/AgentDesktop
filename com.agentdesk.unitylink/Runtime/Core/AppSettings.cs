using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Serialization;
using UnityEngine;

namespace AgentDesk
{
    [JsonConverter(typeof(StringEnumConverter))]
    public enum ProviderKind
    {
        /// <summary>Any /v1/chat/completions server: Poolside, Ollama, LM Studio, vLLM, OpenRouter, NVIDIA NIM...</summary>
        OpenAICompatible,
        /// <summary>Google AI Studio native API (Gemma / Gemini models).</summary>
        Gemini,
        /// <summary>Local Ollama native API (/api/chat): context length control, thinking, auto tool fallback.</summary>
        Ollama,
        /// <summary>OpenAI Responses API (/v1/responses): ChatGPT and Codex models, reasoning, tool calling.</summary>
        OpenAIResponses
    }

    [JsonConverter(typeof(StringEnumConverter))]
    public enum ToolMode
    {
        /// <summary>Use the API's own function-calling fields.</summary>
        Native,
        /// <summary>Describe tools in the system prompt and parse &lt;tool_call&gt; blocks from the text (for models without function calling).</summary>
        Prompted,
        /// <summary>Never offer tools.</summary>
        None
    }

    [Serializable]
    public class ProviderConfig
    {
        public string Id = Ids.New("p_");
        public string DisplayName = "New provider";
        public ProviderKind Kind = ProviderKind.OpenAICompatible;
        public string BaseUrl = "http://localhost:11434/v1";
        /// <summary>Raw key, or "env:VAR_NAME" to read it from an environment variable.</summary>
        public string ApiKey = "";
        public string Model = "";
        public ToolMode ToolMode = ToolMode.Native;
        /// <summary>Put the system prompt in the first user message (Gemma on Google AI Studio rejects system instructions).</summary>
        public bool FoldSystemIntoUser;
        public float Temperature = 0.3f;
        public int MaxTokens = 0;
        /// <summary>Ollama only: context window (num_ctx). MCP tool lists need a large one.</summary>
        public int ContextLength = 32768;
        /// <summary>Ollama only: how long the model stays loaded in memory after a request ("30m", "-1" = forever).</summary>
        public string KeepAlive = "30m";
        /// <summary>Ollama: ask thinking-capable models to show their reasoning. OpenAI Responses: request reasoning summaries.</summary>
        public bool Think;
        /// <summary>OpenAI Responses only: reasoning effort (none, minimal, low, medium, high, xhigh). Empty = don't send.</summary>
        public string ReasoningEffort = "";
        /// <summary>Send pictures (attachments, tool screenshots) to this model. Turn off for text-only models.</summary>
        public bool SendImages = true;
        public Dictionary<string, string> ExtraHeaders = new Dictionary<string, string>();

        public ProviderConfig Clone() => JsonConvert.DeserializeObject<ProviderConfig>(JsonConvert.SerializeObject(this, AgentJson.Settings), AgentJson.Settings);
    }

    /// <summary>Same shape as an entry in Claude Desktop's "mcpServers" config.</summary>
    [Serializable]
    public class McpServerConfig
    {
        // stdio
        public string Command;
        public List<string> Args = new List<string>();
        public Dictionary<string, string> Env = new Dictionary<string, string>();
        public string Cwd;
        // streamable HTTP
        public string Url;
        public Dictionary<string, string> Headers = new Dictionary<string, string>();
        // common
        public string Type;
        public bool Disabled;
        public int TimeoutSeconds = 180;

        [JsonIgnore] public bool IsHttp => !string.IsNullOrWhiteSpace(Url) || string.Equals(Type, "http", StringComparison.OrdinalIgnoreCase) || string.Equals(Type, "streamable-http", StringComparison.OrdinalIgnoreCase);
    }

    [Serializable]
    public class AppSettings
    {
        public const string FileName = "agentdesk_settings.json";

        public List<ProviderConfig> Providers = new List<ProviderConfig>();
        public string ActiveProviderId;
        public Dictionary<string, McpServerConfig> McpServers = new Dictionary<string, McpServerConfig>();
        public string SystemPrompt = DefaultSystemPrompt;
        public bool AutoApproveTools;
        public List<string> AlwaysAllowedTools = new List<string>();
        public int MaxToolIterations = 30;
        public int MaxToolResultChars = 30000;
        public string OllamaUrl = OllamaService.DefaultUrl;
        /// <summary>Start "ollama serve" when the app opens if an Ollama provider exists and it isn't running.</summary>
        public bool AutoStartOllama = true;
        /// <summary>Most images sent with one request (newest first); older ones stay visible in the chat only.</summary>
        public int MaxImagesPerRequest = 6;
        /// <summary>Show images that tools save to disk (e.g. screenshots written into the Unity project).</summary>
        public bool ShowImagesFromToolPaths = true;
        /// <summary>
        /// Add uv's --system-certs to every uvx server so it trusts the Windows certificate store.
        /// Fixes TLS/download errors behind corporate proxies and antivirus HTTPS scanning.
        /// </summary>
        public bool UvSystemCerts = true;
        /// <summary>Bumped when new default providers are added, so existing installs get them once.</summary>
        public int SettingsVersion;
        public const int CurrentSettingsVersion = 2;

        public const string DefaultSystemPrompt =
@"You are AgentDesk, a game-development assistant connected to a running Unity 6 Editor through MCP tools.
- Use the tools to inspect the project (scenes, GameObjects, scripts, console) before changing it.
- Prefer small, verifiable steps. After creating or editing scripts, read the Unity console for compile errors and fix them.
- When a tool fails, read the error, adjust the arguments and retry instead of guessing.
- Explain briefly what you did and what the user should check.";

        [JsonIgnore] public ProviderConfig ActiveProvider =>
            Providers.FirstOrDefault(p => p.Id == ActiveProviderId) ?? Providers.FirstOrDefault();

        // ------------------------------------------------------------------ persistence

        /// <summary>
        /// Folder holding settings and conversations. If a settings file sits next to the .exe
        /// (or the project folder in the Editor) the app runs "portable" from there; otherwise it
        /// uses Application.persistentDataPath.
        /// </summary>
        public static string DataFolder
        {
            get
            {
                var portable = PortableFolder;
                if (portable != null && File.Exists(Path.Combine(portable, FileName))) return portable;
                return Application.persistentDataPath;
            }
        }

        public static string PortableFolder
        {
            get
            {
                try { return Directory.GetParent(Application.dataPath)?.FullName; }
                catch { return null; }
            }
        }

        public static string FilePath => Path.Combine(DataFolder, FileName);

        /// <summary>Copy of the last settings saved with providers in them, used to recover from a damaged file.</summary>
        public const string BackupFileName = "agentdesk_settings.backup.json";
        public static string BackupPath => Path.Combine(DataFolder, BackupFileName);

        /// <summary>Set when the last Load had to repair or recover the settings (shown in the status bar).</summary>
        public static string LastLoadProblem { get; private set; }

        public static AppSettings Load()
        {
            var s = LoadFrom(FilePath, BackupPath, out var problem, out var needsSave);
            LastLoadProblem = problem;
            if (problem != null) Debug.LogWarning("[AgentDesk] " + problem);
            if (needsSave)
            {
                var err = s.Save();
                if (err != null) Debug.LogError("[AgentDesk] " + err);
            }
            else if (s.Providers.Count > 0 && !File.Exists(BackupPath))
            {
                // Settings from an older version have no backup yet: make one now.
                try { WriteAtomic(BackupPath, JsonConvert.SerializeObject(s, AgentJson.Settings)); }
                catch (Exception e) { Debug.LogWarning("[AgentDesk] Could not write settings backup: " + e.Message); }
            }
            return s;
        }

        /// <summary>
        /// Reads settings without ever throwing away the user's data:
        /// a locked file is retried, an unreadable file is copied aside instead of being overwritten,
        /// and providers missing from the file (e.g. another tool rewrote it with only "mcpServers")
        /// are restored from the backup copy. Uses no Unity APIs, so it can be tested outside Unity.
        /// </summary>
        public static AppSettings LoadFrom(string path, string backupPath, out string problem, out bool needsSave)
        {
            problem = null;
            needsSave = false;
            AppSettings s = null;

            if (File.Exists(path))
            {
                string text = null;
                try { text = ReadSharedWithRetry(path); }
                catch (Exception e) { problem = $"Could not open {Path.GetFileName(path)}: {e.Message}."; }

                if (text != null)
                {
                    try
                    {
                        s = string.IsNullOrWhiteSpace(text) ? null : JsonConvert.DeserializeObject<AppSettings>(text, AgentJson.Settings);
                        if (s == null) problem = $"{Path.GetFileName(path)} was empty.";
                    }
                    catch (Exception e)
                    {
                        var copy = Path.Combine(Path.GetDirectoryName(path) ?? "", $"agentdesk_settings.unreadable-{DateTime.Now:yyyyMMdd-HHmmss}.json");
                        try { File.Copy(path, copy, true); } catch { /* best effort */ }
                        problem = $"{Path.GetFileName(path)} could not be read ({e.Message}). A copy was kept as {Path.GetFileName(copy)}.";
                        s = null;
                    }
                }
            }

            bool missingProviders = s == null || s.Providers == null || s.Providers.Count == 0;
            if (missingProviders && backupPath != null && File.Exists(backupPath))
            {
                try
                {
                    var b = JsonConvert.DeserializeObject<AppSettings>(ReadSharedWithRetry(backupPath), AgentJson.Settings);
                    if (b?.Providers != null && b.Providers.Count > 0)
                    {
                        // Keep the newer MCP servers from the main file (e.g. written by the MCP for Unity connector).
                        var servers = s?.McpServers;
                        s = b;
                        if (servers != null && servers.Count > 0) s.McpServers = servers;
                        problem = (problem != null ? problem + " " : "") + "Model providers were restored from the backup copy of the settings.";
                        missingProviders = false;
                        needsSave = true;
                    }
                }
                catch (Exception)
                {
                    // Backup unreadable too: fall through to defaults.
                }
            }

            if (s == null)
            {
                s = CreateDefault();
                needsSave = true;
            }
            else if (missingProviders)
            {
                // File was created by another tool (e.g. the MCP for Unity connector) before AgentDesk
                // ever ran: add the default providers and keep its servers.
                var d0 = CreateDefault();
                s.Providers = d0.Providers;
                s.ActiveProviderId = d0.ActiveProviderId;
                s.SettingsVersion = CurrentSettingsVersion;
                needsSave = true;
            }
            else if (s.SettingsVersion < CurrentSettingsVersion)
            {
                // Added in version 2: ChatGPT and Codex through the OpenAI API.
                if (s.Providers.All(p => p.Id != "openai-chatgpt")) s.Providers.Add(Presets.ChatGPT());
                if (s.Providers.All(p => p.Id != "openai-codex")) s.Providers.Add(Presets.Codex());
                s.SettingsVersion = CurrentSettingsVersion;
                needsSave = true;
            }

            s.Normalize();
            return s;
        }

        /// <summary>Saves to the settings file. Returns null on success, otherwise an error message.</summary>
        public string Save()
        {
            try
            {
                SaveTo(FilePath, BackupPath);
                return null;
            }
            catch (Exception e)
            {
                var msg = $"Could not save settings to {FilePath}: {e.Message}";
                Debug.LogError("[AgentDesk] " + msg);
                return msg;
            }
        }

        /// <summary>
        /// Writes atomically (temp file, then swap) so other programs reading the file, such as MCP for Unity,
        /// never see half-written JSON. Also refreshes the backup copy. Throws on failure.
        /// </summary>
        public void SaveTo(string path, string backupPath)
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var json = JsonConvert.SerializeObject(this, AgentJson.Settings);
            WriteAtomic(path, json);
            if (backupPath != null && Providers != null && Providers.Count > 0)
            {
                try { WriteAtomic(backupPath, json); }
                catch (Exception) { /* the main file was saved; the backup is a bonus */ }
            }
        }

        static void WriteAtomic(string path, string text)
        {
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, text);
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    if (File.Exists(path)) File.Replace(tmp, path, null);
                    else File.Move(tmp, path);
                    return;
                }
                catch (IOException) when (attempt < 5)
                {
                    System.Threading.Thread.Sleep(60); // another program has it open for a moment
                }
                catch (Exception e) when (e is PlatformNotSupportedException || e is NotSupportedException || e is NotImplementedException)
                {
                    // No atomic replace on this file system: plain overwrite.
                    File.Copy(tmp, path, true);
                    File.Delete(tmp);
                    return;
                }
            }
        }

        static string ReadSharedWithRetry(string path)
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var sr = new StreamReader(fs))
                        return sr.ReadToEnd();
                }
                catch (IOException) when (attempt < 5)
                {
                    System.Threading.Thread.Sleep(80);
                }
            }
        }

        /// <summary>
        /// Reads just the "mcpServers" block from disk (null if unreadable). Used to pick up changes
        /// another tool (MCP for Unity's AgentDesk client) wrote while the app is running.
        /// </summary>
        public static Dictionary<string, McpServerConfig> ReadMcpServersFromDisk()
        {
            try
            {
                if (!File.Exists(FilePath)) return null;
                var text = ReadSharedWithRetry(FilePath);
                var s = JsonConvert.DeserializeObject<AppSettings>(text, AgentJson.Settings);
                if (s == null) return null;
                s.Normalize();
                return s.McpServers;
            }
            catch
            {
                return null; // half-written file: try again on the next change
            }
        }

        public static string McpServersSignature(Dictionary<string, McpServerConfig> servers) =>
            JsonConvert.SerializeObject(servers ?? new Dictionary<string, McpServerConfig>(), AgentJson.Compact);

        public AppSettings Clone()
        {
            var c = JsonConvert.DeserializeObject<AppSettings>(JsonConvert.SerializeObject(this, AgentJson.Settings), AgentJson.Settings);
            c.Normalize();
            return c;
        }

        internal void Normalize()
        {
            Providers ??= new List<ProviderConfig>();
            McpServers ??= new Dictionary<string, McpServerConfig>();
            AlwaysAllowedTools ??= new List<string>();
            if (string.IsNullOrWhiteSpace(SystemPrompt)) SystemPrompt = DefaultSystemPrompt;
            if (MaxToolIterations <= 0) MaxToolIterations = 30;
            if (MaxToolResultChars <= 1000) MaxToolResultChars = 30000;
            if (MaxImagesPerRequest < 0) MaxImagesPerRequest = 6;
            if (string.IsNullOrWhiteSpace(OllamaUrl)) OllamaUrl = OllamaService.DefaultUrl;
            foreach (var p in Providers) p.ExtraHeaders ??= new Dictionary<string, string>();
            foreach (var m in McpServers.Values)
            {
                m.Args ??= new List<string>();
                m.Env ??= new Dictionary<string, string>();
                m.Headers ??= new Dictionary<string, string>();
                if (m.TimeoutSeconds <= 0) m.TimeoutSeconds = 180;
                if (UvSystemCerts) EnsureSystemCerts(m);
            }
            if (Providers.All(p => p.Id != ActiveProviderId)) ActiveProviderId = Providers.FirstOrDefault()?.Id;
        }

        // ------------------------------------------------------------------ defaults

        public static AppSettings CreateDefault()
        {
            var s = new AppSettings();
            s.Providers.Add(Presets.PoolsideLaguna());
            s.Providers.Add(Presets.GemmaOllama());
            s.Providers.Add(Presets.GemmaGoogle());
            s.Providers.Add(Presets.ChatGPT());
            s.Providers.Add(Presets.Codex());
            s.ActiveProviderId = s.Providers[0].Id;
            s.SettingsVersion = CurrentSettingsVersion;
            s.McpServers["unityMCP"] = Presets.UnityMcpStdio();
            s.Normalize();
            return s;
        }

        public const string SystemCertsFlag = "--system-certs";

        /// <summary>True for servers started with uvx (e.g. MCP for Unity), which download packages over HTTPS.</summary>
        public static bool IsUvx(McpServerConfig m) =>
            m != null && !m.IsHttp && !string.IsNullOrWhiteSpace(m.Command) &&
            string.Equals(Path.GetFileNameWithoutExtension(m.Command.Trim().Trim('"')), "uvx", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Puts --system-certs first in a uvx server's args (uv options must come before the tool name,
        /// otherwise they're passed to the server). Leaves args alone if it or the older --native-tls is there.
        /// </summary>
        public static bool EnsureSystemCerts(McpServerConfig m)
        {
            if (!IsUvx(m)) return false;
            m.Args ??= new List<string>();
            if (m.Args.Any(a => a == SystemCertsFlag || a == "--native-tls")) return false;
            m.Args.Insert(0, SystemCertsFlag);
            return true;
        }

        /// <summary>Resolves "env:NAME" to the environment variable's value.</summary>
        public static string ResolveSecret(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            if (value.StartsWith("env:", StringComparison.OrdinalIgnoreCase))
            {
                var name = value.Substring(4).Trim();
                return Environment.GetEnvironmentVariable(name)
                       ?? Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User)
                       ?? "";
            }
            return value;
        }
    }

    public static class Presets
    {
        const string SystemCertsFlagValue = AppSettings.SystemCertsFlag;

        public static ProviderConfig PoolsideLaguna() => new ProviderConfig
        {
            Id = "poolside-laguna",
            DisplayName = "Poolside Laguna",
            Kind = ProviderKind.OpenAICompatible,
            BaseUrl = "https://inference.poolside.ai/v1",
            ApiKey = "env:POOLSIDE_API_KEY",
            Model = "poolside/laguna-s-2.1",
            ToolMode = ToolMode.Native,
            Temperature = 0.2f
        };

        public static ProviderConfig GemmaOllama() => Ollama("gemma4", "gemma-ollama", "Gemma 4 (Ollama, local)");

        /// <summary>Any model installed in Ollama. Tool calling falls back to prompted mode automatically if the model lacks it.</summary>
        public static ProviderConfig Ollama(string model, string id = null, string displayName = null) => new ProviderConfig
        {
            Id = id ?? Ids.New("ollama_"),
            DisplayName = displayName ?? $"Ollama: {model}",
            Kind = ProviderKind.Ollama,
            BaseUrl = OllamaService.DefaultUrl,
            ApiKey = "",
            Model = model,
            ToolMode = ToolMode.Native,
            Temperature = 0.3f,
            ContextLength = 32768,
            KeepAlive = "30m"
        };

        public static ProviderConfig GemmaGoogle() => new ProviderConfig
        {
            Id = "gemma-google",
            DisplayName = "Gemma (Google AI Studio)",
            Kind = ProviderKind.Gemini,
            BaseUrl = "https://generativelanguage.googleapis.com/v1beta",
            ApiKey = "env:GEMINI_API_KEY",
            Model = "gemma-3-27b-it",
            ToolMode = ToolMode.Prompted,
            FoldSystemIntoUser = true,
            Temperature = 0.3f
        };

        /// <summary>
        /// OpenAI's flagship GPT model through the Responses API. Uses an OpenAI API key (platform.openai.com),
        /// not a ChatGPT Plus/Pro login. Change the model in Settings when OpenAI releases a new one.
        /// </summary>
        public static ProviderConfig ChatGPT() => new ProviderConfig
        {
            Id = "openai-chatgpt",
            DisplayName = "ChatGPT (OpenAI API)",
            Kind = ProviderKind.OpenAIResponses,
            BaseUrl = "https://api.openai.com/v1",
            ApiKey = "env:OPENAI_API_KEY",
            Model = "gpt-6.2-astra",
            ToolMode = ToolMode.Native,
            ReasoningEffort = "medium",
            Think = true,
            Temperature = -1
        };

        /// <summary>OpenAI's coding-agent setup (the model Codex recommends), tuned for longer tool-heavy work.</summary>
        public static ProviderConfig Codex() => new ProviderConfig
        {
            Id = "openai-codex",
            DisplayName = "Codex (OpenAI API)",
            Kind = ProviderKind.OpenAIResponses,
            BaseUrl = "https://api.openai.com/v1",
            ApiKey = "env:OPENAI_API_KEY",
            Model = "gpt-6.2-sol",
            ToolMode = ToolMode.Native,
            ReasoningEffort = "high",
            Think = true,
            Temperature = -1
        };

        public static ProviderConfig CustomOpenAI() => new ProviderConfig
        {
            DisplayName = "Custom (OpenAI-compatible)",
            Kind = ProviderKind.OpenAICompatible,
            BaseUrl = "http://localhost:1234/v1",
            Model = "",
            ToolMode = ToolMode.Native
        };

        /// <summary>MCP for Unity over stdio, same as a typical Claude Desktop entry.</summary>
        public static McpServerConfig UnityMcpStdio() => new McpServerConfig
        {
            Command = "uvx",
            Args = new List<string> { SystemCertsFlagValue, "--from", "mcpforunityserver==10.3.0", "mcp-for-unity", "--transport", "stdio" },
            Type = "stdio"
        };

        /// <summary>MCP for Unity when its server runs in HTTP mode.</summary>
        public static McpServerConfig UnityMcpHttp() => new McpServerConfig
        {
            Url = "http://localhost:8080/mcp",
            Type = "http"
        };
    }

    public static class AgentJson
    {
        public static readonly JsonSerializerSettings Settings = new JsonSerializerSettings
        {
            Formatting = Formatting.Indented,
            NullValueHandling = NullValueHandling.Ignore,
            ContractResolver = new DefaultContractResolver
            {
                // camelCase property names, but keep dictionary keys (server names, env vars) as written.
                NamingStrategy = new CamelCaseNamingStrategy { ProcessDictionaryKeys = false, OverrideSpecifiedNames = false }
            },
            Converters = { new StringEnumConverter() }
        };

        public static readonly JsonSerializerSettings Compact = new JsonSerializerSettings
        {
            Formatting = Formatting.None,
            NullValueHandling = NullValueHandling.Ignore
        };
    }
}
