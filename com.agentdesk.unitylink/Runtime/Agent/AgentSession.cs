using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using AgentDesk.Mcp;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace AgentDesk
{
    public enum ToolApproval { Allow, AlwaysAllow, Deny }

    public enum ToolRunState { AwaitingApproval, Running, Done, Error, Denied }

    /// <summary>
    /// The agent loop: send the conversation to the model, run any tool calls it makes through MCP,
    /// feed the results back, repeat until the model answers without tools.
    /// Must be driven from the Unity main thread.
    /// </summary>
    public class AgentSession
    {
        readonly AppSettings _settings;
        readonly McpHub _hub;

        public event Action<ChatMessage> MessageAdded;
        /// <summary>(message, final). final=false while tokens stream in.</summary>
        public event Action<ChatMessage, bool> MessageUpdated;
        public event Action<ToolCall, ToolRunState> ToolStateChanged;
        public event Action<string> StatusChanged;
        public event Action Saved;

        /// <summary>Asked before each tool runs unless auto-approve or "always allow" applies.</summary>
        public Func<ToolCall, Task<ToolApproval>> RequestApproval;

        public bool IsBusy { get; private set; }

        public AgentSession(AppSettings settings, McpHub hub)
        {
            _settings = settings;
            _hub = hub;
        }

        public async Task RunAsync(Conversation conv, IChatProvider provider, CancellationToken ct)
        {
            if (IsBusy) throw new InvalidOperationException("Agent is already running.");
            IsBusy = true;
            try
            {
                for (int iteration = 0; iteration < _settings.MaxToolIterations; iteration++)
                {
                    var tools = provider.Config.ToolMode == ToolMode.None ? new List<ToolSpec>() : _hub.GetToolSpecs((server, tool) => OfferTool(provider.Config, server, tool));
                    var request = new ChatRequest
                    {
                        SystemPrompt = BuildSystemPrompt(provider.Config, tools.Count > 0),
                        Messages = LimitImages(PrepareHistory(conv.Messages), provider.Config),
                        Tools = tools
                    };

                    var msg = new ChatMessage { Role = ChatRole.Assistant, Content = "" };
                    conv.Messages.Add(msg);
                    MessageAdded?.Invoke(msg);
                    StatusChanged?.Invoke($"{provider.Config.DisplayName} is thinking...");

                    var handlers = new StreamHandlers
                    {
                        OnText = t => { msg.Content += t; MessageUpdated?.Invoke(msg, false); },
                        OnReasoning = r => { msg.Reasoning += r; MessageUpdated?.Invoke(msg, false); }
                    };

                    ChatResult result;
                    try
                    {
                        result = await provider.CompleteAsync(request, handlers, ct);
                    }
                    catch (OperationCanceledException)
                    {
                        msg.Content = string.IsNullOrEmpty(msg.Content) ? "(stopped)" : msg.Content + "\n\n(stopped)";
                        MessageUpdated?.Invoke(msg, true);
                        Save(conv);
                        StatusChanged?.Invoke("Stopped.");
                        return;
                    }
                    catch (Exception e)
                    {
                        msg.IsError = true;
                        msg.Content = (string.IsNullOrEmpty(msg.Content) ? "" : msg.Content + "\n\n") + "Error: " + e.Message;
                        MessageUpdated?.Invoke(msg, true);
                        Save(conv);
                        StatusChanged?.Invoke("Error - see message.");
                        return;
                    }

                    msg.Content = result.Content ?? "";
                    if (!string.IsNullOrEmpty(result.Reasoning)) msg.Reasoning = result.Reasoning;
                    msg.ToolCalls = result.ToolCalls != null && result.ToolCalls.Count > 0 ? result.ToolCalls : null;
                    msg.ProviderItems = result.ProviderItems;
                    msg.ProviderItemsSource = result.ProviderItemsSource;
                    if (result.Images != null && result.Images.Count > 0) msg.Images = result.Images;
                    if (string.IsNullOrWhiteSpace(msg.Content) && !msg.HasToolCalls && !msg.HasImages)
                        msg.Content = result.FinishReason == "length" ? "(response hit the max token limit)" : "(empty response)";
                    MessageUpdated?.Invoke(msg, true);
                    Save(conv);

                    if (!msg.HasToolCalls)
                    {
                        StatusChanged?.Invoke(result.OutputTokens > 0 ? $"Done ({result.InputTokens} in / {result.OutputTokens} out tokens)." : "Done.");
                        return;
                    }

                    foreach (var call in msg.ToolCalls)
                    {
                        if (ct.IsCancellationRequested) break;
                        var toolMsg = await ExecuteToolAsync(call, ct);
                        conv.Messages.Add(toolMsg);
                        MessageAdded?.Invoke(toolMsg);
                        Save(conv);
                    }

                    if (ct.IsCancellationRequested)
                    {
                        StatusChanged?.Invoke("Stopped.");
                        return;
                    }
                }

                var note = ChatMessage.Assistant($"(Stopped after {_settings.MaxToolIterations} tool rounds. Say \"continue\" to keep going.)");
                conv.Messages.Add(note);
                MessageAdded?.Invoke(note);
                Save(conv);
                StatusChanged?.Invoke("Tool round limit reached.");
            }
            finally
            {
                IsBusy = false;
            }
        }

        async Task<ChatMessage> ExecuteToolAsync(ToolCall call, CancellationToken ct)
        {
            JObject args;
            try
            {
                var tok = string.IsNullOrWhiteSpace(call.ArgumentsJson) ? new JObject() : JToken.Parse(call.ArgumentsJson);
                args = tok as JObject ?? throw new JsonException("arguments must be a JSON object");
            }
            catch (JsonException e)
            {
                ToolStateChanged?.Invoke(call, ToolRunState.Error);
                return ChatMessage.ToolResult(call, $"Invalid JSON arguments ({e.Message}). Send a valid JSON object.", true);
            }

            // Reading resources changes nothing, so it never needs approval.
            bool allowed = _settings.AutoApproveTools || McpHub.IsBuiltIn(call.Name) || _settings.AlwaysAllowedTools.Contains(call.Name);
            if (!allowed && RequestApproval != null)
            {
                ToolStateChanged?.Invoke(call, ToolRunState.AwaitingApproval);
                StatusChanged?.Invoke($"Waiting for approval: {call.Name}");
                var decision = await RequestApproval(call);
                if (decision == ToolApproval.AlwaysAllow && !_settings.AlwaysAllowedTools.Contains(call.Name))
                {
                    _settings.AlwaysAllowedTools.Add(call.Name);
                    _settings.Save();
                }
                allowed = decision != ToolApproval.Deny;
            }
            else if (!allowed)
            {
                allowed = true; // no approval UI attached
            }

            if (!allowed || ct.IsCancellationRequested)
            {
                ToolStateChanged?.Invoke(call, ToolRunState.Denied);
                return ChatMessage.ToolResult(call, ct.IsCancellationRequested
                    ? "Cancelled by the user."
                    : "The user denied this tool call. Ask them how to proceed or try a different approach.", true);
            }

            ToolStateChanged?.Invoke(call, ToolRunState.Running);
            StatusChanged?.Invoke($"Running {call.Name}...");
            try
            {
                var changedAt = UnityAssist.NowMs();
                var r = await _hub.CallAsync(call.Name, args, ct);
                var text = string.IsNullOrWhiteSpace(r.Text) ? "(no output)" : r.Text;
                if (text.Length > _settings.MaxToolResultChars)
                    text = text.Substring(0, _settings.MaxToolResultChars) + $"\n... [truncated {text.Length - _settings.MaxToolResultChars} chars]";

                // After a script change, wait for Unity to compile and hand the model any compiler errors.
                if (_settings.AutoCompileCheck && !r.IsError && _hub.TryResolve(call.Name, out var server, out var tool)
                    && UnityAssist.IsUnityServer(_hub, server) && UnityAssist.ChangesScripts(tool, args))
                {
                    ToolStateChanged?.Invoke(call, ToolRunState.Running);
                    text += await UnityAssist.CompileCheckAsync(_hub, server, changedAt, _settings.CompileCheckTimeoutSeconds,
                        s => StatusChanged?.Invoke(s), ct);
                }
                ToolStateChanged?.Invoke(call, r.IsError ? ToolRunState.Error : ToolRunState.Done);
                var toolMsg = ChatMessage.ToolResult(call, text, r.IsError);
                toolMsg.Images = await CollectImagesAsync(call, r, ct);
                return toolMsg;
            }
            catch (OperationCanceledException)
            {
                ToolStateChanged?.Invoke(call, ToolRunState.Error);
                return ChatMessage.ToolResult(call, "Cancelled by the user.", true);
            }
            catch (Exception e)
            {
                ToolStateChanged?.Invoke(call, ToolRunState.Error);
                return ChatMessage.ToolResult(call, "Tool call failed: " + e.Message, true);
            }
        }

        // ------------------------------------------------------------------ images

        const int MaxImagesPerToolResult = 8;
        const long MaxImageFileBytes = 30L * 1024 * 1024;

        // Windows absolute paths and project-relative Assets/... or Packages/... paths ending in .png/.jpg.
        static readonly Regex AbsoluteImagePath = new Regex(@"[A-Za-z]:[\\/](?:[^""'<>|\r\n*?:\[\]]+?)\.(?:png|jpe?g)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex ProjectImagePath = new Regex(@"(?<![\w/\\])(?:Assets|Packages)[\\/](?:[^""'<>|\r\n*?:\[\]]+?)\.(?:png|jpe?g)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>
        /// Pictures from a tool result: inline MCP images (e.g. manage_camera screenshot with include_image)
        /// are saved and also sent to the model; image files the tool mentions (a screenshot or generated
        /// texture saved into the Unity project) are shown in the chat only.
        /// </summary>
        async Task<List<ChatImage>> CollectImagesAsync(ToolCall call, McpToolResult r, CancellationToken ct)
        {
            var images = new List<ChatImage>();
            var label = PrettyToolName(call.Name);
            try
            {
                foreach (var (b64, mime) in r.InlineImages().Take(MaxImagesPerToolResult))
                {
                    var img = ImageStore.SaveBase64(b64, mime, "tool", label);
                    if (img != null) images.Add(img);
                }

                if (_settings.ShowImagesFromToolPaths && !r.IsError && images.Count < MaxImagesPerToolResult && !string.IsNullOrEmpty(r.Text))
                {
                    var text = r.Text.Replace("\\\\", "\\"); // JSON-escaped Windows paths
                    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (Match m in AbsoluteImagePath.Matches(text))
                        TryAddFile(m.Value, images, seen);

                    var relative = ProjectImagePath.Matches(text).Cast<Match>().Select(m => m.Value).Distinct().ToList();
                    if (relative.Count > 0 && images.Count < MaxImagesPerToolResult)
                    {
                        var roots = await _hub.GetProjectRootsAsync(ct);
                        foreach (var rel in relative)
                            foreach (var root in roots)
                                if (TryAddFile(Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar)), images, seen)) break;
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e)
            {
                UnityEngine.Debug.LogWarning("[AgentDesk] Could not read images from tool result: " + e.Message);
            }
            return images.Count > 0 ? images : null;
        }

        static bool TryAddFile(string path, List<ChatImage> images, HashSet<string> seen)
        {
            if (images.Count >= MaxImagesPerToolResult) return false;
            try
            {
                var full = Path.GetFullPath(path.Trim());
                if (!seen.Add(full) || !File.Exists(full)) return false;
                if (new FileInfo(full).Length > MaxImageFileBytes) return false;
                images.Add(ImageStore.Reference(full, "project", sendToModel: false));
                return true;
            }
            catch (Exception)
            {
                return false; // not a valid path
            }
        }

        static string PrettyToolName(string exposed)
        {
            if (string.IsNullOrEmpty(exposed)) return "tool";
            var i = exposed.IndexOf(McpHub.Separator, StringComparison.Ordinal);
            return i < 0 ? exposed : exposed.Substring(i + McpHub.Separator.Length);
        }

        /// <summary>
        /// Keeps the newest MaxImagesPerRequest sendable images and drops the rest from this request only
        /// (the chat still shows them). Models without vision get a short note instead of pictures.
        /// </summary>
        List<ChatMessage> LimitImages(List<ChatMessage> history, ProviderConfig cfg)
        {
            int budget = cfg.SendImages ? Math.Max(0, _settings.MaxImagesPerRequest) : 0;
            var output = new List<ChatMessage>(history);
            for (int i = output.Count - 1; i >= 0; i--)
            {
                var m = output[i];
                if (!m.HasImages) continue;
                var keep = new List<ChatImage>();
                int dropped = 0;
                for (int k = m.Images.Count - 1; k >= 0; k--)
                {
                    var img = m.Images[k];
                    if (!img.SendToModel || m.Role == ChatRole.Assistant) continue;
                    if (budget > 0) { keep.Insert(0, img); budget--; }
                    else dropped++;
                }
                var copy = m.WithImages(keep.Count > 0 ? keep : null);
                if (dropped > 0 && m.Role == ChatRole.User)
                    copy.Content = (copy.Content ?? "") + (cfg.SendImages
                        ? $"\n[{dropped} earlier image(s) omitted from this request]"
                        : $"\n[The user attached {dropped} image(s), but this model is set not to receive images.]");
                output[i] = copy;
            }
            return output;
        }

        /// <summary>Tool filter: tools hidden in Settings, and the essential set for providers that use it.</summary>
        bool OfferTool(ProviderConfig provider, string server, string tool) => OfferTool(_settings, _hub, provider, server, tool);

        public static bool OfferTool(AppSettings settings, McpHub hub, ProviderConfig provider, string server, string tool)
        {
            if (settings.HiddenTools.TryGetValue(server, out var hidden) && hidden != null && hidden.Contains(tool)) return false;
            if (provider.ToolSet == ToolSet.Essentials)
            {
                var app = AppSupport.Detect(hub, server);
                if (app != McpApp.Other) return AppSupport.IsEssential(app, tool);
            }
            return true;
        }

        string BuildSystemPrompt(ProviderConfig provider, bool toolsOffered)
        {
            var prompt = _settings.SystemPrompt ?? "";
            var instructions = _hub.GetServerInstructions();
            if (!string.IsNullOrWhiteSpace(instructions)) prompt += "\n\n# MCP server notes\n" + instructions;

            var apps = toolsOffered
                ? _hub.ToolsByServer().Keys.Select(s => AppSupport.Detect(_hub, s)).Where(a => a != McpApp.Other).Distinct().OrderBy(a => a).ToList()
                : new List<McpApp>();
            bool unity = apps.Contains(McpApp.Unity);
            if (_settings.UseUnityPlaybook)
            {
                foreach (var app in apps) prompt += "\n\n" + AppSupport.LoadGuide(app).Trim();
                var cross = AppSupport.CrossAppNotes(apps);
                if (cross != null) prompt += "\n\n" + cross;
            }
            if (apps.Count > 0 && provider.ToolSet == ToolSet.Essentials)
                prompt += $"\n\nOnly the everyday tools of {string.Join(", ", apps.Select(AppSupport.DisplayName))} are offered to you. If a task needs a tool you don't have " +
                          "(for example ProBuilder, animation, VFX, packages or builds in Unity, debugger tools in Visual Studio, video or world generation in Blender), " +
                          "tell the user to set this model's \"MCP tools offered\" to \"All tools\" in Settings.";
            if (unity && _settings.AutoCompileCheck)
                prompt += "\n\nAfter any tool that creates, edits or deletes a C# script, the app waits for Unity to compile and appends " +
                          "\"[" + AppInfo.Name + " compile check]\" with the result to that tool's output. Read it: fix every compiler error it lists before continuing.";
            if (!string.IsNullOrWhiteSpace(provider.ExtraInstructions))
                prompt += "\n\n# Notes for this model\n" + provider.ExtraInstructions.Trim();
            prompt += $"\n\nToday's date: {DateTime.Now:yyyy-MM-dd}.";
            return prompt;
        }

        /// <summary>
        /// Copies history for the API, dropping failed/empty turns and adding a result for any tool call
        /// that never got one (e.g. the user pressed Stop), since APIs reject dangling tool calls.
        /// </summary>
        static List<ChatMessage> PrepareHistory(List<ChatMessage> messages)
        {
            var output = new List<ChatMessage>();
            for (int i = 0; i < messages.Count; i++)
            {
                var m = messages[i];
                if (m.Role == ChatRole.Assistant && m.IsError && !m.HasToolCalls) continue;
                if (m.Role == ChatRole.Assistant && string.IsNullOrEmpty(m.Content) && !m.HasToolCalls) continue;
                output.Add(m);

                if (m.Role == ChatRole.Assistant && m.HasToolCalls)
                {
                    var answered = new HashSet<string>();
                    int j = i + 1;
                    while (j < messages.Count && messages[j].Role == ChatRole.Tool)
                    {
                        output.Add(messages[j]);
                        answered.Add(messages[j].ToolCallId);
                        j++;
                    }
                    foreach (var call in m.ToolCalls.Where(c => !answered.Contains(c.Id)))
                        output.Add(ChatMessage.ToolResult(call, "Cancelled by the user.", true));
                    i = j - 1;
                }
                else if (m.Role == ChatRole.Tool && (output.Count < 2 || !output.Take(output.Count - 1).Any(x => x.HasToolCalls && x.ToolCalls.Any(c => c.Id == m.ToolCallId))))
                {
                    output.RemoveAt(output.Count - 1); // orphan tool result
                }
            }
            return output;
        }

        void Save(Conversation conv) => Saved?.Invoke();
    }
}
