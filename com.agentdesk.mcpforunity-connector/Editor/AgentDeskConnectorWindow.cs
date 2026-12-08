using System;
using System.IO;
using MCPForUnity.Editor.Constants;
using MCPForUnity.Editor.Models;
using Newtonsoft.Json;
using UnityEditor;
using UnityEngine;

namespace AgentDesk.McpForUnityConnector
{
    /// <summary>Tools > AgentDesk Connector: connect this project's MCP for Unity bridge to AgentDesk.</summary>
    public class AgentDeskConnectorWindow : EditorWindow
    {
        AgentDeskConfigurator _configurator;
        string _message = "";
        MessageType _messageType = MessageType.None;
        Vector2 _scroll;

        [MenuItem("Tools/AgentDesk Connector", priority = 50)]
        public static void Open()
        {
            var w = GetWindow<AgentDeskConnectorWindow>("AgentDesk Connector");
            w.minSize = new Vector2(460, 380);
            w.Refresh();
        }

        void OnEnable()
        {
            _configurator = new AgentDeskConfigurator();
            Refresh();
        }

        void OnFocus() => Refresh();

        void Refresh()
        {
            if (_configurator == null) return;
            try { _configurator.CheckStatus(attemptAutoRewrite: false); }
            catch (Exception e) { SetMessage(e.Message, MessageType.Error); }
            Repaint();
        }

        void SetMessage(string text, MessageType type)
        {
            _message = text;
            _messageType = type;
        }

        void OnGUI()
        {
            _scroll = EditorGUILayout.BeginScrollView(_scroll);

            EditorGUILayout.LabelField("AgentDesk Connector", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox(
                "Connects this project's MCP for Unity bridge to the AgentDesk app (Poolside / Gemma / Ollama), " +
                "the same way MCP for Unity connects Claude Desktop. AgentDesk also appears in Window > MCP for Unity > Clients.",
                MessageType.Info);

            // ------------------------------------------------ where is AgentDesk
            EditorGUILayout.Space(6);
            EditorGUILayout.LabelField("AgentDesk settings file", EditorStyles.boldLabel);
            var path = AgentDeskLocator.ResolveSettingsPath(out var source);
            EditorGUILayout.SelectableLabel(path, EditorStyles.textField, GUILayout.Height(EditorGUIUtility.singleLineHeight));
            EditorGUILayout.LabelField("Found via: " + source switch
            {
                AgentDeskLocator.PathSource.ChosenInWindow => "folder you chose",
                AgentDeskLocator.PathSource.ReportedByAgentDesk => "AgentDesk (last time it ran)",
                _ => "AgentDesk's default location"
            } + (File.Exists(path) ? "" : "   (file doesn't exist yet - it will be created)"), EditorStyles.miniLabel);

            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Choose AgentDesk folder..."))
                    ChooseFolder();
                using (new EditorGUI.DisabledScope(string.IsNullOrEmpty(AgentDeskLocator.SettingsOverride)))
                {
                    if (GUILayout.Button("Use automatic location"))
                    {
                        AgentDeskLocator.SettingsOverride = "";
                        AgentDeskLocator.ExeOverride = "";
                        Refresh();
                    }
                }
                if (GUILayout.Button("Reveal file"))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path) ?? ".");
                    EditorUtility.RevealInFinder(File.Exists(path) ? path : Path.GetDirectoryName(path));
                }
            }

            if (!AgentDeskLocator.IsAgentDeskKnown)
                EditorGUILayout.HelpBox("AgentDesk hasn't run on this computer yet. Start AgentDesk.exe once, or choose its folder above.", MessageType.Warning);

            // ------------------------------------------------ status + connect
            EditorGUILayout.Space(8);
            EditorGUILayout.LabelField("Connection", EditorStyles.boldLabel);
            var status = _configurator.Status;
            var entry = AgentDeskLocator.ReadServerEntry(path);
            var transport = entry == null ? "none" : entry["url"] != null ? "HTTP " + entry["url"] : "stdio (AgentDesk starts the server)";
            EditorGUILayout.LabelField("Status", StatusText(status));
            EditorGUILayout.LabelField("Transport", transport);

            using (new EditorGUILayout.HorizontalScope())
            {
                if (status == McpStatus.Configured)
                {
                    if (GUILayout.Button("Update connection", GUILayout.Height(28))) DoConfigure();
                    if (GUILayout.Button("Disconnect", GUILayout.Height(28))) DoUnregister();
                }
                else
                {
                    if (GUILayout.Button("Connect this project to AgentDesk", GUILayout.Height(28))) DoConfigure();
                }
            }
            EditorGUILayout.LabelField("Uses the transport selected in MCP for Unity (stdio or HTTP).", EditorStyles.miniLabel);

            // ------------------------------------------------ pin
            EditorGUILayout.Space(8);
            using (new EditorGUI.DisabledScope(entry != null && entry["url"] != null))
            {
                var pin = EditorGUILayout.ToggleLeft(
                    $"Pin AgentDesk to this project ('{AgentDeskLocator.ProjectInstanceName}') when several Editors are open",
                    AgentDeskLocator.PinToThisProject);
                if (pin != AgentDeskLocator.PinToThisProject)
                {
                    AgentDeskLocator.PinToThisProject = pin;
                    if (status == McpStatus.Configured)
                    {
                        AgentDeskLocator.ApplyPin(path);
                        SetMessage(pin ? "AgentDesk will target this project." : "Pin removed: AgentDesk targets whichever Editor MCP for Unity picks.", MessageType.Info);
                    }
                }
            }
            if (entry != null && entry["url"] != null)
                EditorGUILayout.LabelField("(Pinning applies to stdio. With HTTP, pick the instance from AgentDesk's chat.)", EditorStyles.miniLabel);

            // ------------------------------------------------ actions
            EditorGUILayout.Space(8);
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(AgentDeskLocator.ResolveExePath() == null))
                {
                    if (GUILayout.Button("Launch AgentDesk"))
                    {
                        var ok = AgentDeskLocator.LaunchAgentDesk(out var msg);
                        SetMessage(msg, ok ? MessageType.Info : MessageType.Error);
                    }
                }
                if (GUILayout.Button("Open MCP for Unity window"))
                    EditorApplication.ExecuteMenuItem(ProductInfo.MenuRoot + "/Toggle MCP Window");
                if (GUILayout.Button("Show config snippet"))
                {
                    var snippet = _configurator.GetManualSnippet();
                    EditorGUIUtility.systemCopyBuffer = snippet;
                    SetMessage("Copied to clipboard:\n" + snippet, MessageType.None);
                }
            }

            if (!string.IsNullOrEmpty(_message))
            {
                EditorGUILayout.Space(6);
                EditorGUILayout.HelpBox(_message, _messageType);
            }

            EditorGUILayout.EndScrollView();
        }

        void DoConfigure()
        {
            try
            {
                _configurator.Configure();
                SetMessage("Connected. AgentDesk picks up the change automatically (or press 'Reconnect all' in AgentDesk).", MessageType.Info);
            }
            catch (Exception e)
            {
                SetMessage("Configure failed: " + e.Message, MessageType.Error);
            }
            Refresh();
        }

        void DoUnregister()
        {
            try
            {
                _configurator.Unregister();
                SetMessage("Removed the unityMCP entry from AgentDesk's settings.", MessageType.Info);
            }
            catch (Exception e)
            {
                SetMessage("Disconnect failed: " + e.Message, MessageType.Error);
            }
            Refresh();
        }

        void ChooseFolder()
        {
            var folder = EditorUtility.OpenFolderPanel("Choose the AgentDesk folder (where AgentDesk.exe is) or its data folder", "", "");
            if (string.IsNullOrEmpty(folder)) return;

            var settings = Path.Combine(folder, AgentDeskLocator.SettingsFileName);
            var exe = Path.Combine(folder, "AgentDesk.exe");
            if (File.Exists(exe))
            {
                AgentDeskLocator.ExeOverride = exe;
                if (!File.Exists(settings))
                    SetMessage("A settings file in the exe's folder makes AgentDesk run in portable mode (data kept next to the exe). " +
                               "Click Connect to create it.", MessageType.Info);
            }
            else if (!File.Exists(settings))
            {
                SetMessage($"No {AgentDeskLocator.SettingsFileName} or AgentDesk.exe in that folder.", MessageType.Warning);
                return;
            }
            AgentDeskLocator.SettingsOverride = settings;
            Refresh();
        }

        static string StatusText(McpStatus s) => s switch
        {
            McpStatus.Configured => "Connected (AgentDesk will use this project's MCP for Unity)",
            McpStatus.NotConfigured => "Not connected",
            McpStatus.MissingConfig => "AgentDesk settings found, but no unityMCP entry",
            McpStatus.VersionMismatch => "Server version differs from the plugin - click Update connection",
            McpStatus.IncorrectPath => "Entry is out of date - click Update connection",
            McpStatus.Error => "Error reading AgentDesk settings",
            _ => s.ToString()
        };
    }
}
