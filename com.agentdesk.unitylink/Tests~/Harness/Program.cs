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
