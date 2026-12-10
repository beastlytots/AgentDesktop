using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace AgentDesk.McpForUnityConnector
{
    /// <summary>
    /// Finds AgentDesk's settings file and exe on this machine.
    /// Order: path chosen in the connector window → path AgentDesk reported in ~/.agentdesk/location.json
    /// (written each time AgentDesk starts) → AgentDesk's default data folder.
    /// </summary>
    public static class AgentDeskLocator
    {
        public const string SettingsFileName = "agentdesk_settings.json";
        public const string ServerKey = "unityMCP";
        public const string PinEnvVar = "UNITY_MCP_DEFAULT_INSTANCE";

        const string SettingsOverridePref = "AgentDesk.Connector.SettingsPath";
        const string ExeOverridePref = "AgentDesk.Connector.ExePath";

        public enum PathSource { ChosenInWindow, ReportedByAgentDesk, Default }

        static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        /// <summary>~/.agentdesk/location.json, written by AgentDesk.exe on startup.</summary>
        public static string LocationFile => Path.Combine(Home, ".agentdesk", "location.json");

        /// <summary>Where a standard (non-portable) K-Link install keeps its settings.</summary>
        public static string DefaultSettingsPath
        {
            get
            {
                var current = StandardSettingsPath("K-Link");
                // Installs from before the rename (AgentDesk 1.2 and earlier) that haven't run as K-Link yet.
                var legacy = StandardSettingsPath("AgentDesk");
                return !File.Exists(current) && File.Exists(legacy) ? legacy : current;
            }
        }

        static string StandardSettingsPath(string appName)
        {
            string dir;
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                dir = Path.Combine(Home, "AppData", "LocalLow", appName, appName);
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
                dir = Path.Combine(Home, "Library", "Application Support", appName, appName);
            else
                dir = Path.Combine(Home, ".config", "unity3d", appName, appName);
            return Path.Combine(dir, SettingsFileName);
        }

        /// <summary>The app's exe in a folder: K-Link.exe, or AgentDesk.exe from before the rename.</summary>
        public static string FindExeIn(string folder)
        {
            foreach (var name in new[] { "K-Link.exe", "AgentDesk.exe" })
            {
                var p = Path.Combine(folder ?? "", name);
                if (File.Exists(p)) return p;
            }
            return null;
        }

        public static string SettingsOverride
        {
            get => EditorPrefs.GetString(SettingsOverridePref, "");
            set => EditorPrefs.SetString(SettingsOverridePref, value ?? "");
        }

        public static string ExeOverride
        {
            get => EditorPrefs.GetString(ExeOverridePref, "");
            set => EditorPrefs.SetString(ExeOverridePref, value ?? "");
        }

        public static string ResolveSettingsPath() => ResolveSettingsPath(out _);

        public static string ResolveSettingsPath(out PathSource source)
        {
            var chosen = SettingsOverride;
            if (!string.IsNullOrWhiteSpace(chosen))
            {
                source = PathSource.ChosenInWindow;
                return chosen;
            }
            var reported = (string)ReadLocation()?["settingsPath"];
            if (!string.IsNullOrWhiteSpace(reported))
            {
                source = PathSource.ReportedByAgentDesk;
                return reported;
            }
            source = PathSource.Default;
            return DefaultSettingsPath;
        }

        public static string ResolveExePath()
        {
            var chosen = ExeOverride;
            if (!string.IsNullOrWhiteSpace(chosen) && File.Exists(chosen)) return chosen;
            var reported = (string)ReadLocation()?["exePath"];
            if (!string.IsNullOrWhiteSpace(reported) && File.Exists(reported)) return reported;
            // Portable install picked in the window: exe sits next to the settings file.
            return FindExeIn(Path.GetDirectoryName(ResolveSettingsPath()));
        }

        /// <summary>True if AgentDesk has run on this machine or the user pointed us at it.</summary>
        public static bool IsAgentDeskKnown =>
            !string.IsNullOrWhiteSpace(SettingsOverride) || File.Exists(LocationFile) || File.Exists(DefaultSettingsPath);

        public static JObject ReadLocation()
        {
            try
            {
                return File.Exists(LocationFile) ? JObject.Parse(File.ReadAllText(LocationFile)) : null;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>Name MCP for Unity uses for this Unity instance (the project folder name).</summary>
        public static string ProjectInstanceName => Path.GetFileName(Path.GetDirectoryName(Application.dataPath));

        // ------------------------------------------------------------------ per-project "pin" option

        static string PinPrefKey => "AgentDesk.Connector.Pin." + Application.dataPath.GetHashCode().ToString("X");

        /// <summary>When true, AgentDesk's unityMCP entry targets this project even if several Editors are open.</summary>
        public static bool PinToThisProject
        {
            get => EditorPrefs.GetBool(PinPrefKey, false);
            set => EditorPrefs.SetBool(PinPrefKey, value);
        }

        /// <summary>Reads AgentDesk's unityMCP entry (null if missing).</summary>
        public static JObject ReadServerEntry(string settingsPath)
        {
            try
            {
                if (!File.Exists(settingsPath)) return null;
                var root = JObject.Parse(File.ReadAllText(settingsPath));
                return root["mcpServers"]?[ServerKey] as JObject;
            }
            catch
            {
                return null;
            }
        }

        public const string SystemCertsFlag = "--system-certs";

        /// <summary>
        /// Finishes the entry MCP for Unity wrote: adds or removes UNITY_MCP_DEFAULT_INSTANCE (project pin) and
        /// puts uv's --system-certs first in the uvx args so downloads trust the Windows certificate store.
        /// HTTP entries are left alone.
        /// </summary>
        public static void ApplyPin(string settingsPath)
        {
            try
            {
                if (!File.Exists(settingsPath)) return;
                var root = JObject.Parse(File.ReadAllText(settingsPath));
                if (!(root["mcpServers"]?[ServerKey] is JObject entry) || entry["command"] == null) return;
                bool changed = false;

                var env = entry["env"] as JObject;
                if (PinToThisProject)
                {
                    if (env == null) entry["env"] = env = new JObject();
                    if ((string)env[PinEnvVar] != ProjectInstanceName)
                    {
                        env[PinEnvVar] = ProjectInstanceName;
                        changed = true;
                    }
                }
                else if (env != null && env[PinEnvVar] != null)
                {
                    env.Remove(PinEnvVar);
                    if (env.Count == 0) entry.Remove("env");
                    changed = true;
                }

                // uv options must come before the tool name, or uvx hands them to the server.
                var command = ((string)entry["command"] ?? "").Trim().Trim('"');
                if (string.Equals(Path.GetFileNameWithoutExtension(command), "uvx", StringComparison.OrdinalIgnoreCase))
                {
                    if (!(entry["args"] is JArray args)) entry["args"] = args = new JArray();
                    bool hasFlag = false;
                    foreach (var a in args) if ((string)a == SystemCertsFlag || (string)a == "--native-tls") hasFlag = true;
                    if (!hasFlag)
                    {
                        args.Insert(0, SystemCertsFlag);
                        changed = true;
                    }
                }

                if (changed)
                {
                    // Temp file + swap, so a running AgentDesk never reads half-written JSON.
                    var tmp = settingsPath + ".tmp";
                    File.WriteAllText(tmp, root.ToString(Formatting.Indented));
                    File.Replace(tmp, settingsPath, null);
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[K-Link Connector] Could not update {settingsPath}: {e.Message}");
            }
        }

        public static bool LaunchAgentDesk(out string message)
        {
            var exe = ResolveExePath();
            if (exe == null)
            {
                message = "K-Link.exe not found. Start it once by hand, or choose its folder in Tools > K-Link Connector.";
                return false;
            }
            try
            {
                Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe) });
                message = "Launched " + exe;
                return true;
            }
            catch (Exception e)
            {
                message = "Could not launch K-Link: " + e.Message;
                return false;
            }
        }
    }
}
