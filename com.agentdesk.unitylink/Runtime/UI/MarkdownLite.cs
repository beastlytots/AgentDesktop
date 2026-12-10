using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.UIElements;

namespace AgentDesk.UI
{
    /// <summary>
    /// Small Markdown renderer for UI Toolkit: paragraphs, headings, lists, quotes, rules,
    /// fenced code blocks (with Copy), **bold**, *italic*, `code`, [links](url).
    /// </summary>
    public static class MarkdownLite
    {
        static readonly Regex Heading = new Regex(@"^(#{1,6})\s+(.*)$", RegexOptions.Compiled);
        static readonly Regex ListItem = new Regex(@"^(\s*)([-*+]|\d+[.)])\s+(.*)$", RegexOptions.Compiled);
        static readonly Regex Rule = new Regex(@"^(-{3,}|\*{3,}|_{3,})$", RegexOptions.Compiled);
        static readonly Regex Bold = new Regex(@"\*\*(.+?)\*\*|__(.+?)__", RegexOptions.Compiled);
        static readonly Regex Italic = new Regex(@"(?<![\*\w])\*(?!\s)(.+?)(?<!\s)\*(?!\*)", RegexOptions.Compiled);
        static readonly Regex Link = new Regex(@"\[([^\]]+)\]\(([^)\s]+)\)", RegexOptions.Compiled);

        public static void Render(VisualElement target, string markdown)
        {
            target.Clear();
            var lines = (markdown ?? "").Replace("\r\n", "\n").Split('\n');
            var para = new StringBuilder();

            void FlushParagraph()
            {
                if (para.Length == 0) return;
                target.Add(Text(Inline(para.ToString().TrimEnd()), "ad-text"));
                para.Clear();
            }

            for (int i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                var trimmed = line.TrimStart();

                if (trimmed.StartsWith("```"))
                {
                    FlushParagraph();
                    var lang = trimmed.Substring(3).Trim();
                    var code = new StringBuilder();
                    i++;
                    while (i < lines.Length && !lines[i].TrimStart().StartsWith("```"))
                    {
                        code.Append(lines[i]).Append('\n');
                        i++;
                    }
                    target.Add(CodeBlock(code.ToString().TrimEnd('\n'), lang));
                    continue;
                }

                if (trimmed.Length == 0) { FlushParagraph(); continue; }

                var h = Heading.Match(trimmed);
                if (h.Success)
                {
                    FlushParagraph();
                    target.Add(Text(Inline(h.Groups[2].Value), h.Groups[1].Length <= 2 ? "ad-h1" : "ad-h2"));
                    continue;
                }

                if (Rule.IsMatch(trimmed))
                {
                    FlushParagraph();
                    var hr = new VisualElement();
                    hr.AddToClassList("ad-hr");
                    target.Add(hr);
                    continue;
                }

                var li = ListItem.Match(line);
                if (li.Success)
                {
                    FlushParagraph();
                    int indent = li.Groups[1].Value.Replace("\t", "    ").Length / 2;
                    var marker = char.IsDigit(li.Groups[2].Value[0]) ? li.Groups[2].Value : "•";
                    var item = Text(marker + "  " + Inline(li.Groups[3].Value), "ad-li");
                    item.style.marginLeft = 6 + indent * 16;
                    target.Add(item);
                    continue;
                }

                if (trimmed.StartsWith(">"))
                {
                    FlushParagraph();
                    target.Add(Text(Inline(trimmed.TrimStart('>', ' ')), "ad-quote"));
                    continue;
                }

                para.Append(line).Append('\n');
            }
            FlushParagraph();
        }

        public static Label Text(string richText, string cssClass)
        {
            var l = new Label(richText) { enableRichText = true };
            l.AddToClassList(cssClass);
            l.selection.isSelectable = true;
            return l;
        }

        public static Label Plain(string text, string cssClass)
        {
            var l = new Label(text ?? "") { enableRichText = false };
            l.AddToClassList(cssClass);
            l.selection.isSelectable = true;
            return l;
        }

        public static VisualElement CodeBlock(string code, string lang)
        {
            var box = new VisualElement();
            box.AddToClassList("ad-codeblock");

            var header = new VisualElement();
            header.AddToClassList("ad-codeblock-header");
            var langLabel = new Label(string.IsNullOrEmpty(lang) ? "code" : lang);
            langLabel.AddToClassList("ad-code-lang");
            header.Add(langLabel);
            var lines = string.IsNullOrEmpty(code) ? 0 : code.Split('\n').Length;
            var info = new Label(lines == 1 ? "1 line" : $"{lines} lines");
            info.AddToClassList("ad-code-lang");
            info.AddToClassList("ad-grow");
            header.Add(info);
            header.Add(CopyButton(() => code, "Copy code"));
            box.Add(header);

            // Long lines scroll sideways instead of wrapping, like an editor.
            var scroll = new ScrollView(ScrollViewMode.Horizontal);
            scroll.AddToClassList("ad-code-scroll");
            scroll.horizontalScrollerVisibility = ScrollerVisibility.Auto;
            scroll.verticalScrollerVisibility = ScrollerVisibility.Hidden;

            var clipped = Clip(code, 15000);
            var rich = clipped.Length == (code ?? "").Length ? CodeHighlighter.Highlight(clipped, lang) : null;
            var label = rich != null ? Text(rich, "ad-code-hl") : Plain(clipped, "ad-code-hl");
            label.style.whiteSpace = WhiteSpace.Pre;
            scroll.Add(label);
            box.Add(scroll);
            return box;
        }

        /// <summary>A small button that copies text to the clipboard and briefly says "Copied".</summary>
        public static Button CopyButton(System.Func<string> getText, string caption = "Copy")
        {
            Button b = null;
            b = new Button(() =>
            {
                GUIUtility.systemCopyBuffer = getText() ?? "";
                b.text = "Copied";
                b.AddToClassList("ad-btn-copied");
                b.schedule.Execute(() => { b.text = caption; b.RemoveFromClassList("ad-btn-copied"); }).StartingIn(1300);
            }) { text = caption, tooltip = "Copy to clipboard" };
            b.AddToClassList("ad-btn-small");
            return b;
        }

        /// <summary>UI Toolkit text meshes have a vertex limit; keep single labels reasonable.</summary>
        public static string Clip(string s, int max)
        {
            if (string.IsNullOrEmpty(s) || s.Length <= max) return s ?? "";
            return s.Substring(0, max) + $"\n... ({s.Length - max} more characters, use Copy to get everything)";
        }

        /// <summary>Breaks "&lt;" so model text can't open rich-text tags.</summary>
        public static string Escape(string s) => (s ?? "").Replace("<", "<​");

        public static string Inline(string s)
        {
            var parts = s.Split('`');
            var sb = new StringBuilder();
            for (int i = 0; i < parts.Length; i++)
            {
                bool isCode = i % 2 == 1 && i < parts.Length - 1;
                if (isCode)
                {
                    sb.Append("<color=#E5C07B>").Append(Escape(parts[i])).Append("</color>");
                }
                else
                {
                    if (i % 2 == 1) sb.Append('`'); // unmatched backtick
                    var t = Escape(parts[i]);
                    t = Bold.Replace(t, m => "<b>" + (m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value) + "</b>");
                    t = Italic.Replace(t, "<i>$1</i>");
                    t = Link.Replace(t, "<u><color=#7FB2FF>$1</color></u>");
                    sb.Append(t);
                }
            }
            return sb.ToString();
        }
    }
}
