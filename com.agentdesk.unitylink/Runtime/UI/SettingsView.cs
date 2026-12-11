using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using AgentDesk.Mcp;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.UIElements;

namespace AgentDesk.UI
{
    /// <summary>Modal settings editor: providers, MCP servers (Claude Desktop JSON format), agent options.</summary>
    public class SettingsView
    {
        public readonly VisualElement Root;
        readonly Action<AppSettings> _onSave;
        AppSettings _work;
        string _snapshot;
        string _mcpOriginal;
        Button _cancelButton;
        bool _confirmDiscard;
        VisualElement _providerList;
        TextField _mcpJson;
        Label _mcpError;
        VisualElement _ollamaBox;
        Label _ollamaStatus;
        VisualElement _ollamaModels;
        Button _ollamaStart;
        Button _ollamaGet;
        Button _pullButton;
        Label _pullStatus;
        CancellationTokenSource _pullCts;

        static readonly string[] PresetNames = { "Poolside Laguna", "Gemma 4 (Ollama, local)", "Ollama (any installed model)", "Gemma (Google AI Studio)", "ChatGPT (OpenAI API)", "Codex (OpenAI API)", "Custom OpenAI-compatible" };
        static readonly string[] ReasoningEfforts = { "(off)", "none", "minimal", "low", "medium", "high", "xhigh" };
        static readonly string[] SuggestedOllamaModels = { "gemma4", "gemma3:4b", "gemma3:12b", "gemma3:27b", "qwen3:8b" };

        readonly Func<Dictionary<string, List<McpTool>>> _connectedTools;
        readonly Func<string, McpApp> _detectApp;

        public SettingsView(Action<AppSettings> onSave, Func<Dictionary<string, List<McpTool>>> connectedTools = null, Func<string, McpApp> detectApp = null)
        {
            _onSave = onSave;
            _connectedTools = connectedTools;
            _detectApp = detectApp;
            Root = new VisualElement();
            Root.AddToClassList("ad-overlay");
            Root.style.display = DisplayStyle.None;
        }

        public bool IsOpen => Root.style.display == DisplayStyle.Flex;

        public void Open(AppSettings current)
        {
            _work = current.Clone();
            Build();
            _snapshot = Snapshot();
            _mcpOriginal = _mcpJson.value;
            _confirmDiscard = false;
            Root.style.display = DisplayStyle.Flex;
        }

        ScrollView _scroll;
        VisualElement _unitySection;
        VisualElement _mcpSection;

        /// <summary>Scrolls the open dialog to the app-help section ("unity"); used by the -open-settings launch option.</summary>
        public void ScrollToSection(string section)
        {
            var target = section == "unity" ? _unitySection : section == "mcp" ? _mcpSection : null;
            if (_scroll == null || target == null) return;
            _scroll.schedule.Execute(() => _scroll.scrollOffset = new Vector2(0, target.layout.y)).ExecuteLater(300);
        }

        string Snapshot() => JsonConvert.SerializeObject(_work, AgentJson.Compact);

        /// <summary>True while the dialog is open with edits that haven't been saved.</summary>
        public bool HasUnsavedChanges => IsOpen && _work != null && (Snapshot() != _snapshot || _mcpJson.value != _mcpOriginal);

        /// <summary>
        /// The edited settings if they are valid, for saving when the app quits with this dialog still open
        /// (so provider changes aren't lost just because Save wasn't pressed). Null if invalid.
        /// </summary>
        public AppSettings CollectValidEdits()
        {
            if (_work == null) return null;
            try
            {
                var copy = _work.Clone();
                copy.McpServers = ParseMcp(_mcpJson.value);
                copy.Normalize();
                return copy.Providers.Count > 0 ? copy : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        void Cancel()
        {
            if (HasUnsavedChanges && !_confirmDiscard)
            {
                _confirmDiscard = true;
                _cancelButton.text = "Discard changes";
                _cancelButton.AddToClassList("ad-btn-danger");
                _mcpError.text = "You have unsaved changes. Press \"Save & reconnect\" to keep them, or \"Discard changes\" to throw them away.";
                return;
            }
            Close();
        }

        public void Close() => Root.style.display = DisplayStyle.None;

        void Build()
        {
            Root.Clear();
            var dialog = new VisualElement();
            dialog.AddToClassList("ad-dialog");
            Root.Add(dialog);

            var title = new Label("Settings");
            title.AddToClassList("ad-h1");
            dialog.Add(title);

            var scroll = new ScrollView(ScrollViewMode.Vertical);
            _scroll = scroll;
            scroll.AddToClassList("ad-dialog-scroll");
            dialog.Add(scroll);

            // ---------------- Providers
            scroll.Add(Section("Model providers",
                "API keys can be typed directly or written as env:VARIABLE_NAME to read an environment variable (recommended)."));
            _providerList = new VisualElement();
            scroll.Add(_providerList);
            BuildProviderList();

            var addRow = Row();
            var preset = new DropdownField("Add provider", PresetNames.ToList(), 0);
            preset.AddToClassList("ad-grow");
            addRow.Add(preset);
            addRow.Add(Btn("Add", "ad-btn", () =>
            {
                ProviderConfig p;
                switch (preset.index)
                {
                    case 0: p = Presets.PoolsideLaguna(); break;
                    case 1: p = Presets.GemmaOllama(); break;
                    case 2: p = Presets.Ollama("gemma4"); p.BaseUrl = _work.OllamaUrl; break;
                    case 3: p = Presets.GemmaGoogle(); break;
                    case 4: p = Presets.ChatGPT(); break;
                    case 5: p = Presets.Codex(); break;
                    default: p = Presets.CustomOpenAI(); break;
                }
                if (_work.Providers.Any(x => x.Id == p.Id)) p.Id = Ids.New("p_");
                _work.Providers.Add(p);
                BuildProviderList();
            }));
            scroll.Add(addRow);

            // ---------------- Ollama
            scroll.Add(Section("Ollama (free local models)",
                "Ollama runs open models such as Gemma on your own computer and GPU: no API key, no per-message cost, nothing leaves your PC. Install it once, download a model here, then press Use."));
            _ollamaBox = new VisualElement();
            scroll.Add(_ollamaBox);
            BuildOllamaPanel();

            // ---------------- MCP
            _mcpSection = Section("MCP servers (Unity, Blender, Visual Studio)",
                "Same format as Claude Desktop's claude_desktop_config.json. stdio servers use \"command\"/\"args\"/\"env\"; HTTP servers use \"url\" (and optional \"headers\"; add \"type\": \"sse\" for older SSE-only servers).");
            scroll.Add(_mcpSection);
            _mcpJson = new TextField { multiline = true, value = McpToJson(_work.McpServers) };
            _mcpJson.AddToClassList("ad-json");
            _mcpJson.verticalScrollerVisibility = ScrollerVisibility.Auto;
            scroll.Add(_mcpJson);
            _mcpError = new Label("");
            _mcpError.AddToClassList("ad-error");
            scroll.Add(_mcpError);

            var mcpRow = Row();
            mcpRow.Add(Btn("Import from Claude Desktop", "ad-btn", ImportFromClaudeDesktop));
            mcpRow.Add(Btn("Add MCP for Unity (stdio)", "ad-btn", () => AddMcp("unityMCP", Presets.UnityMcpStdio())));
            mcpRow.Add(Btn("Add MCP for Unity (HTTP)", "ad-btn", () => AddMcp("unityMCP", Presets.UnityMcpHttp())));
            scroll.Add(mcpRow);

            var appsRow = Row();
            var addBlender = Btn("Add Blender", "ad-btn", () => AddMcp("blender", Presets.BlenderMcp()));
            addBlender.tooltip = "MCP for Blender (uvx mcp-for-blender). Needs Blender 3.0+ with the MCP for Blender add-on running: in the 3D viewport press N > MCP for Blender > Start MCP Server.";
            appsRow.Add(addBlender);
            var installAddon = Btn("Install Blender add-on", "ad-btn", InstallBlenderAddon);
            installAddon.tooltip = "Opens a console that runs: " + Presets.BlenderAddonInstallCommand + ". Then enable \"MCP for Blender\" in Blender's Preferences > Add-ons.";
            appsRow.Add(installAddon);
            var addVs = Btn("Add Visual Studio", "ad-btn", () => AddMcp("visualstudio", Presets.VisualStudioMcpServer()));
            addVs.tooltip = "Visual Studio 2022/2026 with the free \"MCP Server\" extension (Marketplace: CodingWithCalvin.VS-MCPServer). In Visual Studio: Tools > MCP Server > Start Server (or turn on Auto-start in its options). Uses http://localhost:5050.";
            appsRow.Add(addVs);
            var addBridge = Btn("Add VS IDE Bridge", "ad-btn", () => AddMcp("vs-ide-bridge", Presets.VsIdeBridge()));
            addBridge.tooltip = "Visual Studio 2022 17.14+/2026 with VS IDE Bridge (github.com/RenegadeRiff86/Visual-Studio-MCP), started over stdio. Visual Studio must be running.";
            appsRow.Add(addBridge);
            scroll.Add(appsRow);

            var certs = new Toggle("uvx servers use the Windows certificate store (--system-certs)") { value = _work.UvSystemCerts };
            certs.tooltip = "Adds --system-certs to every uvx command when settings are saved or loaded. Fixes certificate / TLS errors behind proxies or antivirus HTTPS scanning. Needs a recent uv (update with: uv self update).";
            certs.RegisterValueChangedCallback(e => _work.UvSystemCerts = e.newValue);
            scroll.Add(certs);

            // ---------------- Unity
            _unitySection = Section("App help for the model (Unity, Blender, Visual Studio)",
                "How the app helps models use MCP for Unity, MCP for Blender and Visual Studio well. These apply to every provider.");
            scroll.Add(_unitySection);
            var playbook = new Toggle("Add app guides to the system prompt (for each connected app)") { value = _work.UseUnityPlaybook };
            playbook.tooltip = "Rules and examples for driving each app: look before changing, check compiles and builds, Unity 6 API names, Blender Python tips and FBX export for Unity, Visual Studio build/error-list workflow. Edit the files to add your project's conventions.";
            playbook.RegisterValueChangedCallback(e => _work.UseUnityPlaybook = e.newValue);
            scroll.Add(playbook);
            var guidesRow = Row();
            guidesRow.Add(Btn("Edit Unity playbook", "ad-btn", () => OpenGuide(McpApp.Unity)));
            guidesRow.Add(Btn("Edit Blender guide", "ad-btn", () => OpenGuide(McpApp.Blender)));
            guidesRow.Add(Btn("Edit Visual Studio guide", "ad-btn", () => OpenGuide(McpApp.VisualStudio)));
            scroll.Add(guidesRow);

            var compile = new Toggle("After a script changes, wait for Unity to compile and show errors to the model") { value = _work.AutoCompileCheck };
            compile.tooltip = "After create_script, script_apply_edits and similar tools, the app polls mcpforunity://editor/state until Unity has compiled, then adds any compiler errors from the console to the tool result.";
            compile.RegisterValueChangedCallback(e => _work.AutoCompileCheck = e.newValue);
            scroll.Add(compile);

            var compileWait = new IntegerField("Longest wait for a compile (seconds)") { value = _work.CompileCheckTimeoutSeconds };
            compileWait.RegisterValueChangedCallback(e => _work.CompileCheckTimeoutSeconds = Mathf.Clamp(e.newValue, 10, 600));
            scroll.Add(compileWait);

            BuildToolFilter(scroll);

            // ---------------- Agent
            scroll.Add(Section("Agent", null));
            var sys = new TextField("System prompt") { multiline = true, value = _work.SystemPrompt };
            sys.AddToClassList("ad-json");
            sys.RegisterValueChangedCallback(e => _work.SystemPrompt = e.newValue);
            scroll.Add(sys);

            var auto = new Toggle("Auto-approve all tool calls") { value = _work.AutoApproveTools };
            auto.RegisterValueChangedCallback(e => _work.AutoApproveTools = e.newValue);
            scroll.Add(auto);

            var iters = new IntegerField("Max tool rounds per message") { value = _work.MaxToolIterations };
            iters.RegisterValueChangedCallback(e => _work.MaxToolIterations = Mathf.Clamp(e.newValue, 1, 200));
            scroll.Add(iters);

            var maxChars = new IntegerField("Max tool result characters") { value = _work.MaxToolResultChars };
            maxChars.RegisterValueChangedCallback(e => _work.MaxToolResultChars = Mathf.Clamp(e.newValue, 2000, 500000));
            scroll.Add(maxChars);

            var maxImages = new IntegerField("Max images sent per request (newest first)") { value = _work.MaxImagesPerRequest };
            maxImages.RegisterValueChangedCallback(e => _work.MaxImagesPerRequest = Mathf.Clamp(e.newValue, 0, 50));
            scroll.Add(maxImages);

            var pathImages = new Toggle("Show images that tools save into the Unity project") { value = _work.ShowImagesFromToolPaths };
            pathImages.RegisterValueChangedCallback(e => _work.ShowImagesFromToolPaths = e.newValue);
            scroll.Add(pathImages);

            var allowedRow = Row();
            var allowedLabel = new Label(AllowedText());
            allowedLabel.AddToClassList("ad-muted");
            allowedLabel.AddToClassList("ad-grow");
            allowedRow.Add(allowedLabel);
            allowedRow.Add(Btn("Clear", "ad-btn", () => { _work.AlwaysAllowedTools.Clear(); allowedLabel.text = AllowedText(); }));
            scroll.Add(allowedRow);

            // ---------------- footer
            var footer = Row();
            footer.AddToClassList("ad-dialog-footer");
            var path = new Label(AppSettings.FilePath);
            path.AddToClassList("ad-muted");
            path.AddToClassList("ad-grow");
            path.selection.isSelectable = true;
            footer.Add(path);
            footer.Add(Btn("Open data folder", "ad-btn", () => Application.OpenURL("file:///" + AppSettings.DataFolder.Replace('\\', '/'))));
            _cancelButton = Btn("Cancel", "ad-btn", Cancel);
            footer.Add(_cancelButton);
            footer.Add(Btn("Save & reconnect", "ad-btn-primary", Save));
            dialog.Add(footer);
        }

        void InstallBlenderAddon()
        {
            try
            {
                // A visible console, so the installer can ask which Blender version to use.
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe",
                    "/k echo Installing the MCP for Blender add-on... & " + Presets.BlenderAddonInstallCommand +
                    " & echo. & echo Then in Blender: Edit ^> Preferences ^> Add-ons, enable \"MCP for Blender\", and in the 3D viewport press N ^> MCP for Blender ^> Start MCP Server.")
                { UseShellExecute = true });
                _mcpError.text = "Follow the console window. Afterwards enable the add-on in Blender and click Start MCP Server in its N panel.";
            }
            catch (Exception e)
            {
                _mcpError.text = "Could not start the installer: " + e.Message + ". Run this in a terminal: " + Presets.BlenderAddonInstallCommand;
            }
        }

        void OpenGuide(McpApp app)
        {
            var path = AppSupport.EnsureGuideFile(app);
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch (Exception)
            {
                // No app is registered for .md files.
                try { System.Diagnostics.Process.Start("notepad.exe", "\"" + path + "\""); }
                catch (Exception e) { _mcpError.text = "Could not open " + path + ": " + e.Message; }
            }
        }

        /// <summary>Per-server checklist of tools offered to models (unchecked tools are hidden from every model).</summary>
        void BuildToolFilter(VisualElement parent)
        {
            var servers = _connectedTools?.Invoke() ?? new Dictionary<string, List<McpTool>>();
            var hint = servers.Count == 0
                ? "Connect an MCP server to choose which of its tools models may use."
                : "Unchecked tools are hidden from every model. Essentials-only providers also skip Unity, Blender and Visual Studio tools outside the essential set (marked *).";
            var fold = new Foldout { text = "Tools offered to models", value = false };
            fold.AddToClassList("ad-provider");
            var h = new Label(hint);
            h.AddToClassList("ad-muted");
            fold.Add(h);

            foreach (var kv in servers.OrderBy(k => k.Key))
            {
                var server = kv.Key;
                var app = _detectApp?.Invoke(server) ?? McpApp.Other;
                if (!_work.HiddenTools.TryGetValue(server, out var hidden) || hidden == null)
                    hidden = new List<string>();

                var head = Row();
                var title = new Label($"{server} ({(app == McpApp.Other ? "" : AppSupport.DisplayName(app) + ", ")}{kv.Value.Count} tools)");
                title.AddToClassList("ad-h3");
                title.AddToClassList("ad-grow");
                head.Add(title);
                var toggles = new List<(Toggle t, string name)>();
                void SetAll(Func<string, bool> on) { foreach (var (t, n) in toggles) t.value = on(n); }
                head.Add(Btn("All", "ad-btn", () => SetAll(_ => true)));
                if (app != McpApp.Other) head.Add(Btn("Essentials", "ad-btn", () => SetAll(n => AppSupport.IsEssential(app, n))));
                head.Add(Btn("None", "ad-btn", () => SetAll(_ => false)));
                fold.Add(head);

                foreach (var tool in kv.Value.OrderBy(t => t.Name))
                {
                    var name = tool.Name;
                    var label = name + (app != McpApp.Other && AppSupport.IsEssential(app, name) ? " *" : "");
                    var t = new Toggle(label) { value = !hidden.Contains(name) };
                    var desc = (tool.Description ?? "").Trim();
                    t.tooltip = desc.Length > 300 ? desc.Substring(0, 300) + "..." : desc;
                    t.RegisterValueChangedCallback(e =>
                    {
                        if (!_work.HiddenTools.TryGetValue(server, out var list) || list == null) _work.HiddenTools[server] = list = new List<string>();
                        list.Remove(name);
                        if (!e.newValue) list.Add(name);
                        if (list.Count == 0) _work.HiddenTools.Remove(server);
                    });
                    toggles.Add((t, name));
                    fold.Add(t);
                }
            }
            parent.Add(fold);
        }

        string AllowedText() => _work.AlwaysAllowedTools.Count == 0
            ? "Always-allowed tools: none"
            : "Always-allowed tools: " + string.Join(", ", _work.AlwaysAllowedTools);

        void BuildProviderList()
        {
            _providerList.Clear();
            foreach (var p in _work.Providers.ToList())
            {
                var fold = new Foldout { text = $"{p.DisplayName}  -  {p.Model}", value = false };
                fold.AddToClassList("ad-card");

                fold.Add(Text("Display name", p.DisplayName, v => { p.DisplayName = v; fold.text = $"{p.DisplayName}  -  {p.Model}"; }));
                fold.Add(EnumDrop("API type", p.Kind, v =>
                {
                    p.Kind = v;
                    if (v == ProviderKind.Ollama) p.BaseUrl = OllamaService.Root(p.BaseUrl);
                    _providerList.schedule.Execute(BuildProviderList);
                }));
                fold.Add(Text("Base URL", p.BaseUrl, v => p.BaseUrl = v.Trim()));
                fold.Add(Text(p.Kind == ProviderKind.Ollama ? "API key (only for a remote Ollama)" : "API key", p.ApiKey, v => p.ApiKey = v.Trim(), password: !p.ApiKey.StartsWith("env:")));
                fold.Add(Text("Model", p.Model, v => { p.Model = v.Trim(); fold.text = $"{p.DisplayName}  -  {p.Model}"; }));
                fold.Add(EnumDrop("Tool calling", p.ToolMode, v => p.ToolMode = v));

                var foldSys = new Toggle("Put system prompt in first user message") { value = p.FoldSystemIntoUser };
                foldSys.RegisterValueChangedCallback(e => p.FoldSystemIntoUser = e.newValue);
                fold.Add(foldSys);

                if (p.Kind == ProviderKind.OpenAIResponses)
                {
                    var effortIdx = Array.IndexOf(ReasoningEfforts, string.IsNullOrWhiteSpace(p.ReasoningEffort) ? "(off)" : p.ReasoningEffort.Trim().ToLowerInvariant());
                    var effort = new DropdownField("Reasoning effort", ReasoningEfforts.ToList(), Math.Max(0, effortIdx));
                    effort.RegisterValueChangedCallback(e => p.ReasoningEffort = e.newValue == "(off)" ? "" : e.newValue);
                    fold.Add(effort);
                    var summaries = new Toggle("Show reasoning summaries") { value = p.Think };
                    summaries.RegisterValueChangedCallback(e => p.Think = e.newValue);
                    fold.Add(summaries);
                }

                var sendImages = new Toggle("Send images to this model (needs a vision model)") { value = p.SendImages };
                sendImages.RegisterValueChangedCallback(e => p.SendImages = e.newValue);
                fold.Add(sendImages);

                var toolSets = new List<string> { "All tools", "Essentials only (everyday Unity, Blender and Visual Studio tools)" };
                var toolSet = new DropdownField("MCP tools offered", toolSets, p.ToolSet == ToolSet.Essentials ? 1 : 0);
                toolSet.tooltip = "Smaller models (Laguna, Gemma, most Ollama models) choose the right tool much more reliably from a short list. Essentials leave out Unity's ProBuilder/animation/VFX/package/test/build tools, Visual Studio's debugger/terminal/window tools and Blender's video/world generation. Pick All tools if the model needs them.";
                toolSet.RegisterValueChangedCallback(e => p.ToolSet = toolSets.IndexOf(e.newValue) == 1 ? ToolSet.Essentials : ToolSet.All);
                fold.Add(toolSet);

                var extra = new TextField("Extra instructions for this model") { multiline = true, value = p.ExtraInstructions ?? "" };
                extra.tooltip = "Added to the system prompt for this provider only. Use it for a mistake this model keeps making, e.g. \"Always pass positions as [x, y, z] arrays.\"";
                extra.AddToClassList("ad-json-small");
                extra.RegisterValueChangedCallback(e => p.ExtraInstructions = e.newValue);
                fold.Add(extra);

                var temp = new FloatField(p.Kind == ProviderKind.OpenAIResponses ? "Temperature (-1 = default; ignored with reasoning)" : "Temperature (-1 = server default)") { value = p.Temperature };
                temp.RegisterValueChangedCallback(e => p.Temperature = e.newValue);
                fold.Add(temp);

                var max = new IntegerField("Max output tokens (0 = default)") { value = p.MaxTokens };
                max.RegisterValueChangedCallback(e => p.MaxTokens = Math.Max(0, e.newValue));
                fold.Add(max);

                if (p.Kind == ProviderKind.Ollama)
                {
                    var ctxField = new IntegerField("Context length in tokens (num_ctx)") { value = p.ContextLength };
                    ctxField.RegisterValueChangedCallback(e => p.ContextLength = Mathf.Clamp(e.newValue, 2048, 1048576));
                    fold.Add(ctxField);
                    fold.Add(Text("Keep model loaded for (e.g. 30m, -1 = always)", p.KeepAlive, v => p.KeepAlive = v.Trim()));
                    var thinkToggle = new Toggle("Show thinking (models that support it)") { value = p.Think };
                    thinkToggle.RegisterValueChangedCallback(e => p.Think = e.newValue);
                    fold.Add(thinkToggle);
                }

                var result = new Label("");
                result.AddToClassList("ad-muted");
                result.selection.isSelectable = true;

                var row = Row();
                row.Add(Btn("Test connection", "ad-btn", () => _ = TestProvider(p, result)));
                row.Add(Btn("List models", "ad-btn", () => _ = ListModels(p, result)));
                row.Add(Btn("Remove", "ad-btn-danger", () =>
                {
                    _work.Providers.Remove(p);
                    if (_work.ActiveProviderId == p.Id) _work.ActiveProviderId = _work.Providers.FirstOrDefault()?.Id;
                    BuildProviderList();
                }));
                fold.Add(row);
                fold.Add(result);
                _providerList.Add(fold);
            }
        }

        // ------------------------------------------------------------------ Ollama panel

        void BuildOllamaPanel()
        {
            _ollamaBox.Clear();
            _ollamaBox.Add(Text("Ollama server URL", _work.OllamaUrl, v => _work.OllamaUrl = v.Trim()));

            var auto = new Toggle("Start Ollama automatically when " + AppInfo.Name + " opens") { value = _work.AutoStartOllama };
            auto.RegisterValueChangedCallback(e => _work.AutoStartOllama = e.newValue);
            _ollamaBox.Add(auto);

            var statusRow = Row();
            _ollamaStatus = new Label("Checking Ollama...");
            _ollamaStatus.AddToClassList("ad-grow");
            statusRow.Add(_ollamaStatus);
            statusRow.Add(Btn("Refresh", "ad-btn", () => _ = RefreshOllama()));
            _ollamaStart = Btn("Start Ollama", "ad-btn-primary", () => _ = StartOllama());
            statusRow.Add(_ollamaStart);
            _ollamaGet = OllamaService.CanInstallFromApp
                ? Btn("Install Ollama", "ad-btn-primary", () => _ = InstallOllama())
                : Btn("Get Ollama (download page)", "ad-btn-primary", () => Application.OpenURL(OllamaService.DownloadPage));
            statusRow.Add(_ollamaGet);
            _ollamaBox.Add(statusRow);

            var modelsTitle = new Label("Installed models");
            modelsTitle.AddToClassList("ad-muted");
            _ollamaBox.Add(modelsTitle);
            _ollamaModels = new VisualElement();
            _ollamaBox.Add(_ollamaModels);

            var pullRow = Row();
            var pullName = new TextField("Download a model") { value = "gemma4" };
            pullName.AddToClassList("ad-grow");
            pullRow.Add(pullName);
            _pullButton = Btn("Download", "ad-btn-primary", () => _ = PullModel(pullName.value));
            pullRow.Add(_pullButton);
            _ollamaBox.Add(pullRow);

            var suggestRow = Row();
            var hint = new Label("Suggestions:");
            hint.AddToClassList("ad-muted");
            suggestRow.Add(hint);
            foreach (var m in SuggestedOllamaModels)
            {
                var name = m;
                suggestRow.Add(Btn(name, "ad-btn-small", () => pullName.value = name));
            }
            suggestRow.Add(Btn("Browse all models...", "ad-btn-small", () => Application.OpenURL(OllamaService.LibraryPage)));
            _ollamaBox.Add(suggestRow);

            _pullStatus = new Label("Bigger models are smarter but need more GPU memory. Rough guide: 4B needs ~4 GB, 12B ~9 GB, 27B ~18 GB of VRAM.");
            _pullStatus.AddToClassList("ad-muted");
            _ollamaBox.Add(_pullStatus);

            _ = RefreshOllama();
        }

        async Task RefreshOllama()
        {
            if (_ollamaStatus == null) return;
            _ollamaStatus.text = "Checking Ollama...";
            _ollamaStatus.RemoveFromClassList("ad-error");
            var installed = OllamaService.IsInstalled;
            var version = await OllamaService.GetVersionAsync(_work.OllamaUrl);

            _ollamaStart.style.display = version == null && installed ? DisplayStyle.Flex : DisplayStyle.None;
            _ollamaGet.style.display = version == null && !installed ? DisplayStyle.Flex : DisplayStyle.None;
            _pullButton.SetEnabled(version != null);
            _ollamaModels.Clear();

            if (version == null)
            {
                _ollamaStatus.text = installed
                    ? "Ollama is installed but not running."
                    : "Ollama is not installed on this computer (or not reachable at " + OllamaService.Root(_work.OllamaUrl) + ").";
                _ollamaStatus.AddToClassList("ad-error");
                return;
            }

            _ollamaStatus.text = $"Ollama {version} is running at {OllamaService.Root(_work.OllamaUrl)}";
            try
            {
                var models = await OllamaService.ListModelsAsync(_work.OllamaUrl);
                if (models.Count == 0)
                {
                    var none = new Label("No models yet. Download one below (gemma4 is a good start).");
                    none.AddToClassList("ad-muted");
                    _ollamaModels.Add(none);
                }
                foreach (var m in models) _ollamaModels.Add(ModelRow(m));
            }
            catch (Exception e)
            {
                _ollamaStatus.text = "Could not list Ollama models: " + e.Message;
                _ollamaStatus.AddToClassList("ad-error");
            }
        }

        VisualElement ModelRow(OllamaModelInfo m)
        {
            var row = Row();
            row.AddToClassList("ad-card");
            row.style.flexWrap = Wrap.NoWrap;

            var name = new Label(m.Name);
            name.style.unityFontStyleAndWeight = FontStyle.Bold;
            name.style.minWidth = 200;
            row.Add(name);

            var info = new Label(string.Join("   ", new[] { m.SizeText, m.ParameterSize, m.Quantization }.Where(x => !string.IsNullOrEmpty(x))));
            info.AddToClassList("ad-muted");
            info.style.minWidth = 170;
            row.Add(info);

            var caps = new Label("");
            caps.AddToClassList("ad-muted");
            caps.AddToClassList("ad-grow");
            row.Add(caps);

            OllamaModelDetails details = null;
            _ = LoadCaps();
            async Task LoadCaps()
            {
                try
                {
                    details = await OllamaService.ShowAsync(_work.OllamaUrl, m.Name);
                    caps.text = (details.SupportsTools ? "tools" : "no native tools (uses prompted tools)") +
                                (details.SupportsThinking ? ", thinking" : "") +
                                (details.Capabilities.Contains("vision") ? ", vision" : "") +
                                (details.ContextLength > 0 ? $", max context {details.ContextLength / 1024}K" : "");
                }
                catch { caps.text = ""; }
            }

            row.Add(Btn("Use", "ad-btn-primary", () => UseOllamaModel(m.Name, details)));

            Button del = null;
            del = Btn("Delete", "ad-btn-danger", async () =>
            {
                if (del.text == "Delete") { del.text = "Really delete?"; return; }
                try
                {
                    await OllamaService.DeleteAsync(_work.OllamaUrl, m.Name);
                    _pullStatus.text = $"Deleted {m.Name}.";
                }
                catch (Exception e) { _pullStatus.text = "Delete failed: " + e.Message; }
                _ = RefreshOllama();
            });
            row.Add(del);
            return row;
        }

        void UseOllamaModel(string model, OllamaModelDetails details)
        {
            var p = _work.Providers.FirstOrDefault(x => x.Kind == ProviderKind.Ollama && x.Model == model);
            if (p == null)
            {
                p = Presets.Ollama(model);
                p.BaseUrl = _work.OllamaUrl;
                if (details != null)
                {
                    p.ToolMode = details.SupportsTools ? ToolMode.Native : ToolMode.Prompted;
                    if (details.ContextLength > 0) p.ContextLength = Math.Min(details.ContextLength, 32768);
                }
                _work.Providers.Add(p);
            }
            _work.ActiveProviderId = p.Id;
            BuildProviderList();
            _pullStatus.text = $"\"{p.DisplayName}\" is now the active model. Press Save & reconnect to apply.";
        }

        async Task PullModel(string model)
        {
            model = (model ?? "").Trim();
            if (_pullCts != null)
            {
                _pullCts.Cancel(); // second click = cancel
                return;
            }
            if (model.Length == 0) return;

            _pullCts = new CancellationTokenSource();
            _pullButton.text = "Cancel";
            _pullStatus.RemoveFromClassList("ad-error");
            _pullStatus.text = $"Downloading {model}...";
            try
            {
                await OllamaService.PullAsync(_work.OllamaUrl, model, (status, fraction) =>
                {
                    _pullStatus.text = fraction >= 0 ? $"{model}: {status} {fraction * 100:0}%" : $"{model}: {status}";
                }, _pullCts.Token);
                _pullStatus.text = $"{model} is ready. Press Use next to it.";
                await RefreshOllama();
            }
            catch (OperationCanceledException)
            {
                _pullStatus.text = "Download cancelled (Ollama keeps the partial download and resumes next time).";
            }
            catch (Exception e)
            {
                _pullStatus.text = "Download failed: " + e.Message;
                _pullStatus.AddToClassList("ad-error");
            }
            finally
            {
                _pullCts.Dispose();
                _pullCts = null;
                _pullButton.text = "Download";
            }
        }

        bool _installing;

        /// <summary>Windows: download the official installer, open it, then wait for Ollama to come up.</summary>
        async Task InstallOllama()
        {
            if (_installing) return;
            _installing = true;
            _ollamaGet.SetEnabled(false);
            _ollamaStatus.RemoveFromClassList("ad-error");
            try
            {
                using (var cts = new CancellationTokenSource(TimeSpan.FromMinutes(30)))
                {
                    _ollamaStatus.text = "Downloading the Ollama installer from ollama.com...";
                    var installer = await OllamaService.DownloadInstallerAsync((fraction, bytes) =>
                    {
                        _ollamaStatus.text = fraction >= 0
                            ? $"Downloading the Ollama installer... {fraction * 100:0}% ({bytes / (1024 * 1024)} MB)"
                            : $"Downloading the Ollama installer... {bytes / (1024 * 1024)} MB";
                    }, cts.Token);

                    if (!OllamaService.RunInstaller(installer, out var msg))
                    {
                        _ollamaStatus.text = msg;
                        _ollamaStatus.AddToClassList("ad-error");
                        return;
                    }
                    _ollamaStatus.text = msg;

                    var up = await OllamaService.WaitForInstallAsync(_work.OllamaUrl, TimeSpan.FromMinutes(15), cts.Token);
                    if (up)
                    {
                        _pullStatus.text = "Ollama is installed. Next: download a model below (gemma4 is a good start).";
                        await RefreshOllama();
                    }
                    else
                    {
                        _ollamaStatus.text = "Didn't detect Ollama yet. Finish the setup window, then press Refresh.";
                    }
                }
            }
            catch (Exception e)
            {
                _ollamaStatus.text = "Install failed: " + e.Message + "  (You can also install it from " + OllamaService.DownloadPage + ")";
                _ollamaStatus.AddToClassList("ad-error");
            }
            finally
            {
                _installing = false;
                _ollamaGet.SetEnabled(true);
            }
        }

        async Task StartOllama()
        {
            _ollamaStatus.text = "Starting Ollama...";
            var (running, message) = await OllamaService.EnsureRunningAsync(_work.OllamaUrl, autoStart: true);
            _ollamaStatus.text = message;
            if (running) await RefreshOllama();
        }

        // ------------------------------------------------------------------ actions

        async Task TestProvider(ProviderConfig p, Label output)
        {
            output.text = "Testing...";
            output.RemoveFromClassList("ad-error");
            try
            {
                using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(90)))
                {
                    var provider = ProviderFactory.Create(p);
                    var req = new ChatRequest
                    {
                        SystemPrompt = "You are a connection test.",
                        Messages = new List<ChatMessage> { ChatMessage.User("Reply with exactly: OK") }
                    };
                    var res = await provider.CompleteAsync(req, null, cts.Token);
                    output.text = $"Success: \"{MarkdownLite.Clip(res.Content.Trim(), 200)}\"" +
                                  (res.OutputTokens > 0 ? $"  ({res.InputTokens} in / {res.OutputTokens} out tokens)" : "");
                }
            }
            catch (Exception e)
            {
                output.text = "Failed: " + e.Message;
                output.AddToClassList("ad-error");
            }
        }

        async Task ListModels(ProviderConfig p, Label output)
        {
            output.text = "Loading models...";
            output.RemoveFromClassList("ad-error");
            try
            {
                if (p.Kind == ProviderKind.Ollama)
                {
                    var local = await OllamaService.ListModelsAsync(p.BaseUrl);
                    output.text = local.Count == 0 ? "No models installed. Use the Ollama section below to download one." : "Installed: " + string.Join(", ", local.Select(m => m.Name));
                    return;
                }
                var key = AppSettings.ResolveSecret(p.ApiKey);
                var headers = new Dictionary<string, string>(p.ExtraHeaders ?? new Dictionary<string, string>());
                if (p.Kind == ProviderKind.Gemini) headers["x-goog-api-key"] = key;
                else if (!string.IsNullOrEmpty(key)) headers["Authorization"] = "Bearer " + key;

                var url = p.BaseUrl.TrimEnd('/') + "/models" + (p.Kind == ProviderKind.Gemini ? "?pageSize=1000" : "");
                using (var req = Http.JsonRequest(HttpMethod.Get, url, null, headers, "application/json"))
                using (var resp = await Http.Client.SendAsync(req))
                {
                    await Http.EnsureOk(resp, p.DisplayName);
                    var json = JObject.Parse(await resp.Content.ReadAsStringAsync());
                    IEnumerable<string> ids = p.Kind == ProviderKind.Gemini
                        ? (json["models"] as JArray ?? new JArray()).Select(m => ((string)m["name"])?.Replace("models/", ""))
                        : (json["data"] as JArray ?? new JArray()).Select(m => (string)m["id"]);
                    var list = ids.Where(x => !string.IsNullOrEmpty(x)).OrderBy(x => x).ToList();
                    output.text = list.Count == 0 ? "No models returned." : "Models: " + string.Join(", ", list);
                }
            }
            catch (Exception e)
            {
                output.text = "Failed: " + e.Message;
                output.AddToClassList("ad-error");
            }
        }

        void ImportFromClaudeDesktop()
        {
            var candidates = new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Claude", "claude_desktop_config.json"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support", "Claude", "claude_desktop_config.json"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "Claude", "claude_desktop_config.json"),
            };
            var file = candidates.FirstOrDefault(File.Exists);
            if (file == null)
            {
                _mcpError.text = "Claude Desktop config not found on this computer.";
                return;
            }
            try
            {
                var servers = ParseMcp(File.ReadAllText(file));
                var merged = ParseMcp(_mcpJson.value);
                foreach (var kv in servers) merged[kv.Key] = kv.Value;
                _mcpJson.value = McpToJson(merged);
                _mcpError.text = $"Imported {servers.Count} server(s) from {file}";
            }
            catch (Exception e)
            {
                _mcpError.text = "Import failed: " + e.Message;
            }
        }

        void AddMcp(string name, McpServerConfig cfg)
        {
            try
            {
                var current = ParseMcp(_mcpJson.value);
                current[name] = cfg;
                _mcpJson.value = McpToJson(current);
                _mcpError.text = "";
            }
            catch (Exception e)
            {
                _mcpError.text = "Fix the JSON first: " + e.Message;
            }
        }

        void Save()
        {
            try
            {
                _work.McpServers = ParseMcp(_mcpJson.value);
                if (_work.UvSystemCerts)
                    foreach (var m in _work.McpServers.Values) AppSettings.EnsureSystemCerts(m);
            }
            catch (Exception e)
            {
                _mcpError.text = "MCP JSON error: " + e.Message;
                return;
            }
            if (_work.Providers.Count == 0)
            {
                _mcpError.text = "Add at least one model provider.";
                return;
            }
            Close();
            _onSave?.Invoke(_work);
        }

        // ------------------------------------------------------------------ MCP JSON

        static string McpToJson(Dictionary<string, McpServerConfig> servers)
        {
            var root = new JObject();
            var obj = new JObject();
            foreach (var kv in servers)
            {
                var s = kv.Value;
                var o = new JObject();
                if (!string.IsNullOrWhiteSpace(s.Url))
                {
                    o["url"] = s.Url;
                    if (s.Headers.Count > 0) o["headers"] = JObject.FromObject(s.Headers);
                }
                else
                {
                    o["command"] = s.Command ?? "";
                    o["args"] = new JArray(s.Args);
                    if (s.Env.Count > 0) o["env"] = JObject.FromObject(s.Env);
                    if (!string.IsNullOrWhiteSpace(s.Cwd)) o["cwd"] = s.Cwd;
                }
                if (!string.IsNullOrWhiteSpace(s.Type)) o["type"] = s.Type;
                if (s.Disabled) o["disabled"] = true;
                if (s.TimeoutSeconds != 180) o["timeoutSeconds"] = s.TimeoutSeconds;
                obj[kv.Key] = o;
            }
            root["mcpServers"] = obj;
            return root.ToString(Formatting.Indented);
        }

        /// <summary>Accepts {"mcpServers": {...}} or just the inner {...} object.</summary>
        static Dictionary<string, McpServerConfig> ParseMcp(string json)
        {
            var result = new Dictionary<string, McpServerConfig>();
            if (string.IsNullOrWhiteSpace(json)) return result;
            var root = JObject.Parse(json);
            var servers = root["mcpServers"] as JObject ?? root;
            foreach (var p in servers.Properties())
            {
                if (!(p.Value is JObject o)) continue;
                var cfg = o.ToObject<McpServerConfig>(JsonSerializer.Create(AgentJson.Settings)) ?? new McpServerConfig();
                cfg.Args ??= new List<string>();
                cfg.Env ??= new Dictionary<string, string>();
                cfg.Headers ??= new Dictionary<string, string>();
                if (cfg.TimeoutSeconds <= 0) cfg.TimeoutSeconds = 180;
                if (string.IsNullOrWhiteSpace(cfg.Command) && string.IsNullOrWhiteSpace(cfg.Url))
                    throw new FormatException($"Server '{p.Name}' needs either \"command\" or \"url\".");
                result[p.Name] = cfg;
            }
            return result;
        }

        // ------------------------------------------------------------------ widgets

        static VisualElement Section(string title, string hint)
        {
            var box = new VisualElement();
            box.AddToClassList("ad-section");
            var t = new Label(title);
            t.AddToClassList("ad-h2");
            box.Add(t);
            if (!string.IsNullOrEmpty(hint))
            {
                var h = new Label(hint);
                h.AddToClassList("ad-muted");
                box.Add(h);
            }
            return box;
        }

        static VisualElement Row()
        {
            var r = new VisualElement();
            r.AddToClassList("ad-row");
            return r;
        }

        static Button Btn(string text, string cls, Action onClick)
        {
            var b = new Button(onClick) { text = text };
            b.AddToClassList(cls);
            return b;
        }

        static TextField Text(string label, string value, Action<string> onChange, bool password = false)
        {
            var f = new TextField(label) { value = value ?? "", isPasswordField = password };
            f.RegisterValueChangedCallback(e => onChange(e.newValue));
            if (password)
            {
                // Show the key while the field is focused so it can be checked.
                f.RegisterCallback<FocusInEvent>(_ => f.isPasswordField = false);
                f.RegisterCallback<FocusOutEvent>(_ => f.isPasswordField = !(f.value ?? "").StartsWith("env:"));
            }
            return f;
        }

        static DropdownField EnumDrop<T>(string label, T value, Action<T> onChange) where T : struct, Enum
        {
            var names = Enum.GetNames(typeof(T)).ToList();
            var d = new DropdownField(label, names, names.IndexOf(value.ToString()));
            d.RegisterValueChangedCallback(e => { if (Enum.TryParse<T>(e.newValue, out var v)) onChange(v); });
            return d;
        }
    }
}
