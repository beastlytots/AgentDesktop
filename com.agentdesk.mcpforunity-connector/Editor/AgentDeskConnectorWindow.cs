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

        [MenuItem("Tools/K-Link Connector", priority = 50)]
        public static void Open()
        {
            var w = GetWindow<AgentDeskConnectorWindow>("K-Link Connector");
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

            EditorGUILayout.LabelField("K-Link Connector", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox(
                "Connects this project's MCP for Unity bridge to the K-Link app (Poolside / Gemma / Ollama), " +
                "the same way MCP for Unity connects Claude Desktop. K-Link also appears in Window > MCP for Unity > Clients.",
                MessageType.Info);

            // ------------------------------------------------ where is AgentDesk
            EditorGUILayout.Space(6);
            EditorGUILayout.LabelField("K-Link settings file", EditorStyles.boldLabel);
            var path = AgentDeskLocator.ResolveSettingsPath(out var source);
            EditorGUILayout.SelectableLabel(path, EditorStyles.textField, GUILayout.Height(EditorGUIUtility.singleLineHeight));
            EditorGUILayout.LabelField("Found via: " + source switch
            {
                AgentDeskLocator.PathSource.ChosenInWindow => "folder you chose",
                AgentDeskLocator.PathSource.ReportedByAgentDesk => "K-Link (last time it ran)",
                _ => "K-Link's default location"
            } + (File.Exists(path) ? "" : "   (file doesn't exist yet - it will be created)"), EditorStyles.miniLabel);

            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Choose K-Link folder..."))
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
                EditorGUILayout.HelpBox("K-Link hasn't run on this computer yet. Start K-Link.exe once, or choose its folder above.", MessageType.Warning);

            // ------------------------------------------------ status + connect
            EditorGUILayout.Space(8);
            EditorGUILayout.LabelField("Connection", EditorStyles.boldLabel);
            var status = _configurator.Status;
            var entry = AgentDeskLocator.ReadServerEntry(path);
            var transport = entry == null ? "none" : entry["url"] != null ? "HTTP " + entry["url"] : "stdio (K-Link starts the server)";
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
                    if (GUILayout.Button("Connect this project to K-Link", GUILayout.Height(28))) DoConfigure();
                }
            }
            EditorGUILayout.LabelField("Uses the transport selected in MCP for Unity (stdio or HTTP).", EditorStyles.miniLabel);

            // ------------------------------------------------ pin
            EditorGUILayout.Space(8);
            using (new EditorGUI.DisabledScope(entry != null && entry["url"] != null))
            {
                var pin = EditorGUILayout.ToggleLeft(
                    $"Pin K-Link to this project ('{AgentDeskLocator.ProjectInstanceName}') when several Editors are open",
                    AgentDeskLocator.PinToThisProject);
                if (pin != AgentDeskLocator.PinToThisProject)
                {
                    AgentDeskLocator.PinToThisProject = pin;
                    if (status == McpStatus.Configured)
                    {
                        AgentDeskLocator.ApplyPin(path);
                        SetMessage(pin ? "K-Link will target this project." : "Pin removed: K-Link targets whichever Editor MCP for Unity picks.", MessageType.Info);
                    }
                }
            }
            if (entry != null && entry["url"] != null)
                EditorGUILayout.LabelField("(Pinning applies to stdio. With HTTP, pick the instance from K-Link's chat.)", EditorStyles.miniLabel);

            // ------------------------------------------------ actions
            EditorGUILayout.Space(8);
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(AgentDeskLocator.ResolveExePath() == null))
                {
                    if (GUILayout.Button("Launch K-Link"))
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
                SetMessage("Connected. K-Link picks up the change automatically (or press 'Reconnect all' in K-Link).", MessageType.Info);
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
                SetMessage("Removed the unityMCP entry from K-Link's settings.", MessageType.Info);
            }
            catch (Exception e)
            {
                SetMessage("Disconnect failed: " + e.Message, MessageType.Error);
            }
            Refresh();
        }

        void ChooseFolder()
        {
            var folder = EditorUtility.OpenFolderPanel("Choose the K-Link folder (where K-Link.exe is) or its data folder", "", "");
            if (string.IsNullOrEmpty(folder)) return;

            var settings = Path.Combine(folder, AgentDeskLocator.SettingsFileName);
            var exe = AgentDeskLocator.FindExeIn(folder);
            if (exe != null)
            {
                AgentDeskLocator.ExeOverride = exe;
                if (!File.Exists(settings))
                    SetMessage("A settings file in the exe's folder makes K-Link run in portable mode (data kept next to the exe). " +
                               "Click Connect to create it.", MessageType.Info);
            }
            else if (!File.Exists(settings))
            {
                SetMessage($"No {AgentDeskLocator.SettingsFileName} or K-Link.exe in that folder.", MessageType.Warning);
                return;
            }
            AgentDeskLocator.SettingsOverride = settings;
            Refresh();
        }

        static string StatusText(McpStatus s) => s switch
        {
            McpStatus.Configured => "Connected (K-Link will use this project's MCP for Unity)",
            McpStatus.NotConfigured => "Not connected",
            McpStatus.MissingConfig => "K-Link settings found, but no unityMCP entry",
            McpStatus.VersionMismatch => "Server version differs from the plugin - click Update connection",
            McpStatus.IncorrectPath => "Entry is out of date - click Update connection",
            McpStatus.Error => "Error reading K-Link settings",
            _ => s.ToString()
        };
    }
}
