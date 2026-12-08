using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using AgentDesk.Mcp;
using UnityEngine;
using UnityEngine.UIElements;

namespace AgentDesk.UI
{
    /// <summary>
    /// The whole desktop app. Put this on one GameObject in an otherwise empty scene
    /// (menu: Tools > AgentDesk > Create App Scene) and build for Windows.
    /// </summary>
    [DisallowMultipleComponent]
    public class AgentDeskApp : MonoBehaviour
    {
        [Tooltip("Optional. Leave empty to create panel settings at runtime.")]
        [SerializeField] PanelSettings panelSettings;
        [SerializeField] int targetFrameRate = 60;

        AppSettings _settings;
        ConversationStore _store;
        McpHub _hub;
        AgentSession _session;
        List<Conversation> _conversations = new List<Conversation>();
        Conversation _current;
        CancellationTokenSource _runCts;

        // UI
        VisualElement _root;
        ScrollView _convList;
        VisualElement _mcpList;
        DropdownField _providerDrop;
        Label _toolsLabel;
        Label _status;
        TextField _input;
        Button _sendButton;
        Button _settingsButton;
        ChatView _chat;
        SettingsView _settingsView;
        VisualElement _logOverlay;

        bool _mcpDirty;
        float _lastMcpRefresh;
        FileSystemWatcher _settingsWatcher;
        volatile bool _settingsChangedOnDisk;
        float _settingsChangedAt;

        static readonly Color Background = new Color32(0x1B, 0x1C, 0x20, 0xFF);

        void Awake()
        {
            Application.runInBackground = true;
            Application.targetFrameRate = targetFrameRate;

            if (Camera.main == null && FindAnyObjectByType<Camera>() == null)
            {
                var cam = new GameObject("Camera").AddComponent<Camera>();
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = Background;
                cam.cullingMask = 0;
            }

            _settings = AppSettings.Load();
            AgentDeskLocation.Publish();
            _store = new ConversationStore();
            _hub = new McpHub();
            _hub.Changed += () => _mcpDirty = true;
            CreateSession();
            BuildUI();
            WatchSettingsFile();
        }

        async void Start()
        {
            _conversations = _store.LoadAll();
            if (_conversations.Count > 0) OpenConversation(_conversations[0]);
            else NewConversation();
            RefreshConversationList();

            SetStatus("Connecting to MCP servers...");
            var ollamaTask = StartOllamaIfNeeded();
            await _hub.ConnectAllAsync(_settings.McpServers);
            await ollamaTask;
            SetStatus(_hub.ToolCount > 0 ? $"Ready - {_hub.ToolCount} tools connected." : "Ready - no MCP tools connected (see sidebar).");
            ShowEmptyIfNeeded();
        }

        void Update()
        {
            // MCP status/log changes are coalesced so a chatty server can't rebuild the UI every line.
            if (_mcpDirty && Time.unscaledTime - _lastMcpRefresh > 0.25f)
            {
                _mcpDirty = false;
                _lastMcpRefresh = Time.unscaledTime;
                RefreshMcpPanel();
            }

            // Settings file changed on disk (e.g. MCP for Unity's "Configure AgentDesk"): wait for writes
            // to settle and for any running agent turn to finish, then pick up the new MCP servers.
            if (_settingsChangedOnDisk)
            {
                if (_settingsChangedAt < 0) _settingsChangedAt = Time.unscaledTime;
                if (Time.unscaledTime - _settingsChangedAt > 0.75f && !_session.IsBusy && !_settingsView.IsOpen)
                {
                    _settingsChangedOnDisk = false;
                    _settingsChangedAt = -1;
                    _ = ReloadMcpServersFromDisk();
                }
            }
        }

        void WatchSettingsFile()
        {
            try
            {
                _settingsWatcher?.Dispose();
                _settingsWatcher = new FileSystemWatcher(AppSettings.DataFolder, AppSettings.FileName)
                {
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName | NotifyFilters.CreationTime
                };
                FileSystemEventHandler changed = (s, e) => { _settingsChangedOnDisk = true; };
                _settingsWatcher.Changed += changed;
                _settingsWatcher.Created += changed;
                _settingsWatcher.Renamed += (s, e) => { _settingsChangedOnDisk = true; };
                _settingsWatcher.EnableRaisingEvents = true;
                _settingsChangedAt = -1;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[AgentDesk] Settings file watcher unavailable: " + e.Message);
            }
        }

        async System.Threading.Tasks.Task ReloadMcpServersFromDisk()
        {
            var fromDisk = AppSettings.ReadMcpServersFromDisk();
            if (fromDisk == null) return;
            if (AppSettings.McpServersSignature(fromDisk) == AppSettings.McpServersSignature(_settings.McpServers)) return; // our own save

            _settings.McpServers = fromDisk;
            SetStatus("MCP servers changed on disk (MCP for Unity) - reconnecting...");
            await ReconnectAll();
        }

        void OnApplicationQuit() => Shutdown();
        void OnDestroy() => Shutdown();

        void Shutdown()
        {
            try { _settingsWatcher?.Dispose(); } catch { /* ignore */ }
            _settingsWatcher = null;
            try { _runCts?.Cancel(); } catch { /* ignore */ }
            _hub?.Dispose();
            _hub = null;
        }

        /// <summary>If any provider uses Ollama, make sure the Ollama server is up (starting it if allowed).</summary>
        async System.Threading.Tasks.Task StartOllamaIfNeeded()
        {
            var active = _settings.ActiveProvider;
            var ollama = active != null && active.Kind == ProviderKind.Ollama
                ? active
                : _settings.Providers.FirstOrDefault(p => p.Kind == ProviderKind.Ollama);
            if (ollama == null) return;

            var (running, message) = await OllamaService.EnsureRunningAsync(ollama.BaseUrl, _settings.AutoStartOllama);
            if (!running && active == ollama)
                Debug.LogWarning("[AgentDesk] " + message);
            if (active == ollama) SetStatus(running ? message : message + " Open Settings > Ollama.");
        }

        void CreateSession()
        {
            _session = new AgentSession(_settings, _hub);
            _session.MessageAdded += m => _chat.AddMessage(m);
            _session.MessageUpdated += (m, final) => _chat.UpdateMessage(m, final);
            _session.ToolStateChanged += (c, s) => _chat.SetToolState(c, s);
            _session.StatusChanged += SetStatus;
            _session.Saved += () => { if (_current != null) _store.Save(_current); };
            _session.RequestApproval = call => _chat.RequestApproval(call);
        }

        // ================================================================== UI construction

        void BuildUI()
        {
            var go = new GameObject("AgentDesk UI");
            go.transform.SetParent(transform, false);
            go.SetActive(false);
            var doc = go.AddComponent<UIDocument>();
            doc.panelSettings = panelSettings != null ? panelSettings : CreatePanelSettings();
            go.SetActive(true);

            var rootVe = doc.rootVisualElement;
            var sheet = Resources.Load<StyleSheet>("AgentDesk/AgentDesk");
            if (sheet != null) rootVe.styleSheets.Add(sheet);
            else Debug.LogError("[AgentDesk] Missing Resources/AgentDesk/AgentDesk.uss");

            _root = new VisualElement();
            _root.AddToClassList("ad-root");
            rootVe.Add(_root);

            _root.Add(BuildSidebar());
            _root.Add(BuildMain());

            _settingsView = new SettingsView(OnSettingsSaved);
            _root.Add(_settingsView.Root);

            _logOverlay = new VisualElement();
            _logOverlay.AddToClassList("ad-overlay");
            _logOverlay.style.display = DisplayStyle.None;
            _root.Add(_logOverlay);

            RefreshProviderDropdown();
            RefreshMcpPanel();
        }

        PanelSettings CreatePanelSettings()
        {
            var ps = ScriptableObject.CreateInstance<PanelSettings>();
            ps.name = "AgentDesk Runtime PanelSettings";
            ps.themeStyleSheet = Resources.Load<ThemeStyleSheet>("AgentDesk/AgentDeskTheme");
            if (ps.themeStyleSheet == null) Debug.LogWarning("[AgentDesk] Missing Resources/AgentDesk/AgentDeskTheme.tss");
            // Physical size keeps text crisp and readable on high-DPI monitors.
            ps.scaleMode = PanelScaleMode.ConstantPhysicalSize;
            ps.referenceDpi = 96;
            ps.fallbackDpi = 96;
            ps.clearColor = true;
            ps.colorClearValue = Background;
            return ps;
        }

        VisualElement BuildSidebar()
        {
            var side = new VisualElement();
            side.AddToClassList("ad-sidebar");

            var title = new Label("AgentDesk");
            title.AddToClassList("ad-app-title");
            side.Add(title);

            var newChat = new Button(NewConversation) { text = "+  New chat" };
            newChat.AddToClassList("ad-btn-primary");
            side.Add(newChat);

            var convHeader = new Label("Chats");
            convHeader.AddToClassList("ad-side-header");
            side.Add(convHeader);

            _convList = new ScrollView(ScrollViewMode.Vertical);
            _convList.AddToClassList("ad-conv-list");
            side.Add(_convList);

            var mcpHeader = new Label("Unity bridge (MCP)");
            mcpHeader.AddToClassList("ad-side-header");
            side.Add(mcpHeader);

            _mcpList = new VisualElement();
            _mcpList.AddToClassList("ad-mcp-list");
            side.Add(_mcpList);

            var reconnect = new Button(() => _ = ReconnectAll()) { text = "Reconnect all" };
            reconnect.AddToClassList("ad-btn");
            side.Add(reconnect);

            _settingsButton = new Button(() => _settingsView.Open(_settings)) { text = "Settings" };
            _settingsButton.AddToClassList("ad-btn");
            side.Add(_settingsButton);
            return side;
        }

        VisualElement BuildMain()
        {
            var main = new VisualElement();
            main.AddToClassList("ad-main");

            var header = new VisualElement();
            header.AddToClassList("ad-header");
            _providerDrop = new DropdownField();
            _providerDrop.AddToClassList("ad-provider-drop");
            _providerDrop.RegisterValueChangedCallback(e =>
            {
                var idx = _providerDrop.index;
                if (idx < 0 || idx >= _settings.Providers.Count) return;
                _settings.ActiveProviderId = _settings.Providers[idx].Id;
                _settings.Save();
                UpdateHeader();
            });
            header.Add(_providerDrop);
            _toolsLabel = new Label("");
            _toolsLabel.AddToClassList("ad-muted");
            _toolsLabel.AddToClassList("ad-grow");
            header.Add(_toolsLabel);
            main.Add(header);

            _chat = new ChatView();
            main.Add(_chat.Scroll);

            var composer = new VisualElement();
            composer.AddToClassList("ad-composer");

            _input = new TextField { multiline = true };
            _input.AddToClassList("ad-input");
            _input.verticalScrollerVisibility = ScrollerVisibility.Auto;
            _input.textEdition.placeholder = "Ask about your Unity project...  (Enter to send, Shift+Enter for a new line)";
            // Intercept Enter before the text field inserts a newline.
            _input.RegisterCallback<KeyDownEvent>(OnInputKeyDown, TrickleDown.TrickleDown);
            composer.Add(_input);

            var bottom = new VisualElement();
            bottom.AddToClassList("ad-row");
            _status = new Label("");
            _status.AddToClassList("ad-muted");
            _status.AddToClassList("ad-grow");
            bottom.Add(_status);
            _sendButton = new Button(OnSendClicked) { text = "Send" };
            _sendButton.AddToClassList("ad-btn-primary");
            _sendButton.AddToClassList("ad-send");
            bottom.Add(_sendButton);
            composer.Add(bottom);

            main.Add(composer);
            return main;
        }

        void OnInputKeyDown(KeyDownEvent evt)
        {
            bool isEnter = evt.keyCode == KeyCode.Return || evt.keyCode == KeyCode.KeypadEnter || evt.character == '\n' || evt.character == '\r';
            if (!isEnter || evt.shiftKey) return;
            evt.StopImmediatePropagation();
            if (evt.keyCode == KeyCode.Return || evt.keyCode == KeyCode.KeypadEnter)
                _input.schedule.Execute(OnSendClicked);
        }

        // ================================================================== conversations

        void NewConversation()
        {
            if (_session.IsBusy) return;
            if (_current != null && _current.Messages.Count == 0) { _input.Focus(); return; }
            _current = new Conversation { ProviderId = _settings.ActiveProviderId };
            _chat.Clear();
            ShowEmptyIfNeeded();
            RefreshConversationList();
            _input?.Focus();
        }

        void OpenConversation(Conversation c)
        {
            if (_session.IsBusy) return;
            _current = c;
            _chat.LoadConversation(c);
            ShowEmptyIfNeeded();
            RefreshConversationList();
        }

        void DeleteConversation(Conversation c)
        {
            if (_session.IsBusy) return;
            _store.Delete(c);
            _conversations.Remove(c);
            if (_current == c)
            {
                _current = null;
                if (_conversations.Count > 0) OpenConversation(_conversations[0]);
                else NewConversation();
            }
            RefreshConversationList();
        }

        void ShowEmptyIfNeeded()
        {
            if (_current != null && _current.Messages.Count == 0)
            {
                _chat.Clear();
                _chat.ShowEmptyState(_settings.ActiveProvider?.DisplayName ?? "(none)", _hub?.ToolCount ?? 0);
            }
        }

        void RefreshConversationList()
        {
            _convList.Clear();
            foreach (var c in _conversations)
            {
                var row = new VisualElement();
                row.AddToClassList("ad-conv-item");
                if (c == _current) row.AddToClassList("ad-conv-item--active");

                var open = new Button(() => OpenConversation(c)) { text = MarkdownLite.Escape(c.Title) };
                open.AddToClassList("ad-conv-title");
                row.Add(open);

                var del = new Button(() => DeleteConversation(c)) { text = "x", tooltip = "Delete chat" };
                del.AddToClassList("ad-conv-delete");
                row.Add(del);
                _convList.Add(row);
            }
        }

        // ================================================================== sending

        void OnSendClicked()
        {
            if (_session.IsBusy)
            {
                _runCts?.Cancel();
                _chat.CancelApprovals();
                return;
            }
            var text = (_input.value ?? "").Trim();
            if (text.Length == 0) return;
            _ = SendAsync(text);
        }

        async System.Threading.Tasks.Task SendAsync(string text)
        {
            var providerCfg = _settings.ActiveProvider;
            if (providerCfg == null)
            {
                SetStatus("Add a model provider in Settings first.");
                return;
            }

            if (_current == null) _current = new Conversation();
            if (_current.Messages.Count == 0)
            {
                _chat.Clear();
                _current.Title = text.Length > 48 ? text.Substring(0, 48) + "..." : text;
            }
            if (!_conversations.Contains(_current)) _conversations.Insert(0, _current);
            _current.ProviderId = providerCfg.Id;

            _input.value = "";
            var userMsg = ChatMessage.User(text);
            _current.Messages.Add(userMsg);
            _chat.AddMessage(userMsg);
            _store.Save(_current);
            RefreshConversationList();

            _runCts = new CancellationTokenSource();
            SetBusy(true);
            try
            {
                var provider = ProviderFactory.Create(providerCfg);
                await _session.RunAsync(_current, provider, _runCts.Token);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                SetStatus("Error: " + e.Message);
            }
            finally
            {
                SetBusy(false);
                _store.Save(_current);
                _runCts.Dispose();
                _runCts = null;
                // Keep most recent chat at the top.
                _conversations = _conversations.OrderByDescending(c => c.Updated).ToList();
                RefreshConversationList();
            }
        }

        void SetBusy(bool busy)
        {
            _sendButton.text = busy ? "Stop" : "Send";
            _sendButton.EnableInClassList("ad-btn-danger", busy);
            _sendButton.EnableInClassList("ad-btn-primary", !busy);
            _providerDrop.SetEnabled(!busy);
            _settingsButton.SetEnabled(!busy);
        }

        void SetStatus(string s)
        {
            if (_status != null) _status.text = s ?? "";
        }

        // ================================================================== providers / settings

        void RefreshProviderDropdown()
        {
            _providerDrop.choices = _settings.Providers.Select(p => p.DisplayName).ToList();
            var active = _settings.ActiveProvider;
            _providerDrop.SetValueWithoutNotify(active?.DisplayName ?? "");
            UpdateHeader();
        }

        void UpdateHeader()
        {
            var p = _settings.ActiveProvider;
            var mode = p == null ? "" : p.ToolMode == ToolMode.Native ? "native tools" : p.ToolMode == ToolMode.Prompted ? "prompted tools" : "no tools";
            _toolsLabel.text = p == null ? "No provider" : $"{p.Model}   |   {mode}   |   {_hub?.ToolCount ?? 0} Unity tools";
        }

        async void OnSettingsSaved(AppSettings updated)
        {
            _settings = updated;
            _settings.Save();
            CreateSession();
            RefreshProviderDropdown();
            await ReconnectAll();
        }

        async System.Threading.Tasks.Task ReconnectAll()
        {
            if (_hub == null) return;
            SetStatus("Reconnecting MCP servers...");
            await _hub.ConnectAllAsync(_settings.McpServers);
            SetStatus($"MCP: {_hub.ToolCount} tools connected.");
            ShowEmptyIfNeeded();
        }

        // ================================================================== MCP panel

        void RefreshMcpPanel()
        {
            if (_mcpList == null || _hub == null) return;
            _mcpList.Clear();
            if (_hub.Statuses.Count == 0)
            {
                var none = new Label("No servers configured. Open Settings.");
                none.AddToClassList("ad-muted");
                _mcpList.Add(none);
            }
            foreach (var st in _hub.Statuses)
            {
                var row = new Button(() => ShowServerLog(st.Name));
                row.AddToClassList("ad-mcp-row");
                row.tooltip = st.Error ?? st.ServerInfo ?? "";

                var dot = new VisualElement();
                dot.AddToClassList("ad-dot");
                dot.AddToClassList(st.State switch
                {
                    McpServerState.Connected => "ad-dot-ok",
                    McpServerState.Connecting => "ad-dot-wait",
                    McpServerState.Failed => "ad-dot-err",
                    _ => "ad-dot-off"
                });
                row.Add(dot);

                var label = new Label(st.State switch
                {
                    McpServerState.Connected => $"{st.Name}  ({st.ToolCount} tools)",
                    McpServerState.Connecting => $"{st.Name}  connecting...",
                    McpServerState.Failed => $"{st.Name}  failed",
                    _ => $"{st.Name}  disabled"
                });
                label.AddToClassList("ad-mcp-label");
                row.Add(label);
                _mcpList.Add(row);
            }
            UpdateHeader();
            if (_logOverlay != null && _logOverlay.style.display == DisplayStyle.Flex && _openLogServer != null)
                ShowServerLog(_openLogServer);
        }

        string _openLogServer;

        void ShowServerLog(string serverName)
        {
            var st = _hub?.Statuses.FirstOrDefault(s => s.Name == serverName);
            if (st == null) return;
            _openLogServer = serverName;
            _logOverlay.Clear();

            var dialog = new VisualElement();
            dialog.AddToClassList("ad-dialog");
            var title = new Label($"MCP server: {st.Name}");
            title.AddToClassList("ad-h1");
            dialog.Add(title);

            var info = new Label($"State: {st.State}   {(st.ServerInfo ?? "")}   {(st.Error != null ? "Error: " + st.Error : "")}");
            info.AddToClassList(st.Error != null ? "ad-error" : "ad-muted");
            info.selection.isSelectable = true;
            dialog.Add(info);

            var scroll = new ScrollView();
            scroll.AddToClassList("ad-dialog-scroll");
            var logText = string.Join("\n", st.Log);
            scroll.Add(MarkdownLite.Plain(MarkdownLite.Clip(logText.Length > 20000 ? logText.Substring(logText.Length - 20000) : logText, 20000), "ad-code"));
            dialog.Add(scroll);

            var footer = new VisualElement();
            footer.AddToClassList("ad-row");
            footer.AddToClassList("ad-dialog-footer");
            var spacer = new VisualElement();
            spacer.AddToClassList("ad-grow");
            footer.Add(spacer);
            var copy = new Button(() => GUIUtility.systemCopyBuffer = logText) { text = "Copy log" };
            copy.AddToClassList("ad-btn");
            footer.Add(copy);
            var reconnect = new Button(() =>
            {
                if (_settings.McpServers.TryGetValue(serverName, out var cfg)) _ = _hub.ReconnectAsync(serverName, cfg);
            }) { text = "Reconnect" };
            reconnect.AddToClassList("ad-btn");
            footer.Add(reconnect);
            var close = new Button(() => { _logOverlay.style.display = DisplayStyle.None; _openLogServer = null; }) { text = "Close" };
            close.AddToClassList("ad-btn-primary");
            footer.Add(close);
            dialog.Add(footer);

            _logOverlay.Add(dialog);
            _logOverlay.style.display = DisplayStyle.Flex;
            scroll.schedule.Execute(() => scroll.scrollOffset = new Vector2(0, float.MaxValue / 4)).StartingIn(30);
        }
    }
}
