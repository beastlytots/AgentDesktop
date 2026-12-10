using System;
using System.Collections.Generic;
using System.Text;

namespace AgentDesk.UI
{
    /// <summary>
    /// Fast, dependency-free syntax colouring for chat code blocks. Produces UI Toolkit rich text
    /// with Visual Studio "Dark+" style colours: keywords, control keywords, types, methods, strings,
    /// numbers, comments, preprocessor lines and attributes. Not a parser: a single-pass lexer with
    /// per-language keyword tables, good enough to make C#, C++, shaders, Python, JSON etc. readable.
    /// </summary>
    public static class CodeHighlighter
    {
        // VS Code "Dark+" palette.
        const string CKeyword = "#569CD6";
        const string CControl = "#C586C0";
        const string CType = "#4EC9B0";
        const string CMethod = "#DCDCAA";
        const string CString = "#CE9178";
        const string CNumber = "#B5CEA8";
        const string CComment = "#6A9955";
        const string CPreproc = "#9B9B9B";
        const string CAttr = "#9CDCFE";
        const string CPunct = "#D4D4D4";

        public const int MaxHighlightChars = 20000;

        enum Family { CLike, Python, Shell, Json, Xml, Plain }

        class Lang
        {
            public Family Family;
            public HashSet<string> Keywords = new HashSet<string>();
            public HashSet<string> Control = new HashSet<string>();
            public HashSet<string> Types = new HashSet<string>();
            public bool PascalCaseIsType;   // C#, Java, Unity APIs: Vector3, GameObject...
            public bool HashComments;       // Python, shell, PowerShell, YAML
            public bool SlashComments = true;
            public bool Preprocessor;       // #include, #if, #pragma
            public bool VerbatimStrings;    // C# @"..." and $"..."
            public bool BacktickStrings;    // JS template strings
            public bool SingleQuoteStrings = true;
            public bool CaseInsensitive;    // PowerShell, SQL
        }

        static HashSet<string> Set(string words) => new HashSet<string>(words.Split(new[] { ' ', '\n', '\r', '\t' }, StringSplitOptions.RemoveEmptyEntries));

        static readonly HashSet<string> CControlWords = Set("if else switch case default for foreach while do break continue return goto try catch finally throw yield await co_await co_return co_yield when");

        static readonly Lang CSharp = new Lang
        {
            Family = Family.CLike,
            Keywords = Set(@"abstract as base bool byte char checked class const decimal delegate double enum event explicit extern false fixed float
                implicit in int interface internal is lock long namespace new null object operator out override params private protected public
                readonly ref sbyte sealed short sizeof stackalloc static string struct this true typeof uint ulong unchecked unsafe ushort using
                virtual void volatile var dynamic async get set init value add remove partial where nameof record global not and or with required file scoped"),
            Control = CControlWords,
            PascalCaseIsType = true,
            Preprocessor = true,
            VerbatimStrings = true
        };

        static readonly Lang Cpp = new Lang
        {
            Family = Family.CLike,
            Keywords = Set(@"alignas alignof asm auto bool char char8_t char16_t char32_t class const consteval constexpr constinit const_cast
                decltype delete double dynamic_cast enum explicit export extern false float friend inline int long mutable namespace new noexcept
                nullptr operator private protected public register reinterpret_cast short signed sizeof static static_assert static_cast struct
                template this thread_local true typedef typeid typename union unsigned using virtual void volatile wchar_t override final concept
                requires int8_t int16_t int32_t int64_t uint8_t uint16_t uint32_t uint64_t size_t NULL"),
            Control = CControlWords,
            Types = Set("std string vector map unordered_map set array unique_ptr shared_ptr weak_ptr optional variant tuple pair"),
            Preprocessor = true,
            PascalCaseIsType = true
        };

        static readonly Lang Shader = new Lang
        {
            Family = Family.CLike,
            Keywords = Set(@"Shader Properties SubShader Pass Tags LOD Cull ZWrite ZTest Blend CGPROGRAM ENDCG HLSLPROGRAM ENDHLSL HLSLINCLUDE CGINCLUDE
                Fallback CustomEditor struct uniform sampler2D sampler3D samplerCUBE Texture2D SamplerState TEXTURE2D SAMPLER in out inout inline
                const static void bool int uint half float fixed true false cbuffer CBUFFER_START CBUFFER_END
                float2 float3 float4 float2x2 float3x3 float4x4 half2 half3 half4 fixed2 fixed3 fixed4 int2 int3 int4 uint2 uint3 uint4"),
            Control = Set("if else for while do break continue return discard switch case default"),
            Preprocessor = true,
            PascalCaseIsType = false
        };

        static readonly Lang JavaLike = new Lang
        {
            Family = Family.CLike,
            Keywords = Set(@"abstract assert boolean byte char class const double enum extends final float implements import instanceof int
                interface long native new null package private protected public short static strictfp super synchronized this throws transient
                void volatile true false var let function typeof instanceof delete in of export from as async extends constructor
                interface type enum declare readonly keyof namespace module undefined fun val object data sealed open override"),
            Control = CControlWords,
            PascalCaseIsType = true,
            BacktickStrings = true
        };

        static readonly Lang Python = new Lang
        {
            Family = Family.CLike,
            Keywords = Set(@"and as assert class def del from global import in is lambda nonlocal not or pass None True False self async print len range
                int str float bool list dict tuple set"),
            Control = Set("if elif else for while break continue return try except finally raise with yield await match case"),
            HashComments = true,
            SlashComments = false,
            PascalCaseIsType = true
        };

        static readonly Lang ShellLang = new Lang
        {
            Family = Family.CLike,
            Keywords = Set(@"echo cd ls cat export set unset local function source exit sudo git npm dotnet python pip curl mkdir rm cp mv
                param begin process end filter Write-Host Write-Output Get-ChildItem Set-Location New-Item Remove-Item Get-Content Set-Content
                Invoke-WebRequest Start-Process"),
            Control = Set("if then else elif fi for in do done while until case esac return break continue foreach switch try catch finally throw"),
            HashComments = true,
            SlashComments = false,
            CaseInsensitive = true
        };

        static readonly Lang JsonLang = new Lang { Family = Family.Json, Keywords = Set("true false null"), SlashComments = true };
        static readonly Lang XmlLang = new Lang { Family = Family.Xml };
        static readonly Lang PlainLang = new Lang { Family = Family.Plain };

        static Lang Resolve(string lang, string code)
        {
            switch ((lang ?? "").Trim().ToLowerInvariant())
            {
                case "cs": case "c#": case "csharp": case "unity": return CSharp;
                case "c": case "h": case "cpp": case "c++": case "cc": case "cxx": case "hpp": case "objc": return Cpp;
                case "hlsl": case "glsl": case "shader": case "shaderlab": case "cg": case "compute": return Shader;
                case "java": case "js": case "javascript": case "ts": case "typescript": case "jsx": case "tsx": case "kotlin": case "kt": case "swift": case "go": case "rust": case "rs": case "dart": return JavaLike;
                case "py": case "python": return Python;
                case "sh": case "bash": case "shell": case "zsh": case "powershell": case "ps1": case "ps": case "pwsh": case "cmd": case "bat": case "console": return ShellLang;
                case "json": case "jsonc": case "json5": return JsonLang;
                case "xml": case "html": case "uxml": case "xaml": case "csproj": case "svg": return XmlLang;
                case "text": case "txt": case "plain": case "log": case "output": return PlainLang;
                case "": return Guess(code);
                default: return CSharp; // a reasonable default for a Unity tool
            }
        }

        static Lang Guess(string code)
        {
            var t = (code ?? "").TrimStart();
            if (t.StartsWith("{") || t.StartsWith("[")) return JsonLang;
            if (t.StartsWith("<")) return XmlLang;
            if (t.Contains("#include") || t.Contains("std::")) return Cpp;
            if (t.Contains("def ") && t.Contains(":") && !t.Contains(";")) return Python;
            if (t.Contains(";") || t.Contains("{")) return CSharp;
            return PlainLang;
        }

        /// <summary>Returns rich text for a code block. Returns null when the code is too long to colour.</summary>
        public static string Highlight(string code, string lang)
        {
            code ??= "";
            if (code.Length > MaxHighlightChars) return null;
            var l = Resolve(lang, code);
            switch (l.Family)
            {
                case Family.Plain: return Esc(code);
                case Family.Xml: return HighlightXml(code);
                default: return HighlightCLike(code, l);
            }
        }

        // ------------------------------------------------------------------ C-like lexer

        static string HighlightCLike(string s, Lang l)
        {
            var sb = new StringBuilder(s.Length * 2);
            int i = 0, n = s.Length;
            bool lineStart = true;

            while (i < n)
            {
                char c = s[i];

                if (c == '\n') { sb.Append('\n'); i++; lineStart = true; continue; }
                if (c == ' ' || c == '\t' || c == '\r') { sb.Append(c); i++; continue; }

                // Preprocessor directive (rest of line).
                if (l.Preprocessor && lineStart && c == '#')
                {
                    int end = LineEnd(s, i);
                    Color(sb, s.Substring(i, end - i), CPreproc);
                    i = end; continue;
                }
                lineStart = false;

                // Comments.
                if (l.SlashComments && c == '/' && i + 1 < n && s[i + 1] == '/')
                {
                    int end = LineEnd(s, i);
                    Color(sb, s.Substring(i, end - i), CComment);
                    i = end; continue;
                }
                if (l.SlashComments && c == '/' && i + 1 < n && s[i + 1] == '*')
                {
                    int end = s.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    end = end < 0 ? n : end + 2;
                    ColorMultiline(sb, s.Substring(i, end - i), CComment);
                    i = end; continue;
                }
                if (l.HashComments && c == '#')
                {
                    int end = LineEnd(s, i);
                    Color(sb, s.Substring(i, end - i), CComment);
                    i = end; continue;
                }
                if (l.HashComments && c == '<' && i + 1 < n && s[i + 1] == '#') // PowerShell block comment
                {
                    int end = s.IndexOf("#>", i + 2, StringComparison.Ordinal);
                    end = end < 0 ? n : end + 2;
                    ColorMultiline(sb, s.Substring(i, end - i), CComment);
                    i = end; continue;
                }

                // Strings.
                if (l.Family == Family.CLike && l == Python && (c == '"' || c == '\'') && i + 2 < n && s[i + 1] == c && s[i + 2] == c)
                {
                    var q3 = new string(c, 3);
                    int end = s.IndexOf(q3, i + 3, StringComparison.Ordinal);
                    end = end < 0 ? n : end + 3;
                    ColorMultiline(sb, s.Substring(i, end - i), CString);
                    i = end; continue;
                }
                if (l.VerbatimStrings && (c == '@' || c == '$') && i + 1 < n)
                {
                    // @"..", $"..", $@"..", @$".." and raw """...""".
                    int j = i;
                    bool verbatim = false;
                    while (j < n && j < i + 2 && (s[j] == '@' || s[j] == '$')) { if (s[j] == '@') verbatim = true; j++; }
                    if (j < n && s[j] == '"')
                    {
                        int end = verbatim ? VerbatimEnd(s, j) : StringEnd(s, j, '"');
                        ColorMultiline(sb, s.Substring(i, end - i), CString);
                        i = end; continue;
                    }
                }
                if (c == '"' && l.VerbatimStrings && i + 2 < n && s[i + 1] == '"' && s[i + 2] == '"')
                {
                    int end = s.IndexOf("\"\"\"", i + 3, StringComparison.Ordinal);
                    end = end < 0 ? n : end + 3;
                    ColorMultiline(sb, s.Substring(i, end - i), CString);
                    i = end; continue;
                }
                if (c == '"' || (c == '\'' && l.SingleQuoteStrings) || (c == '`' && l.BacktickStrings))
                {
                    int end = c == '`' ? Math.Max(i + 1, IndexOrEnd(s, '`', i + 1) + 1) : StringEnd(s, i, c);
                    bool isKey = l.Family == Family.Json && NextNonSpace(s, end) == ':';
                    ColorMultiline(sb, s.Substring(i, end - i), isKey ? CAttr : CString);
                    i = end; continue;
                }

                // Numbers.
                if (char.IsDigit(c) || (c == '.' && i + 1 < n && char.IsDigit(s[i + 1])))
                {
                    int j = i;
                    if (c == '0' && j + 1 < n && (s[j + 1] == 'x' || s[j + 1] == 'X' || s[j + 1] == 'b' || s[j + 1] == 'B')) j += 2;
                    while (j < n && (char.IsLetterOrDigit(s[j]) || s[j] == '.' || s[j] == '_' ||
                                     ((s[j] == '+' || s[j] == '-') && (s[j - 1] == 'e' || s[j - 1] == 'E') && !IsHex(s, i))))
                    {
                        if (s[j] == '.' && j + 1 < n && !char.IsDigit(s[j + 1])) break;
                        j++;
                    }
                    Color(sb, s.Substring(i, j - i), CNumber);
                    i = j; continue;
                }

                // Identifiers / keywords.
                if (char.IsLetter(c) || c == '_' || (c == '-' && l == ShellLang && i + 1 < n && char.IsLetter(s[i + 1]) && (i == 0 || !char.IsLetterOrDigit(s[i - 1]))))
                {
                    int j = i + 1;
                    while (j < n && (char.IsLetterOrDigit(s[j]) || s[j] == '_' || (l == ShellLang && s[j] == '-'))) j++;
                    var word = s.Substring(i, j - i);
                    var key = l.CaseInsensitive ? word.ToLowerInvariant() : word;
                    string color = null;

                    if (l.Family == Family.Json)
                    {
                        if (l.Keywords.Contains(word)) color = CKeyword;
                    }
                    else if (l.Control.Contains(key) || (l.CaseInsensitive && ContainsIgnoreCase(l.Control, word))) color = CControl;
                    else if (l.Keywords.Contains(key) || (l.CaseInsensitive && ContainsIgnoreCase(l.Keywords, word))) color = CKeyword;
                    else if (l.Types.Contains(word)) color = CType;
                    else if (NextNonSpace(s, j) == '(') color = CMethod;
                    else if (l.PascalCaseIsType && char.IsUpper(word[0]) && word.Length > 1 && HasLower(word) && PrevNonSpace(s, i) != '.') color = CType;
                    else if (l.PascalCaseIsType && char.IsUpper(word[0]) && HasLower(word) && PrevNonSpace(s, i) == '.' && IsGenericOrDecl(s, j)) color = CType;

                    if (color != null) Color(sb, word, color);
                    else sb.Append(Esc(word));
                    i = j; continue;
                }

                // C# attributes: [SerializeField], [Header("x")] at line start.
                if (c == '[' && l == CSharp && IsLineStartBefore(s, i))
                {
                    int j = i + 1;
                    while (j < n && (char.IsLetterOrDigit(s[j]) || s[j] == '_' || s[j] == '.')) j++;
                    if (j > i + 1 && j < n && (s[j] == ']' || s[j] == '(' || s[j] == ','))
                    {
                        sb.Append(Esc("["));
                        Color(sb, s.Substring(i + 1, j - i - 1), CType);
                        i = j; continue;
                    }
                }

                sb.Append(Esc(c.ToString()));
                i++;
            }
            return sb.ToString();
        }

        // ------------------------------------------------------------------ XML / HTML / UXML

        static string HighlightXml(string s)
        {
            var sb = new StringBuilder(s.Length * 2);
            int i = 0, n = s.Length;
            while (i < n)
            {
                if (s[i] == '<' && i + 3 < n && s.Substring(i, 4) == "<!--")
                {
                    int end = s.IndexOf("-->", i + 4, StringComparison.Ordinal);
                    end = end < 0 ? n : end + 3;
                    ColorMultiline(sb, s.Substring(i, end - i), CComment);
                    i = end; continue;
                }
                if (s[i] == '<')
                {
                    int end = s.IndexOf('>', i);
                    end = end < 0 ? n : end + 1;
                    var tag = s.Substring(i, end - i);
                    int j = 1;
                    while (j < tag.Length && (tag[j] == '/' || tag[j] == '?' || tag[j] == '!')) j++;
                    int nameEnd = j;
                    while (nameEnd < tag.Length && !char.IsWhiteSpace(tag[nameEnd]) && tag[nameEnd] != '>' && tag[nameEnd] != '/') nameEnd++;
                    Color(sb, tag.Substring(0, j), CPreproc);
                    Color(sb, tag.Substring(j, nameEnd - j), CKeyword);
                    // attributes
                    int k = nameEnd;
                    while (k < tag.Length)
                    {
                        char ch = tag[k];
                        if (ch == '"' || ch == '\'')
                        {
                            int e = tag.IndexOf(ch, k + 1);
                            e = e < 0 ? tag.Length : e + 1;
                            ColorMultiline(sb, tag.Substring(k, e - k), CString);
                            k = e;
                        }
                        else if (char.IsLetter(ch))
                        {
                            int e = k;
                            while (e < tag.Length && (char.IsLetterOrDigit(tag[e]) || tag[e] == '-' || tag[e] == ':' || tag[e] == '_')) e++;
                            Color(sb, tag.Substring(k, e - k), CAttr);
                            k = e;
                        }
                        else if (ch == '>' || ch == '/' || ch == '?')
                        {
                            Color(sb, ch.ToString(), CPreproc);
                            k++;
                        }
                        else
                        {
                            sb.Append(Esc(ch.ToString()));
                            k++;
                        }
                    }
                    i = end; continue;
                }
                int next = s.IndexOf('<', i);
                if (next < 0) next = n;
                sb.Append(Esc(s.Substring(i, next - i)));
                i = next;
            }
            return sb.ToString();
        }

        // ------------------------------------------------------------------ helpers

        /// <summary>
        /// Makes text safe for rich text. "&lt;" is the only character that can open a tag; wrapping it in
        /// noparse keeps it literal (and copy/paste from the label gives back the real character).
        /// </summary>
        public static string Esc(string s)
        {
            if (string.IsNullOrEmpty(s) || s.IndexOf('<') < 0) return s ?? "";
            return s.Replace("<", "<noparse><</noparse>");
        }

        static void Color(StringBuilder sb, string text, string color)
        {
            if (text.Length == 0) return;
            sb.Append("<color=").Append(color).Append('>').Append(Esc(text)).Append("</color>");
        }

        /// <summary>Colours each line separately so a tag never spans a newline (keeps wrapping/selection stable).</summary>
        static void ColorMultiline(StringBuilder sb, string text, string color)
        {
            var lines = text.Split('\n');
            for (int k = 0; k < lines.Length; k++)
            {
                if (k > 0) sb.Append('\n');
                Color(sb, lines[k], color);
            }
        }

        static int LineEnd(string s, int from)
        {
            int e = s.IndexOf('\n', from);
            return e < 0 ? s.Length : e;
        }

        static int IndexOrEnd(string s, char c, int from)
        {
            int e = s.IndexOf(c, from);
            return e < 0 ? s.Length - 1 : e;
        }

        /// <summary>End index (exclusive) of a quoted string with backslash escapes; stops at end of line.</summary>
        static int StringEnd(string s, int start, char quote)
        {
            int j = start + 1;
            while (j < s.Length)
            {
                if (s[j] == '\\') { j += 2; continue; }
                if (s[j] == quote) return j + 1;
                if (s[j] == '\n') return j;
                j++;
            }
            return s.Length;
        }

        /// <summary>C# verbatim string: "" is an escaped quote, may span lines.</summary>
        static int VerbatimEnd(string s, int quotePos)
        {
            int j = quotePos + 1;
            while (j < s.Length)
            {
                if (s[j] == '"')
                {
                    if (j + 1 < s.Length && s[j + 1] == '"') { j += 2; continue; }
                    return j + 1;
                }
                j++;
            }
            return s.Length;
        }

        static char NextNonSpace(string s, int from)
        {
            for (int j = from; j < s.Length; j++)
                if (s[j] != ' ' && s[j] != '\t') return s[j];
            return '\0';
        }

        static char PrevNonSpace(string s, int before)
        {
            for (int j = before - 1; j >= 0; j--)
                if (s[j] != ' ' && s[j] != '\t') return s[j];
            return '\0';
        }

        static bool IsLineStartBefore(string s, int i)
        {
            for (int j = i - 1; j >= 0; j--)
            {
                if (s[j] == '\n') return true;
                if (s[j] != ' ' && s[j] != '\t') return false;
            }
            return true;
        }

        /// <summary>After "Foo.Bar": treat Bar as a type when followed by a generic, identifier or "[]".</summary>
        static bool IsGenericOrDecl(string s, int after)
        {
            var c = NextNonSpace(s, after);
            return c == '<' || c == '[';
        }

        static bool HasLower(string w)
        {
            foreach (var ch in w) if (char.IsLower(ch)) return true;
            return false;
        }

        static bool IsHex(string s, int start) => start + 1 < s.Length && s[start] == '0' && (s[start + 1] == 'x' || s[start + 1] == 'X');

        static bool ContainsIgnoreCase(HashSet<string> set, string word)
        {
            foreach (var w in set) if (string.Equals(w, word, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
    }
}
