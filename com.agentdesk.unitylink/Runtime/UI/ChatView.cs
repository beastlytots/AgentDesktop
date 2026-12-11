using System.Collections.Generic;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.UIElements;

namespace AgentDesk.UI
{
    /// <summary>Renders a conversation: bubbles, streaming text, thinking, tool-call cards and approvals.</summary>
    public class ChatView
    {
        public readonly ScrollView Scroll;
        readonly VisualElement _thread;
        readonly Dictionary<ChatMessage, MessageView> _views = new Dictionary<ChatMessage, MessageView>();
        readonly Dictionary<string, ToolCard> _cards = new Dictionary<string, ToolCard>();
        readonly List<TaskCompletionSource<ToolApproval>> _pendingApprovals = new List<TaskCompletionSource<ToolApproval>>();
        readonly ImageCache _images = new ImageCache();
        bool _scrollQueued;

        /// <summary>Raised when the user clicks a picture in the chat (the app shows it full size).</summary>
        public event System.Action<ChatImage, Texture2D> ImageClicked;
        public ImageCache Images => _images;

        public ChatView()
        {
            Scroll = new ScrollView(ScrollViewMode.Vertical);
            Scroll.AddToClassList("ad-messages");
            Scroll.horizontalScrollerVisibility = ScrollerVisibility.Hidden;
            _thread = new VisualElement();
            _thread.AddToClassList("ad-thread");
            Scroll.Add(_thread);
            // A fixed basis lets the list shrink to the space left by the header and composer instead of
            // growing with its content and pushing the input box off screen.
            Scroll.style.flexGrow = 1;
            Scroll.style.flexShrink = 1;
            Scroll.style.flexBasis = 0;
            Scroll.style.minHeight = 0;
        }

        public void Clear()
        {
            CancelApprovals();
            _thread.Clear();
            _views.Clear();
            _cards.Clear();
            _images.Clear();
        }

        public void ShowEmptyState(string providerName, int toolCount)
        {
            var box = new VisualElement();
            box.AddToClassList("ad-empty");
            box.Add(MarkdownLite.Text($"<b>{AppInfo.Name}</b>", "ad-empty-title"));
            box.Add(MarkdownLite.Text(MarkdownLite.Escape($"Model: {providerName}   |   MCP tools available: {toolCount}"), "ad-muted"));
            box.Add(MarkdownLite.Text("Try: \"List the GameObjects in the open scene\", \"Create a rotating cube with a script\" or \"Model a low-poly tree in Blender and add it to the Unity scene\".", "ad-muted"));
            _thread.Add(box);
        }

        public void LoadConversation(Conversation c)
        {
            Clear();
            foreach (var m in c.Messages)
            {
                AddMessage(m);
                if (m.Role == ChatRole.Assistant) UpdateMessage(m, true);
            }
            ScrollToBottom(force: true);
        }

        // ------------------------------------------------------------------ messages

        public void AddMessage(ChatMessage m)
        {
            if (_thread.Q(className: "ad-empty") is VisualElement empty) empty.RemoveFromHierarchy();

            switch (m.Role)
            {
                case ChatRole.User:
                {
                    var bubble = new VisualElement();
                    bubble.AddToClassList("ad-msg");
                    bubble.AddToClassList("ad-msg-user");
                    if (m.HasImages) bubble.Add(ImageStrip(m.Images, 220f));
                    if (!string.IsNullOrEmpty(m.Content)) bubble.Add(MarkdownLite.Plain(m.Content, "ad-text"));
                    _thread.Add(bubble);
                    break;
                }
                case ChatRole.Assistant:
                {
                    var v = new MessageView(m, this);
                    _views[m] = v;
                    _thread.Add(v.Root);
                    break;
                }
                case ChatRole.Tool:
                {
                    if (m.ToolCallId != null && _cards.TryGetValue(m.ToolCallId, out var card))
                    {
                        card.SetResult(m.Content, m.IsError);
                        if (m.HasImages) card.SetImages(ImageStrip(m.Images, 320f));
                    }
                    else
                    {
                        var orphan = new ToolCard(new ToolCall { Id = m.ToolCallId, Name = m.ToolName ?? "tool" });
                        orphan.SetResult(m.Content, m.IsError);
                        if (m.HasImages) orphan.SetImages(ImageStrip(m.Images, 320f));
                        _thread.Add(orphan.Root);
                    }
                    break;
                }
            }
            ScrollToBottom(force: m.Role == ChatRole.User);
        }

        public void UpdateMessage(ChatMessage m, bool final)
        {
            if (!_views.TryGetValue(m, out var v)) return;
            v.Update(final);

            if (final && m.HasToolCalls)
            {
                foreach (var call in m.ToolCalls)
                {
                    if (call.Id == null || _cards.ContainsKey(call.Id)) continue;
                    var card = new ToolCard(call);
                    _cards[call.Id] = card;
                    v.Tools.Add(card.Root);
                }
            }
            ScrollToBottom();
        }

        public void SetToolState(ToolCall call, ToolRunState state)
        {
            if (call.Id != null && _cards.TryGetValue(call.Id, out var card)) card.SetState(state);
        }

        public Task<ToolApproval> RequestApproval(ToolCall call)
        {
            var tcs = new TaskCompletionSource<ToolApproval>();
            if (call.Id == null || !_cards.TryGetValue(call.Id, out var card))
            {
                tcs.SetResult(ToolApproval.Allow);
                return tcs.Task;
            }
            _pendingApprovals.Add(tcs);
            card.ShowApproval(decision =>
            {
                _pendingApprovals.Remove(tcs);
                tcs.TrySetResult(decision);
            });
            ScrollToBottom(force: true);
            return tcs.Task;
        }

        public void CancelApprovals()
        {
            foreach (var t in _pendingApprovals.ToArray()) t.TrySetResult(ToolApproval.Deny);
            _pendingApprovals.Clear();
            foreach (var c in _cards.Values) c.HideApproval();
        }

        public void ScrollToBottom(bool force = false)
        {
            // Only follow the stream if the user is already near the bottom.
            var nearBottom = Scroll.verticalScroller.highValue - Scroll.scrollOffset.y < 120f;
            if (!force && !nearBottom) return;
            if (_scrollQueued) return;
            _scrollQueued = true;
            Scroll.schedule.Execute(() =>
            {
                _scrollQueued = false;
                Scroll.scrollOffset = new Vector2(0, Scroll.verticalScroller.highValue + 1000f);
            }).StartingIn(16);
        }

        // ------------------------------------------------------------------ images

        /// <summary>A wrapping row of pictures, each scaled to fit maxHeight; click to enlarge.</summary>
        public VisualElement ImageStrip(List<ChatImage> images, float maxHeight)
        {
            var strip = new VisualElement();
            strip.AddToClassList("ad-image-strip");
            foreach (var img in images) strip.Add(ImageTile(img, maxHeight));
            return strip;
        }

        VisualElement ImageTile(ChatImage img, float maxHeight)
        {
            var tile = new VisualElement();
            tile.AddToClassList("ad-image-tile");
            var tex = _images.Get(img);
            if (tex != null)
            {
                var pic = new Image { image = tex, scaleMode = ScaleMode.ScaleToFit };
                pic.AddToClassList("ad-image");
                float h = Mathf.Min(maxHeight, tex.height);
                pic.style.height = h;
                pic.style.width = h * tex.width / Mathf.Max(1f, tex.height);
                pic.tooltip = "Click to view full size";
                pic.RegisterCallback<ClickEvent>(_ => ImageClicked?.Invoke(img, tex));
                tile.Add(pic);
            }
            else
            {
                var missing = new Label(ImageStore.Exists(img) ? $"[{img.MimeType} - no preview]" : "[image no longer on disk]");
                missing.AddToClassList("ad-image-missing");
                missing.RegisterCallback<ClickEvent>(_ => ImageClicked?.Invoke(img, null));
                tile.Add(missing);
            }
            var caption = new Label(Caption(img));
            caption.AddToClassList("ad-image-caption");
            tile.Add(caption);
            return tile;
        }

        static string Caption(ChatImage img)
        {
            var size = img.Width > 0 ? $"  {img.Width}x{img.Height}" : "";
            var where = img.Source == "project" ? "  (in project)" : img.Source == "model" ? "  (generated)" : "";
            return MarkdownLite.Escape((img.Name ?? "image") + size + where);
        }

        // ------------------------------------------------------------------ views

        class MessageView
        {
            public readonly VisualElement Root;
            public readonly VisualElement Tools;
            readonly ChatMessage _m;
            readonly ChatView _owner;
            readonly VisualElement _pictures;
            readonly Foldout _thinking;
            readonly Label _thinkingText;
            readonly VisualElement _body;
            readonly Label _streaming;
            readonly IVisualElementScheduledItem _throttle;
            bool _dirty;

            public MessageView(ChatMessage m, ChatView owner)
            {
                _m = m;
                _owner = owner;
                Root = new VisualElement();
                Root.AddToClassList("ad-msg");
                Root.AddToClassList("ad-msg-assistant");

                var header = new VisualElement();
                header.AddToClassList("ad-msg-header");
                var role = new Label("Assistant");
                role.AddToClassList("ad-role");
                header.Add(role);
                header.Add(MarkdownLite.CopyButton(() => _m.Content ?? ""));
                Root.Add(header);

                _thinking = new Foldout { text = "Thinking", value = false };
                _thinking.AddToClassList("ad-thinking");
                _thinkingText = MarkdownLite.Plain("", "ad-thinking-text");
                _thinking.Add(_thinkingText);
                _thinking.style.display = DisplayStyle.None;
                Root.Add(_thinking);

                _body = new VisualElement();
                Root.Add(_body);
                _streaming = MarkdownLite.Plain("", "ad-text");
                _body.Add(_streaming);

                _pictures = new VisualElement();
                Root.Add(_pictures);

                Tools = new VisualElement();
                Root.Add(Tools);

                // Streaming updates are coalesced to ~20 per second.
                _throttle = Root.schedule.Execute(Flush).Every(50);
            }

            public void Update(bool final)
            {
                if (final)
                {
                    _throttle.Pause();
                    ApplyThinking();
                    if (_m.IsError)
                    {
                        _body.Clear();
                        _body.Add(MarkdownLite.Plain(_m.Content, "ad-error"));
                    }
                    else
                    {
                        MarkdownLite.Render(_body, _m.Content);
                    }
                    if (string.IsNullOrWhiteSpace(_m.Content)) _body.style.display = DisplayStyle.None;
                    else _body.style.display = DisplayStyle.Flex;
                    _pictures.Clear();
                    if (_m.HasImages) _pictures.Add(_owner.ImageStrip(_m.Images, 360f));
                }
                else
                {
                    _dirty = true;
                }
            }

            void Flush()
            {
                if (!_dirty) return;
                _dirty = false;
                ApplyThinking();
                var text = _m.Content ?? "";
                _streaming.text = text.Length > 12000 ? "..." + text.Substring(text.Length - 12000) : text;
            }

            void ApplyThinking()
            {
                if (string.IsNullOrEmpty(_m.Reasoning)) return;
                _thinking.style.display = DisplayStyle.Flex;
                _thinkingText.text = MarkdownLite.Clip(_m.Reasoning, 12000);
            }
        }

        class ToolCard
        {
            public readonly VisualElement Root;
            readonly ToolCall _call;
            readonly Label _state;
            readonly Foldout _details;
            readonly Label _result;
            readonly VisualElement _approval;
            readonly VisualElement _pictures;
            string _resultText = "";
            System.Action<ToolApproval> _onDecision;

            public ToolCard(ToolCall call)
            {
                _call = call;
                Root = new VisualElement();
                Root.AddToClassList("ad-tool");

                var header = new VisualElement();
                header.AddToClassList("ad-tool-header");
                var name = new Label(PrettyName(call.Name));
                name.AddToClassList("ad-tool-name");
                header.Add(name);
                _state = new Label("");
                _state.AddToClassList("ad-tool-state");
                header.Add(_state);
                Root.Add(header);

                _details = new Foldout { text = "Details", value = false };
                _details.AddToClassList("ad-tool-details");
                var argsText = PrettyJson(call.ArgumentsJson);
                var argsRow = new VisualElement();
                argsRow.AddToClassList("ad-row");
                var argsTitle = MarkdownLite.Plain("Arguments", "ad-muted");
                argsTitle.AddToClassList("ad-grow");
                argsRow.Add(argsTitle);
                argsRow.Add(MarkdownLite.CopyButton(() => argsText));
                _details.Add(argsRow);
                _details.Add(CodeLabel(MarkdownLite.Clip(argsText, 6000)));

                var resRow = new VisualElement();
                resRow.AddToClassList("ad-row");
                var resTitle = MarkdownLite.Plain("Result", "ad-muted");
                resTitle.AddToClassList("ad-grow");
                resRow.Add(resTitle);
                resRow.Add(MarkdownLite.CopyButton(() => _resultText));
                _details.Add(resRow);
                _result = MarkdownLite.Plain("(pending)", "ad-code");
                _details.Add(_result);
                Root.Add(_details);

                // Screenshots and other pictures stay visible even while Details is collapsed.
                _pictures = new VisualElement();
                Root.Add(_pictures);

                _approval = new VisualElement();
                _approval.AddToClassList("ad-approval");
                _approval.Add(MarkdownLite.Plain("Allow this tool to run in Unity?", "ad-text"));
                var row = new VisualElement();
                row.AddToClassList("ad-row");
                row.Add(Btn("Allow once", "ad-btn-primary", () => Decide(ToolApproval.Allow)));
                row.Add(Btn("Always allow", "ad-btn", () => Decide(ToolApproval.AlwaysAllow)));
                row.Add(Btn("Deny", "ad-btn-danger", () => Decide(ToolApproval.Deny)));
                _approval.Add(row);
                _approval.style.display = DisplayStyle.None;
                Root.Add(_approval);
            }

            static Button Btn(string text, string cls, System.Action a)
            {
                var b = new Button(a) { text = text };
                b.AddToClassList(cls);
                return b;
            }

            public void ShowApproval(System.Action<ToolApproval> onDecision)
            {
                _onDecision = onDecision;
                _details.value = true;
                _approval.style.display = DisplayStyle.Flex;
                SetState(ToolRunState.AwaitingApproval);
            }

            public void HideApproval()
            {
                _approval.style.display = DisplayStyle.None;
                _onDecision = null;
            }

            void Decide(ToolApproval d)
            {
                var cb = _onDecision;
                HideApproval();
                cb?.Invoke(d);
            }

            public void SetState(ToolRunState s)
            {
                foreach (var c in new[] { "ad-state-wait", "ad-state-run", "ad-state-ok", "ad-state-err", "ad-state-deny" })
                    _state.RemoveFromClassList(c);
                switch (s)
                {
                    case ToolRunState.AwaitingApproval: _state.text = "needs approval"; _state.AddToClassList("ad-state-wait"); break;
                    case ToolRunState.Running: _state.text = "running..."; _state.AddToClassList("ad-state-run"); break;
                    case ToolRunState.Done: _state.text = "done"; _state.AddToClassList("ad-state-ok"); break;
                    case ToolRunState.Error: _state.text = "error"; _state.AddToClassList("ad-state-err"); break;
                    case ToolRunState.Denied: _state.text = "denied"; _state.AddToClassList("ad-state-deny"); break;
                }
            }

            public void SetImages(VisualElement strip)
            {
                _pictures.Clear();
                _pictures.Add(strip);
            }

            /// <summary>JSON/code shown with syntax colours (falls back to plain text).</summary>
            static Label CodeLabel(string text)
            {
                var rich = CodeHighlighter.Highlight(text, "json");
                var l = rich != null ? MarkdownLite.Text(rich, "ad-code") : MarkdownLite.Plain(text, "ad-code");
                return l;
            }

            public void SetResult(string text, bool isError)
            {
                _resultText = text ?? "";
                var shown = MarkdownLite.Clip(PrettyJsonIfJson(_resultText), 8000);
                var t = shown.TrimStart();
                var rich = !isError && (t.StartsWith("{") || t.StartsWith("[")) ? CodeHighlighter.Highlight(shown, "json") : null;
                _result.enableRichText = rich != null;
                _result.text = rich ?? shown;
                if (_state.text == "" || _state.text == "running..." || _state.text == "needs approval")
                    SetState(isError ? ToolRunState.Error : ToolRunState.Done);
                if (isError) _result.AddToClassList("ad-error");
            }

            static string PrettyName(string exposed)
            {
                if (string.IsNullOrEmpty(exposed)) return "tool";
                var i = exposed.IndexOf(Mcp.McpHub.Separator, System.StringComparison.Ordinal);
                return i < 0 ? exposed : $"{exposed.Substring(i + Mcp.McpHub.Separator.Length)}   ({exposed.Substring(0, i)})";
            }

            static string PrettyJsonIfJson(string text)
            {
                var t = (text ?? "").Trim();
                if (t.Length == 0 || t.Length > 200000 || !(t.StartsWith("{") || t.StartsWith("["))) return text;
                try { return JToken.Parse(t).ToString(Formatting.Indented); }
                catch (JsonException) { return text; }
            }

            static string PrettyJson(string json)
            {
                try { return JToken.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json).ToString(Formatting.Indented); }
                catch (JsonException) { return json; }
            }
        }
    }
}
