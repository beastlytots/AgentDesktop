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
        Ollama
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
        /// <summary>Ollama only: ask thinking-capable models to show their reasoning.</summary>
        public bool Think;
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

        public static AppSettings Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    var s = JsonConvert.DeserializeObject<AppSettings>(File.ReadAllText(FilePath), AgentJson.Settings);
                    if (s != null)
                    {
                        bool filledIn = s.Providers == null || s.Providers.Count == 0;
                        s.Normalize();
                        if (filledIn)
                        {
                            // File was created by another tool (e.g. the MCP for Unity connector) with only
                            // "mcpServers": add the default providers and keep its servers.
                            var d0 = CreateDefault();
                            s.Providers = d0.Providers;
                            s.ActiveProviderId = d0.ActiveProviderId;
                            s.Save();
                        }
                        return s;
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogError($"[AgentDesk] Could not read {FilePath}: {e.Message}. Using defaults.");
            }

            var d = CreateDefault();
            d.Save();
            return d;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(DataFolder);
                File.WriteAllText(FilePath, JsonConvert.SerializeObject(this, AgentJson.Settings));
            }
            catch (Exception e)
            {
                Debug.LogError($"[AgentDesk] Could not save settings: {e.Message}");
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
                string text;
                using (var fs = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var sr = new StreamReader(fs))
                    text = sr.ReadToEnd();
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

        void Normalize()
        {
            Providers ??= new List<ProviderConfig>();
            McpServers ??= new Dictionary<string, McpServerConfig>();
            AlwaysAllowedTools ??= new List<string>();
            if (string.IsNullOrWhiteSpace(SystemPrompt)) SystemPrompt = DefaultSystemPrompt;
            if (MaxToolIterations <= 0) MaxToolIterations = 30;
            if (MaxToolResultChars <= 1000) MaxToolResultChars = 30000;
            if (string.IsNullOrWhiteSpace(OllamaUrl)) OllamaUrl = OllamaService.DefaultUrl;
            foreach (var p in Providers) p.ExtraHeaders ??= new Dictionary<string, string>();
            foreach (var m in McpServers.Values)
            {
                m.Args ??= new List<string>();
                m.Env ??= new Dictionary<string, string>();
                m.Headers ??= new Dictionary<string, string>();
                if (m.TimeoutSeconds <= 0) m.TimeoutSeconds = 180;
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
            s.ActiveProviderId = s.Providers[0].Id;
            s.McpServers["unityMCP"] = Presets.UnityMcpStdio();
            s.Normalize();
            return s;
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
            Args = new List<string> { "--from", "mcpforunityserver==10.3.0", "mcp-for-unity", "--transport", "stdio" },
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
