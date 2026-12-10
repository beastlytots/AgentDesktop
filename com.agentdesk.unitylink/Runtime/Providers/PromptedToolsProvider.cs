using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace AgentDesk
{
    /// <summary>
    /// Tool calling for models without native function calling (e.g. Gemma 3 on Google AI Studio).
    /// Tools are described in the system prompt; the model answers with
    /// &lt;tool_call&gt;{"name": "...", "arguments": {...}}&lt;/tool_call&gt; blocks which are parsed here.
    /// Tool results go back as user messages wrapped in &lt;tool_result&gt;.
    /// </summary>
    public class PromptedToolsProvider : IChatProvider
    {
        readonly IChatProvider _inner;

        public PromptedToolsProvider(IChatProvider inner) { _inner = inner; }

        public ProviderConfig Config => _inner.Config;
        public bool SupportsNativeTools => false;

        public async Task<ChatResult> CompleteAsync(ChatRequest request, StreamHandlers stream, CancellationToken ct)
        {
            stream ??= new StreamHandlers();
            var flat = FlattenToolHistory(request, includeToolInstructions: true);
            var filter = new ToolCallStreamFilter(stream);
            var handlers = new StreamHandlers { OnText = filter.Push, OnReasoning = stream.OnReasoning };

            var res = await _inner.CompleteAsync(flat, handlers, ct);

            var calls = ParseToolCalls(res.Content, out var visible);
            res.Content = visible;
            res.ToolCalls.AddRange(calls);
            return res;
        }

        // ------------------------------------------------------------------ request shaping

        public static ChatRequest FlattenToolHistory(ChatRequest r, bool includeToolInstructions)
        {
            var sys = r.SystemPrompt ?? "";
            if (includeToolInstructions && r.Tools != null && r.Tools.Count > 0)
                sys = (sys + "\n\n" + BuildToolInstructions(r.Tools)).Trim();

            var outMsgs = new List<ChatMessage>();

            void Add(ChatRole role, string text, List<ChatImage> images = null)
            {
                bool hasImages = images != null && images.Count > 0;
                if (string.IsNullOrEmpty(text) && !hasImages) return;
                var last = outMsgs.LastOrDefault();
                if (last != null && last.Role == role)
                {
                    if (!string.IsNullOrEmpty(text)) last.Content = string.IsNullOrEmpty(last.Content) ? text : last.Content + "\n\n" + text;
                }
                else
                {
                    last = new ChatMessage { Role = role, Content = text ?? "" };
                    outMsgs.Add(last);
                }
                if (hasImages)
                {
                    last.Images = last.Images == null ? new List<ChatImage>() : new List<ChatImage>(last.Images);
                    last.Images.AddRange(images);
                }
            }

            foreach (var m in r.Messages)
            {
                switch (m.Role)
                {
                    case ChatRole.User:
                    case ChatRole.System:
                        Add(ChatRole.User, m.Content, m.Images);
                        break;
                    case ChatRole.Assistant:
                        var sb = new StringBuilder(m.Content ?? "");
                        if (m.HasToolCalls)
                            foreach (var tc in m.ToolCalls)
                            {
                                var call = new JObject { ["name"] = tc.Name, ["arguments"] = tc.ParseArguments() };
                                sb.Append("\n<tool_call>\n").Append(call.ToString(Formatting.None)).Append("\n</tool_call>");
                            }
                        Add(ChatRole.Assistant, sb.ToString().Trim().Length == 0 ? "(no reply)" : sb.ToString().Trim());
                        break;
                    case ChatRole.Tool:
                        Add(ChatRole.User, $"<tool_result name=\"{m.ToolName}\"{(m.IsError ? " error=\"true\"" : "")}>\n{m.Content}\n</tool_result>", m.Images);
                        break;
                }
            }

            // Chat templates like Gemma's must start with a user turn.
            if (outMsgs.Count == 0 || outMsgs[0].Role != ChatRole.User)
                outMsgs.Insert(0, new ChatMessage { Role = ChatRole.User, Content = "(conversation start)" });

            return new ChatRequest { SystemPrompt = sys, Messages = outMsgs, Tools = new List<ToolSpec>() };
        }

        public static string BuildToolInstructions(List<ToolSpec> tools)
        {
            var sb = new StringBuilder();
            sb.AppendLine("# Tools");
            sb.AppendLine("You can call tools that act on the connected Unity Editor. To call a tool, write one or more blocks in exactly this format, then STOP and wait for the results:");
            sb.AppendLine();
            sb.AppendLine("<tool_call>");
            sb.AppendLine("{\"name\": \"tool_name\", \"arguments\": {\"param\": \"value\"}}");
            sb.AppendLine("</tool_call>");
            sb.AppendLine();
            sb.AppendLine("Rules:");
            sb.AppendLine("- The JSON must be valid: double quotes, no comments, no trailing commas.");
            sb.AppendLine("- Only call tools listed below, using the exact name.");
            sb.AppendLine("- Results arrive in the next message inside <tool_result> blocks. Never invent results yourself.");
            sb.AppendLine("- When the task is finished, answer normally with no <tool_call> block.");
            sb.AppendLine();
            sb.AppendLine("## Available tools");
            foreach (var t in tools)
            {
                sb.AppendLine();
                sb.AppendLine("### " + t.Name);
                if (!string.IsNullOrWhiteSpace(t.Description)) sb.AppendLine(t.Description.Trim());
                sb.AppendLine("Parameters: " + SchemaUtil.ForOpenAI(t.InputSchema).ToString(Formatting.None));
            }
            return sb.ToString();
        }

        // ------------------------------------------------------------------ parsing

        static readonly Regex TagBlock = new Regex(@"<tool_call>\s*(.*?)\s*(?:</tool_call>|$)", RegexOptions.Singleline | RegexOptions.Compiled);
        static readonly Regex FenceBlock = new Regex(@"```tool_call\s*(.*?)\s*```", RegexOptions.Singleline | RegexOptions.Compiled);

        /// <summary>Extracts tool calls and returns the text with the blocks removed.</summary>
        public static List<ToolCall> ParseToolCalls(string text, out string visible)
        {
            var calls = new List<ToolCall>();
            text ??= "";

            string Evaluate(Match m)
            {
                var call = TryParseCall(m.Groups[1].Value);
                if (call != null) calls.Add(call);
                return "";
            }

            var stripped = TagBlock.Replace(text, Evaluate);
            stripped = FenceBlock.Replace(stripped, Evaluate);
            visible = stripped.Trim();
            return calls;
        }

        static ToolCall TryParseCall(string raw)
        {
            raw = raw.Trim();
            if (raw.StartsWith("```"))
            {
                raw = Regex.Replace(raw, @"^```[a-zA-Z]*\s*", "");
                raw = Regex.Replace(raw, @"```\s*$", "");
            }
            int start = raw.IndexOf('{');
            int end = raw.LastIndexOf('}');
            if (start < 0 || end <= start) return null;
            raw = raw.Substring(start, end - start + 1);

            try
            {
                var o = JObject.Parse(raw);
                var name = (string)(o["name"] ?? o["tool"] ?? o["function"]);
                if (string.IsNullOrWhiteSpace(name)) return null;
                var args = o["arguments"] ?? o["parameters"] ?? o["args"] ?? new JObject();
                if (args.Type == JTokenType.String)
                {
                    try { args = JToken.Parse((string)args); } catch (JsonException) { args = new JObject(); }
                }
                return new ToolCall { Id = Ids.New("call_"), Name = name.Trim(), ArgumentsJson = args.ToString(Formatting.None) };
            }
            catch (JsonException)
            {
                return null;
            }
        }

        /// <summary>Forwards streamed text to the UI but hides &lt;tool_call&gt; blocks while they stream in.</summary>
        class ToolCallStreamFilter
        {
            const string Open = "<tool_call>";
            const string Close = "</tool_call>";
            const string Fence = "```tool_call";
            readonly StreamHandlers _out;
            readonly StringBuilder _all = new StringBuilder();
            int _emitted;

            public ToolCallStreamFilter(StreamHandlers output) { _out = output; }

            public void Push(string delta)
            {
                _all.Append(delta);
                var visible = Visible(_all.ToString());
                if (visible.Length > _emitted)
                {
                    _out.Text(visible.Substring(_emitted));
                    _emitted = visible.Length;
                }
            }

            static string Visible(string s)
            {
                var sb = new StringBuilder();
                int i = 0;
                while (i < s.Length)
                {
                    int open = IndexOfAny(s, i, out var isFence);
                    if (open < 0)
                    {
                        var rest = s.Substring(i);
                        sb.Append(rest.Substring(0, rest.Length - PartialPrefixLength(rest)));
                        break;
                    }
                    sb.Append(s, i, open - i);
                    var closeTok = isFence ? "```" : Close;
                    int from = open + (isFence ? Fence.Length : Open.Length);
                    int close = s.IndexOf(closeTok, from, System.StringComparison.Ordinal);
                    if (close < 0) break; // still inside a block
                    i = close + closeTok.Length;
                }
                return sb.ToString();
            }

            static int IndexOfAny(string s, int from, out bool isFence)
            {
                int a = s.IndexOf(Open, from, System.StringComparison.Ordinal);
                int b = s.IndexOf(Fence, from, System.StringComparison.Ordinal);
                isFence = b >= 0 && (a < 0 || b < a);
                return isFence ? b : a;
            }

            /// <summary>Length of a trailing fragment that could be the start of a tool block.</summary>
            static int PartialPrefixLength(string s)
            {
                int best = 0;
                foreach (var tok in new[] { Open, Fence })
                    for (int len = System.Math.Min(tok.Length - 1, s.Length); len > best; len--)
                        if (s.EndsWith(tok.Substring(0, len), System.StringComparison.Ordinal)) { best = len; break; }
                return best;
            }
        }
    }
}
