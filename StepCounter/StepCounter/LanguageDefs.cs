using System;
using System.Collections.Generic;
using System.Linq;

namespace StepCounter
{
    // 字句の種類。行コメント・ブロックコメント・文字列の3つだけ見分ければ、行を コード/コメント/空行 に振り分けられる
    public enum TokenKind
    {
        LineComment,
        BlockComment,
        String,
    }

    // 「ここから始まる」目印(Open)と、その終わり(Close)
    public sealed class Opener
    {
        public TokenKind Kind;
        public string Open;
        public string Close;            // 行コメントは null(行末まで)
        public char Escape;             // 文字列の中のエスケープ文字。なければ '\0'
        public bool DoubleClose;        // 文字列の中で Close を2つ重ねるとエスケープ(C# の @"" や VB など)
        public bool Multiline;          // 文字列が改行をまたげる(複数行文字列)。false なら改行で打ち切る
        public bool Nested;             // ブロックコメントが入れ子にできる(Rust・Swift・Kotlin など)
        public bool StartOnly;          // 行の最初(空白の後)にあるときだけ有効(bat の REM など)
        public bool PrecededBySpace;    // 行頭か空白・; の直後にあるときだけ有効(シェルの # など。$# を除くため)
        public bool IgnoreCase;
        public bool DocComment;         // 行頭から始まる複数行文字列を、コメント扱いにする(Python の docstring)
        public bool CheckPrevChar;      // ' の直前が英数字なら文字列の始まりではない(C++ の 1'000 など)
    }

    public sealed class LanguageDef
    {
        public string Name;
        public string[] Extensions;     // 先頭の . なし・小文字
        public List<Opener> Openers = new List<Opener>();

        public void Finish()
        {
            // 長い目印を先に調べる(""" を " より先、<# を # より先、@" を " より先に見つけるため)
            Openers = Openers.OrderByDescending(o => o.Open.Length).ToList();
        }
    }

    public static class Languages
    {
        public static readonly IReadOnlyList<LanguageDef> All = Build();

        private static readonly Dictionary<string, LanguageDef> _byExtension = All
            .SelectMany(l => l.Extensions.Select(e => new { e, l }))
            .ToDictionary(x => x.e, x => x.l, StringComparer.OrdinalIgnoreCase);

        // 拡張子(. なし・あり どちらでも可)から言語を引く。対象外なら null
        public static LanguageDef FromExtension(string extension)
        {
            if (string.IsNullOrEmpty(extension))
            {
                return null;
            }
            LanguageDef def;
            _byExtension.TryGetValue(extension.TrimStart('.'), out def);
            return def;
        }

        public static LanguageDef FromPath(string path)
        {
            return FromExtension(System.IO.Path.GetExtension(path));
        }

        // ---- 目印の作り方(短く書くための小道具) ----
        private static Opener Line(string open, bool startOnly = false, bool precededBySpace = false, bool ignoreCase = false)
        {
            return new Opener { Kind = TokenKind.LineComment, Open = open, StartOnly = startOnly, PrecededBySpace = precededBySpace, IgnoreCase = ignoreCase };
        }

        private static Opener Block(string open, string close, bool nested = false, bool startOnly = false)
        {
            return new Opener { Kind = TokenKind.BlockComment, Open = open, Close = close, Nested = nested, StartOnly = startOnly };
        }

        private static Opener Str(string open, string close = null, char escape = '\\', bool multiline = false,
            bool doubleClose = false, bool docComment = false, bool checkPrevChar = false)
        {
            return new Opener
            {
                Kind = TokenKind.String, Open = open, Close = close ?? open, Escape = escape, Multiline = multiline,
                DoubleClose = doubleClose, DocComment = docComment, CheckPrevChar = checkPrevChar,
            };
        }

        private static LanguageDef Lang(string name, string extensions, params Opener[] openers)
        {
            LanguageDef def = new LanguageDef { Name = name, Extensions = extensions.Split(' ') };
            def.Openers.AddRange(openers);
            def.Finish();
            return def;
        }

        private static List<LanguageDef> Build()
        {
            return new List<LanguageDef>
            {
                Lang("C/C++", "c h cc cpp cxx hh hpp hxx inl",
                    Line("//"), Block("/*", "*/"), Str("R\"(", ")\"", '\0', multiline: true),
                    Str("\""), Str("'", checkPrevChar: true)),
                Lang("C#", "cs",
                    Line("//"), Block("/*", "*/"), Str("@\"", "\"", '\0', multiline: true, doubleClose: true),
                    Str("\"\"\"", multiline: true), Str("\""), Str("'")),
                Lang("Python", "py pyw",
                    Line("#"), Str("\"\"\"", multiline: true, docComment: true), Str("'''", multiline: true, docComment: true),
                    Str("\""), Str("'")),
                Lang("JavaScript", "js jsx mjs cjs",
                    Line("//"), Block("/*", "*/"), Str("`", multiline: true), Str("\""), Str("'")),
                Lang("TypeScript", "ts tsx mts cts",
                    Line("//"), Block("/*", "*/"), Str("`", multiline: true), Str("\""), Str("'")),
                Lang("Java", "java",
                    Line("//"), Block("/*", "*/"), Str("\"\"\"", multiline: true), Str("\""), Str("'")),
                Lang("Kotlin", "kt kts",
                    Line("//"), Block("/*", "*/", nested: true), Str("\"\"\"", multiline: true), Str("\""), Str("'")),
                Lang("Go", "go",
                    Line("//"), Block("/*", "*/"), Str("`", escape: '\0', multiline: true), Str("\""), Str("'")),
                Lang("Rust", "rs",
                    Line("//"), Block("/*", "*/", nested: true), Str("\"", multiline: true)),
                Lang("Swift", "swift",
                    Line("//"), Block("/*", "*/", nested: true), Str("\"\"\"", multiline: true), Str("\"")),
                Lang("Dart", "dart",
                    Line("//"), Block("/*", "*/", nested: true), Str("\"\"\"", multiline: true), Str("'''", multiline: true),
                    Str("\""), Str("'")),
                Lang("Scala", "scala sc",
                    Line("//"), Block("/*", "*/", nested: true), Str("\"\"\"", multiline: true), Str("\"")),
                Lang("PHP", "php",
                    Line("//"), Line("#"), Block("/*", "*/"), Str("\"", multiline: true), Str("'", multiline: true)),
                Lang("Ruby", "rb",
                    Line("#"), Block("=begin", "=end", startOnly: true), Str("\""), Str("'")),
                Lang("シェル", "sh bash zsh",
                    Line("#", precededBySpace: true), Str("\""), Str("'", escape: '\0')),
                Lang("PowerShell", "ps1 psm1 psd1",
                    Line("#"), Block("<#", "#>"), Str("@\"", "\"@", '\0', multiline: true), Str("@'", "'@", '\0', multiline: true),
                    Str("\"", escape: '`'), Str("'", escape: '\0')),
                Lang("バッチ", "bat cmd",
                    Line("::", startOnly: true), Line("REM ", startOnly: true, ignoreCase: true),
                    Line("@REM ", startOnly: true, ignoreCase: true)),
                Lang("VB", "vb vbs bas",
                    Line("'"), Line("REM ", startOnly: true, ignoreCase: true), Str("\"", escape: '\0', doubleClose: true)),
                Lang("SQL", "sql",
                    Line("--"), Block("/*", "*/"), Str("'", escape: '\0'), Str("\"", escape: '\0')),
                Lang("Lua", "lua",
                    Block("--[[", "]]"), Line("--"), Str("[[", "]]", '\0', multiline: true), Str("\""), Str("'")),
                Lang("HTML/XML", "html htm xml xaml xsl svg csproj props targets",
                    Block("<!--", "-->")),
                Lang("CSS", "css",
                    Block("/*", "*/"), Str("\""), Str("'")),
                Lang("SCSS/Less", "scss less",
                    Line("//", precededBySpace: true), Block("/*", "*/"), Str("\""), Str("'")),
            };
        }
    }
}
