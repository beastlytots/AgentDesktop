using System;
using System.Collections.Generic;
using System.Linq;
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
                    var tools = provider.Config.ToolMode == ToolMode.None ? new List<ToolSpec>() : _hub.GetToolSpecs();
                    var request = new ChatRequest
                    {
                        SystemPrompt = BuildSystemPrompt(),
                        Messages = PrepareHistory(conv.Messages),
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
                    if (string.IsNullOrWhiteSpace(msg.Content) && !msg.HasToolCalls)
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

            bool allowed = _settings.AutoApproveTools || _settings.AlwaysAllowedTools.Contains(call.Name);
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
                var r = await _hub.CallAsync(call.Name, args, ct);
                var text = string.IsNullOrWhiteSpace(r.Text) ? "(no output)" : r.Text;
                if (text.Length > _settings.MaxToolResultChars)
                    text = text.Substring(0, _settings.MaxToolResultChars) + $"\n... [truncated {text.Length - _settings.MaxToolResultChars} chars]";
                ToolStateChanged?.Invoke(call, r.IsError ? ToolRunState.Error : ToolRunState.Done);
                return ChatMessage.ToolResult(call, text, r.IsError);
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

        string BuildSystemPrompt()
        {
            var prompt = _settings.SystemPrompt ?? "";
            var instructions = _hub.GetServerInstructions();
            if (!string.IsNullOrWhiteSpace(instructions)) prompt += "\n\n# MCP server notes\n" + instructions;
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
