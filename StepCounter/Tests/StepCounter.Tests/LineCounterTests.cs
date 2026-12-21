using Microsoft.VisualStudio.TestTools.UnitTesting;
using StepCounter;

namespace StepCounter.Tests
{
    [TestClass]
    public class LineCounterTests
    {
        private static LineCount Count(string ext, string text)
        {
            return LineCounter.Count(text, Languages.FromExtension(ext));
        }

        private static void Check(LineCount c, int total, int code, int comment, int blank)
        {
            Assert.AreEqual(total, c.Total, "全行");
            Assert.AreEqual(code, c.Code, "コード");
            Assert.AreEqual(comment, c.Comment, "コメント");
            Assert.AreEqual(blank, c.Blank, "空行");
        }

        [TestMethod]
        public void 空ファイルは0行()
        {
            Check(Count("cs", ""), 0, 0, 0, 0);
        }

        [TestMethod]
        public void 最後の改行の有無で行数は変わらない()
        {
            Check(Count("cs", "int a;\nint b;\n"), 2, 2, 0, 0);
            Check(Count("cs", "int a;\nint b;"), 2, 2, 0, 0);
            Check(Count("cs", "int a;\r\n\r\nint b;\r\n"), 3, 2, 0, 1);
            Check(Count("cs", "a\rb\r"), 2, 2, 0, 0);
        }

        [TestMethod]
        public void 行コメントとブロックコメントと空行を分ける()
        {
            string src = "// 先頭\nint a; // 行末\n\n/* ひとつ */\n/*\n 複数\n\n行 */\nint b; /* 前後 */ int c;\n";
            // 行: 1コメント 2コード 3空行 4コメント 5コメント 6コメント 7空行(中身が空白だけ) 8コメント 9コード
            Check(Count("cs", src), 9, 2, 5, 2);
        }

        [TestMethod]
        public void ブロックコメントの後ろのコードはコード行()
        {
            Check(Count("cpp", "/* x */ int a;\nint b; /* y\n z */\n"), 3, 2, 1, 0);
        }

        [TestMethod]
        public void 文字列の中のコメント記号はコメントにしない()
        {
            string src = "string s = \"http://x /* y */\";\nchar c = '\"'; // ほんもの\n";
            Check(Count("cs", src), 2, 2, 0, 0);
        }

        [TestMethod]
        public void CSharpの逐語的文字列は複数行でも1つの文字列()
        {
            string src = "var s = @\"a // b\n\"\"/* c\n\";\n// コメント\n";
            Check(Count("cs", src), 4, 3, 1, 0);
        }

        [TestMethod]
        public void Cppの数字区切りはコメントや文字列を壊さない()
        {
            Check(Count("cpp", "int a = 1'000'000; // x\nint b;\n"), 2, 2, 0, 0);
        }

        [TestMethod]
        public void Cppの生文字列()
        {
            Check(Count("cpp", "auto s = R\"(// not\n/* not )\";\n// yes\n"), 3, 2, 1, 0);
        }

        [TestMethod]
        public void Pythonのdocstringはコメント_代入した三連引用符はコード()
        {
            string src = "\"\"\"モジュール\n説明\n\"\"\"\nx = \"\"\"abc\n# not comment\n\"\"\"\n# 本物\ny = 1  # 行末\n";
            Check(Count("py", src), 8, 4, 4, 0);
        }

        [TestMethod]
        public void Pythonのシャープは文字列の中ならコード()
        {
            Check(Count("py", "s = '#x'\n"), 1, 1, 0, 0);
        }

        [TestMethod]
        public void JavaScriptのテンプレートリテラルは複数行()
        {
            Check(Count("js", "const t = `a\n// b\n`;\n// c\n"), 4, 3, 1, 0);
        }

        [TestMethod]
        public void TypeScriptも同じ数え方()
        {
            Check(Count("ts", "// a\nconst x: number = 1; /* b */\n\n"), 3, 1, 1, 1);
        }

        [TestMethod]
        public void Rustは入れ子のブロックコメント()
        {
            Check(Count("rs", "/* a /* b */ c */\nfn main() {}\n"), 2, 1, 1, 0);
        }

        [TestMethod]
        public void シェルのドルシャープはコメントではない()
        {
            Check(Count("sh", "echo $#\n# c\necho x # d\n"), 3, 2, 1, 0);
        }

        [TestMethod]
        public void バッチのREMとコロン2つ()
        {
            Check(Count("bat", "@echo off\nREM c\nrem d\n:: e\necho REM x\n"), 5, 2, 3, 0);
        }

        [TestMethod]
        public void HTMLのコメント()
        {
            Check(Count("html", "<!-- a -->\n<div>\n<!--\nb\n-->\n</div>\n"), 6, 2, 4, 0);
        }

        [TestMethod]
        public void 行末が円記号でも改行で文字列は打ち切る()
        {
            // 閉じていない ' が次の行にあふれない
            Check(Count("cs", "char c = 'a;\n// x\n"), 2, 1, 1, 0);
        }

        [TestMethod]
        public void 拡張子から言語を引ける()
        {
            Assert.AreEqual("C/C++", Languages.FromExtension(".hpp").Name);
            Assert.AreEqual("TypeScript", Languages.FromPath(@"C:\a\b.TSX").Name);
            Assert.IsNull(Languages.FromExtension("txt"));
        }
    }
}
