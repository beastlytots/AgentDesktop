using System.IO;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AgentDesk;
using AgentDesk.Mcp;
using Newtonsoft.Json.Linq;

class Program
{
    static int failures;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "  PASS " : "  FAIL ") + what); if (!ok) failures++; }

    static async Task<int> Main(string[] args)
    {
        var port = args.Length > 0 ? args[0] : "8765";
        var tools = new List<ToolSpec>
        {
            new ToolSpec { Name = "unityMCP__manage_scene", Description = "Scene ops", InputSchema = JObject.Parse("{\"$schema\":\"http://json-schema.org/draft-07/schema#\",\"type\":\"object\",\"additionalProperties\":false,\"properties\":{\"action\":{\"type\":[\"string\",\"null\"],\"default\":\"get\"}},\"required\":[\"action\"]}") },
            new ToolSpec { Name = "unityMCP__read_console", Description = "Console", InputSchema = JObject.Parse("{\"type\":\"object\",\"properties\":{}}") },
        };

        // ---------------------------------------------------------------- 1. OpenAI-compatible (Poolside-style) streaming + native tools
        Console.WriteLine("1. OpenAI-compatible provider (Poolside Laguna shape)");
        Environment.SetEnvironmentVariable("POOLSIDE_API_KEY", "test-key-123");
        var pcfg = Presets.PoolsideLaguna();
        pcfg.BaseUrl = $"http://127.0.0.1:{port}/v1";
        var provider = ProviderFactory.Create(pcfg);
        var text = new StringBuilder(); var think = new StringBuilder();
        var handlers = new StreamHandlers { OnText = t => text.Append(t), OnReasoning = r => think.Append(r) };
        var req = new ChatRequest { SystemPrompt = "sys", Messages = new List<ChatMessage> { ChatMessage.User("what's in the scene?") }, Tools = tools };
        var res = await provider.CompleteAsync(req, handlers, CancellationToken.None);
        Check(res.Content == "Checking." && text.ToString() == "Checking.", "streamed content: " + res.Content);
        Check(res.Reasoning == "Need to look at the scene." && think.ToString() == res.Reasoning, "reasoning_content captured");
        Check(res.ToolCalls.Count == 2, "2 tool calls assembled from deltas");
        Check(res.ToolCalls[0].Id == "call_A" && res.ToolCalls[0].Name == "unityMCP__manage_scene" && JObject.Parse(res.ToolCalls[0].ArgumentsJson)["action"]?.ToString() == "get_hierarchy", "call 1 args joined: " + res.ToolCalls[0].ArgumentsJson);
        Check(res.ToolCalls[1].Name == "unityMCP__read_console", "call 2 name");

        var assistant = new ChatMessage { Role = ChatRole.Assistant, Content = res.Content, ToolCalls = res.ToolCalls };
        req.Messages.Add(assistant);
        req.Messages.Add(ChatMessage.ToolResult(res.ToolCalls[0], "Main Camera\nDirectional Light", false));
        req.Messages.Add(ChatMessage.ToolResult(res.ToolCalls[1], "(empty)", false));
        var res2 = await provider.CompleteAsync(req, new StreamHandlers(), CancellationToken.None);
        Check(res2.Content == "Scene has **2** objects." && res2.ToolCalls.Count == 0, "second turn after tool results: " + res2.Content);
        Check(res2.InputTokens == 50 && res2.OutputTokens == 7, "usage parsed");

        // ---------------------------------------------------------------- 2. Gemma on Google AI Studio: prompted tools + folded system prompt
        Console.WriteLine("2. Gemini API provider + prompted tools (hosted Gemma shape)");
        Environment.SetEnvironmentVariable("GEMINI_API_KEY", "goog-key-456");
        var gcfg = Presets.GemmaGoogle();
        gcfg.BaseUrl = $"http://127.0.0.1:{port}/v1beta";
        var gemma = ProviderFactory.Create(gcfg);
        var gtext = new StringBuilder();
        var gReq = new ChatRequest { SystemPrompt = "You are AgentDesk.", Messages = new List<ChatMessage> { ChatMessage.User("list objects") }, Tools = tools };
        var gres = await gemma.CompleteAsync(gReq, new StreamHandlers { OnText = t => gtext.Append(t) }, CancellationToken.None);
        Check(gres.Content == "I'll check.", "visible text has tool block removed: '" + gres.Content + "'");
        Check(!gtext.ToString().Contains("<tool") && gtext.ToString().Trim() == "I'll check.", "streamed text never showed the tool block: '" + gtext + "'");
        Check(gres.ToolCalls.Count == 1 && gres.ToolCalls[0].Name == "unityMCP__manage_scene" && gres.ToolCalls[0].ParseArguments()["action"]?.ToString() == "get_hierarchy", "prompted tool call parsed");
        Check(gres.InputTokens == 900, "gemini usage parsed");

        // follow-up turn shape (flattened history)
        var flat = PromptedToolsProvider.FlattenToolHistory(new ChatRequest
        {
            SystemPrompt = "S",
            Messages = new List<ChatMessage> { ChatMessage.User("u"), new ChatMessage { Role = ChatRole.Assistant, Content = "a", ToolCalls = gres.ToolCalls }, ChatMessage.ToolResult(gres.ToolCalls[0], "R1", false) },
            Tools = tools
        }, true);
        Check(flat.Messages.Count == 3 && flat.Messages[1].Content.Contains("<tool_call>") && flat.Messages[2].Content.Contains("<tool_result name=\"unityMCP__manage_scene\">"), "history flattened to user/model/user");
        Check(flat.SystemPrompt.Contains("### unityMCP__read_console"), "tool catalogue in system prompt");

        // ---------------------------------------------------------------- 3. Gemini schema cleaning
        Console.WriteLine("3. Schema cleaning for Gemini native tools");
        var cleaned = SchemaUtil.ForGemini(tools[0].InputSchema);
        Check(cleaned["additionalProperties"] == null && cleaned["$schema"] == null, "unsupported keys removed");
        Check((string)cleaned["properties"]["action"]["type"] == "string" && (bool)cleaned["properties"]["action"]["nullable"], "['string','null'] -> string + nullable");

        // ---------------------------------------------------------------- 3b. Ollama native API
        Console.WriteLine("3b. Ollama native /api/chat");
        var ocfg = Presets.Ollama("gemma4");
        ocfg.BaseUrl = $"http://127.0.0.1:{port}/v1"; // /v1 should be stripped automatically
        ocfg.Think = true;
        var ollama = ProviderFactory.Create(ocfg);
        var otext = new StringBuilder();
        var ores = await ollama.CompleteAsync(new ChatRequest { SystemPrompt = "S", Messages = new List<ChatMessage> { ChatMessage.User("hi") }, Tools = tools },
            new StreamHandlers { OnText = t => otext.Append(t) }, CancellationToken.None);
        Check(ores.Content == "On it." && otext.ToString() == "On it.", "ollama streamed text");
        Check(ores.Reasoning == "Look first.", "ollama thinking captured");
        Check(ores.ToolCalls.Count == 1 && ores.ToolCalls[0].ParseArguments()["action"]?.ToString() == "get_hierarchy", "ollama tool call (object arguments)");
        Check(ores.InputTokens == 800 && ores.OutputTokens == 12, "ollama token counts");

        var ncfg = Presets.Ollama("notools");
        ncfg.BaseUrl = $"http://127.0.0.1:{port}";
        var nres = await ProviderFactory.Create(ncfg).CompleteAsync(new ChatRequest { SystemPrompt = "S", Messages = new List<ChatMessage> { ChatMessage.User("hi") }, Tools = tools }, null, CancellationToken.None);
        Check(nres.ToolCalls.Count == 1 && nres.ToolCalls[0].Name == "unityMCP__read_console", "model without tool support falls back to prompted tools");

        // ---------------------------------------------------------------- 3c. Images + OpenAI Responses (ChatGPT / Codex)
        Console.WriteLine("3c. Images and OpenAI Responses API");
        var pngPath = Path.Combine(Path.GetTempPath(), "agentdesk_test.png");
        File.WriteAllBytes(pngPath, Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg=="));
        var image = new ChatImage { File = pngPath, MimeType = "image/png", Name = "test.png" };
        var withImage = ChatMessage.User("What is in this picture?");
        withImage.Images = new List<ChatImage> { image };

        var vcfg = Presets.CustomOpenAI();
        vcfg.BaseUrl = $"http://127.0.0.1:{port}/v1";
        vcfg.Model = "vision";
        var vres = await ProviderFactory.Create(vcfg).CompleteAsync(new ChatRequest { Messages = new List<ChatMessage> { withImage } }, null, CancellationToken.None);
        Check(vres.Content == "saw image", "chat/completions sends the picture as an image_url part: " + vres.Content);

        var xcfg = Presets.Codex();
        xcfg.BaseUrl = $"http://127.0.0.1:{port}/v1";
        xcfg.ApiKey = "test-key";
        var codex = ProviderFactory.Create(xcfg);
        var xtext = new StringBuilder();
        var xthink = new StringBuilder();
        var xres = await codex.CompleteAsync(new ChatRequest { SystemPrompt = "S", Messages = new List<ChatMessage> { withImage }, Tools = tools },
            new StreamHandlers { OnText = t => xtext.Append(t), OnReasoning = r => xthink.Append(r) }, CancellationToken.None);
        Check(xres.Content == "Looking." && xtext.ToString() == "Looking.", "responses streamed text: " + xres.Content);
        Check(xthink.ToString().StartsWith("Plan: look at the scene."), "reasoning summary streamed: " + xthink);
        Check(xres.ToolCalls.Count == 1 && xres.ToolCalls[0].Id == "call_R" && xres.ToolCalls[0].ParseArguments()["action"]?.ToString() == "get_hierarchy", "function_call item -> tool call");
        Check(xres.InputTokens == 400 && xres.OutputTokens == 30, "responses usage parsed");
        Check(xres.ProviderItems != null && xres.ProviderItems.Count == 3 && xres.ProviderItems.All(i => i["id"] == null), "reasoning/message/function_call items kept for replay, ids removed");

        var xa = new ChatMessage { Role = ChatRole.Assistant, Content = xres.Content, ToolCalls = xres.ToolCalls, ProviderItems = xres.ProviderItems, ProviderItemsSource = xres.ProviderItemsSource };
        var xr2 = await codex.CompleteAsync(new ChatRequest
        {
            SystemPrompt = "S",
            Messages = new List<ChatMessage> { withImage, xa, ChatMessage.ToolResult(xres.ToolCalls[0], "Main Camera, Cube", false) },
            Tools = tools
        }, null, CancellationToken.None);
        Check(xr2.Content == "Done.", "second turn replays encrypted reasoning: " + xr2.Content);

        // ---------------------------------------------------------------- 3d. uv --system-certs
        Console.WriteLine("3d. uvx --system-certs");
        Check(Presets.UnityMcpStdio().Args[0] == "--system-certs", "MCP for Unity preset starts with --system-certs");
        var old = new McpServerConfig { Command = @"C:\Users\me\.local\bin\uvx.exe", Args = new List<string> { "--from", "mcpforunityserver==10.3.0", "mcp-for-unity" } };
        Check(AppSettings.EnsureSystemCerts(old) && old.Args[0] == "--system-certs" && old.Args.Count == 4, "flag added before --from for an absolute uvx path");
        Check(!AppSettings.EnsureSystemCerts(old) && old.Args.Count(a => a == "--system-certs") == 1, "not added twice");
        var npx = new McpServerConfig { Command = "npx", Args = new List<string> { "-y", "some-server" } };
        Check(!AppSettings.EnsureSystemCerts(npx) && npx.Args.Count == 2, "non-uvx servers untouched");

        // ---------------------------------------------------------------- 3e. Settings survive restarts
        Console.WriteLine("3e. Settings persistence");
        var dir = Path.Combine(Path.GetTempPath(), "agentdesk_settings_test_" + Guid.NewGuid().ToString("N").Substring(0, 6));
        Directory.CreateDirectory(dir);
        var sPath = Path.Combine(dir, AppSettings.FileName);
        var bPath = Path.Combine(dir, AppSettings.BackupFileName);
        string ProvidersJson(AppSettings a) => Newtonsoft.Json.JsonConvert.SerializeObject(a.Providers, AgentJson.Compact);

        var saved = AppSettings.LoadFrom(sPath, bPath, out var p0, out var n0); // first run: defaults
        Check(n0 && saved.Providers.Count >= 5, "first run creates default providers");
        var gpt = saved.Providers.First(x => x.Id == "openai-chatgpt");
        gpt.ApiKey = "sk-test-123"; gpt.Model = "gpt-custom"; gpt.BaseUrl = "https://example.test/v1";
        gpt.ReasoningEffort = "low"; gpt.Think = false; gpt.SendImages = false; gpt.Temperature = 0.7f; gpt.MaxTokens = 1234;
        gpt.ExtraHeaders["X-Org"] = "abc";
        var poolside = saved.Providers.First(x => x.Id == "poolside-laguna");
        poolside.ApiKey = "env:MY_POOLSIDE"; poolside.ToolMode = ToolMode.Prompted; poolside.FoldSystemIntoUser = true;
        var custom = Presets.CustomOpenAI(); custom.DisplayName = "LM Studio"; custom.Model = "qwen"; saved.Providers.Add(custom);
        saved.ActiveProviderId = custom.Id;
        saved.SystemPrompt = "Custom prompt";
        saved.SaveTo(sPath, bPath);

        var loaded = AppSettings.LoadFrom(sPath, bPath, out var p1, out var n1);
        Check(ProvidersJson(loaded) == ProvidersJson(saved), "every provider field round-trips (key, model, URL, effort, images, temperature, headers...)");
        Check(loaded.ActiveProviderId == custom.Id && loaded.SystemPrompt == "Custom prompt", "active provider and system prompt kept");
        Check(p1 == null && !n1, "clean load: no problem reported, no rewrite");
        Check(!File.Exists(sPath + ".tmp") && File.Exists(bPath), "atomic save left no temp file and wrote a backup");

        // MCP for Unity rewrote the file with only its server block (what happens if it can't read the file).
        File.WriteAllText(sPath, "{\"mcpServers\":{\"unityMCP\":{\"command\":\"uvx\",\"args\":[\"--from\",\"mcpforunityserver==10.4.0\",\"mcp-for-unity\"]}}}");
        var rec = AppSettings.LoadFrom(sPath, bPath, out var p2, out var n2);
        Check(ProvidersJson(rec) == ProvidersJson(saved) && rec.ActiveProviderId == custom.Id, "providers restored from backup after an external rewrite");
        Check(rec.McpServers["unityMCP"].Args.Contains("mcpforunityserver==10.4.0") && rec.McpServers["unityMCP"].Args[0] == "--system-certs", "newer MCP server entry from the file kept (+ --system-certs)");
        Check(p2 != null && n2, "recovery reported and saved");

        // Corrupt file: kept aside, never overwritten blindly.
        File.WriteAllText(sPath, "{ \"providers\": [ oops");
        var cor = AppSettings.LoadFrom(sPath, bPath, out var p3, out var n3);
        Check(ProvidersJson(cor) == ProvidersJson(saved), "corrupt file: providers recovered from backup");
        Check(Directory.GetFiles(dir, "agentdesk_settings.unreadable-*.json").Length == 1 && p3.Contains("unreadable"), "corrupt file copied aside: " + p3);

        // Settings from version 1.1 (no settingsVersion): new presets added once, user's providers untouched.
        File.Delete(bPath);
        File.WriteAllText(sPath, "{\"providers\":[{\"id\":\"mine\",\"displayName\":\"Mine\",\"kind\":\"OpenAICompatible\",\"baseUrl\":\"http://x/v1\",\"apiKey\":\"k\",\"model\":\"m\"}],\"activeProviderId\":\"mine\"}");
        var up = AppSettings.LoadFrom(sPath, bPath, out _, out var n4);
        Check(n4 && up.Providers[0].ApiKey == "k" && up.ActiveProviderId == "mine" && up.Providers.Any(x => x.Id == "openai-codex"), "upgrade from 1.1 keeps providers and adds ChatGPT/Codex");
        up.SaveTo(sPath, bPath);
        AppSettings.LoadFrom(sPath, bPath, out _, out var n5);
        Check(!n5, "upgrade happens only once");
        try { Directory.Delete(dir, true); } catch { }

        // ---------------------------------------------------------------- 3f. Unity help: resources, tool filter, compile check
        Console.WriteLine("3f. Unity help (fake MCP for Unity server)");
        {
            var hub = new McpHub();
            var fake = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "fake_unity_mcp.py");
            await hub.ConnectAllAsync(new Dictionary<string, McpServerConfig>
            {
                ["unityMCP"] = new McpServerConfig { Command = "python", Args = new List<string> { "-u", Path.GetFullPath(fake) }, TimeoutSeconds = 30 }
            });
            Check(hub.ToolCount == 10, "fake server connected: " + hub.ToolCount + " tools");
            Check(UnityAssist.IsUnityServer(hub, "unityMCP"), "recognised as MCP for Unity");

            var settings3 = new AppSettings();
            var laguna = Presets.PoolsideLaguna();
            var gpt3 = Presets.ChatGPT();
            Check(laguna.ToolSet == ToolSet.Essentials && gpt3.ToolSet == ToolSet.All, "Laguna preset uses essentials, ChatGPT all tools");
            var essentialSpecs = hub.GetToolSpecs((sv, t) => AgentSession.OfferTool(settings3, hub, laguna, sv, t)).Select(t => t.Name).ToList();
            var allSpecs = hub.GetToolSpecs((sv, t) => AgentSession.OfferTool(settings3, hub, gpt3, sv, t)).Select(t => t.Name).ToList();
            Check(!essentialSpecs.Contains("unityMCP__manage_probuilder") && essentialSpecs.Contains("unityMCP__create_script") && essentialSpecs.Count == 8,
                "essentials hide ProBuilder/VFX/tests/packages: " + string.Join(", ", essentialSpecs));
            Check(allSpecs.Count == 12 && allSpecs.Contains(McpHub.ReadResourceTool) && allSpecs.Contains(McpHub.ListResourcesTool), "all tools + 2 resource tools: " + allSpecs.Count);
            settings3.HiddenTools["unityMCP"] = new List<string> { "manage_scene" };
            Check(!hub.GetToolSpecs((sv, t) => AgentSession.OfferTool(settings3, hub, gpt3, sv, t)).Any(t => t.Name == "unityMCP__manage_scene"), "tool hidden in Settings is not offered");

            var listed = await hub.CallAsync(McpHub.ListResourcesTool, new JObject(), CancellationToken.None);
            Check(!listed.IsError && listed.Text.Contains("mcpforunity://editor/state") && listed.Text.Contains("{instance_id} (template)"), "list_resources shows resources and templates");
            var info = await hub.CallAsync(McpHub.ReadResourceTool, new JObject { ["uri"] = "mcpforunity://project/info" }, CancellationToken.None);
            Check(!info.IsError && info.Text.Contains("URP"), "read_resource returns project info");
            var missing = await hub.CallAsync(McpHub.ReadResourceTool, new JObject { ["uri"] = "mcpforunity://nope" }, CancellationToken.None);
            Check(missing.IsError && missing.Text.Contains(McpHub.ListResourcesTool), "unknown resource: clear error pointing at list_resources");

            Check(UnityAssist.ChangesScripts("create_script", new JObject()) && !UnityAssist.ChangesScripts("manage_script", new JObject { ["action"] = "read" })
                  && UnityAssist.ChangesScripts("batch_execute", JObject.Parse("{\"commands\":[{\"tool\":\"script_apply_edits\",\"params\":{}}]}"))
                  && !UnityAssist.ChangesScripts("manage_gameobject", new JObject()), "script-changing calls detected (incl. inside batch_execute)");

            foreach (var broken in new[] { false, true })
            {
                var since = UnityAssist.NowMs();
                await hub.CallAsync("unityMCP__create_script", new JObject { ["path"] = "Assets/Scripts/Rotator.cs", ["contents"] = broken ? "class Rotator { BROKEN }" : "class Rotator {}" }, CancellationToken.None);
                var statuses = new List<string>();
                var report = await UnityAssist.CompileCheckAsync(hub, "unityMCP", since, 30, statuses.Add, CancellationToken.None);
                Check(statuses.Count >= 1, "status shows the wait while compiling");
                if (!broken) Check(report.Contains("finished compiling with no compiler errors"), "clean compile reported: " + report.Trim());
                else Check(report.Contains("1 compiler error") && report.Contains("Rotator.cs(7,10): error CS1002") && !report.Contains("unrelated"),
                    "compiler error handed to the model: " + report.Trim().Replace("\n", " | "));
            }
            Check(UnityAssist.DefaultPlaybook.Contains("klink__read_resource") && UnityAssist.DefaultPlaybook.Contains("linearVelocity"), "playbook mentions the resource tool and Unity 6 APIs");
            hub.DisconnectAll();
        }

        // ---------------------------------------------------------------- 3g. Blender + Visual Studio
        Console.WriteLine("3g. Blender and Visual Studio servers");
        {
            var fakePy = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "fake_unity_mcp.py"));
            McpServerConfig Fake(string app) => new McpServerConfig { Command = "python", Args = new List<string> { "-u", fakePy, app }, TimeoutSeconds = 30 };
            var hub = new McpHub();
            await hub.ConnectAllAsync(new Dictionary<string, McpServerConfig>
            {
                ["unityMCP"] = Fake("unity"),
                ["blender"] = Fake("blender"),
                ["visualstudio"] = Fake("vs")
            });
            Check(AppSupport.Detect(hub, "unityMCP") == McpApp.Unity && AppSupport.Detect(hub, "blender") == McpApp.Blender && AppSupport.Detect(hub, "visualstudio") == McpApp.VisualStudio,
                "Unity, Blender and Visual Studio servers recognised");
            Check(AppSupport.Detect("my-vs", new[] { "LoadSolution", "FindSymbols" }) == McpApp.VisualStudio && AppSupport.Detect("vs-ide-bridge", new string[0]) == McpApp.VisualStudio
                  && AppSupport.Detect("filesystem", new[] { "read_file" }) == McpApp.Other, "other Visual Studio extensions recognised; unrelated servers left alone");

            var st = new AppSettings();
            var laguna = Presets.PoolsideLaguna();
            var offered = hub.GetToolSpecs((sv, t) => AgentSession.OfferTool(st, hub, laguna, sv, t)).Select(t => t.Name).ToList();
            Check(offered.Contains("blender__execute_blender_code") && offered.Contains("blender__look") && !offered.Contains("blender__generate_video"),
                "Blender essentials keep code/look, drop video generation");
            Check(offered.Contains("visualstudio__build_solution") && offered.Contains("visualstudio__errors_list") && !offered.Contains("visualstudio__debugger_launch")
                  && !offered.Contains("visualstudio__terminal_run") && !offered.Contains("visualstudio__breakpoint_enable"),
                "Visual Studio essentials keep build/errors, drop debugger/terminal");
            var all = hub.GetToolSpecs((sv, t) => AgentSession.OfferTool(st, hub, Presets.ChatGPT(), sv, t));
            Check(all.Count(t => t.Name.StartsWith("visualstudio__")) == 12 && all.Count(t => t.Name.StartsWith("blender__")) == 11, "All tools offers every Blender and Visual Studio tool");

            var cross = AppSupport.CrossAppNotes(new List<McpApp> { McpApp.Unity, McpApp.Blender, McpApp.VisualStudio });
            Check(cross.Contains("export_scene.fbx") && cross.Contains("refresh_unity") && cross.Contains(".sln"), "cross-app notes: Blender FBX into Unity, VS edits refreshed in Unity");
            Check(AppSupport.CrossAppNotes(new List<McpApp> { McpApp.Unity }) == null, "no cross-app notes with one app");
            Check(AppSupport.DefaultBlenderGuide.Contains("get_scene_info") && AppSupport.DefaultVisualStudioGuide.Contains("Error List"), "Blender and Visual Studio guides");
            hub.DisconnectAll();

            var blender = Presets.BlenderMcp();
            var cfgs = new AppSettings { McpServers = new Dictionary<string, McpServerConfig> { ["blender"] = blender } };
            cfgs.Normalize();
            Check(blender.Args.SequenceEqual(new[] { "--system-certs", "mcp-for-blender" }), "Blender preset: uvx --system-certs mcp-for-blender (not doubled)");
            Check(Presets.VisualStudioMcpServer().IsHttp && !LegacySseTransport.Wants(Presets.VisualStudioMcpServer())
                  && LegacySseTransport.Wants(new McpServerConfig { Url = "http://localhost:5050/sse" })
                  && LegacySseTransport.Wants(new McpServerConfig { Url = "http://localhost:5050", Type = "sse" }), "transport choice: Streamable HTTP by default, SSE for /sse or type sse");

            // Legacy HTTP+SSE server (older Visual Studio extensions).
            var ssePort = 8766;
            var sseProc = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("python",
                $"-u \"{Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "fake_sse_mcp.py"))}\" {ssePort}") { UseShellExecute = false, CreateNoWindow = true });
            try
            {
                await Task.Delay(1200);
                using var sseClient = new McpClient("vsSse", new McpServerConfig { Url = $"http://127.0.0.1:{ssePort}/sse", TimeoutSeconds = 20 });
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                await sseClient.ConnectAsync(cts.Token);
                Check(sseClient.IsConnected && sseClient.Tools.Count == 4, "legacy SSE: connected, " + sseClient.Tools.Count + " tools");
                var built = await sseClient.CallToolAsync("build_solution", new JObject(), cts.Token);
                Check(!built.IsError && built.Text.Contains("Build succeeded"), "legacy SSE: tool call answered over the event stream");
            }
            catch (Exception e) { Check(false, "legacy SSE: " + e.GetType().Name + ": " + e.Message); }
            finally { try { sseProc.Kill(); } catch { } }
        }

        // ---------------------------------------------------------------- 4. Real MCP for Unity over stdio
        Console.WriteLine("4. MCP client -> real MCP for Unity server (uvx, stdio)");
        using (var client = new McpClient("unityMCP", Presets.UnityMcpStdio()))
        {
            var log = new List<string>();
            client.Log += l => { lock (log) log.Add(l); };
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(150));
                await client.ConnectAsync(cts.Token);
                Check(client.IsConnected, $"initialize handshake: {client.ServerName} {client.ServerVersion}");
                Check(client.Tools.Count > 0, $"tools/list returned {client.Tools.Count} tools: {string.Join(", ", client.Tools.Take(8).Select(t => t.Name))}...");
            }
            catch (Exception e)
            {
                Check(false, "MCP stdio: " + e.GetType().Name + ": " + e.Message);
                lock (log) foreach (var l in log.TakeLast(15)) Console.WriteLine("    log: " + l);
            }
        }

        Console.WriteLine(failures == 0 ? "ALL PASSED" : $"{failures} FAILURE(S)");
        return failures;
    }
}
