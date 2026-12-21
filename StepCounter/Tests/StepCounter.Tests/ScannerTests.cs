using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StepCounter;

namespace StepCounter.Tests
{
    [TestClass]
    public class ScannerTests
    {
        [TestMethod]
        public void フォルダを歩いて_除外フォルダ_minified_バイナリ_言語外を飛ばす()
        {
            string root = Path.Combine(Path.GetTempPath(), "StepCounterTest_" + Path.GetRandomFileName());
            Directory.CreateDirectory(Path.Combine(root, "src"));
            Directory.CreateDirectory(Path.Combine(root, "node_modules"));
            try
            {
                File.WriteAllText(Path.Combine(root, "src", "a.cs"), "// c\nint a;\n\n");
                File.WriteAllText(Path.Combine(root, "src", "b.py"), "x = 1\n");
                File.WriteAllText(Path.Combine(root, "src", "a.min.js"), "var a=1;");
                File.WriteAllText(Path.Combine(root, "src", "memo.txt"), "text");
                File.WriteAllText(Path.Combine(root, "node_modules", "x.js"), "var x;");
                File.WriteAllBytes(Path.Combine(root, "src", "bin.cpp"), new byte[] { 65, 0, 66 });

                ScanOptions options = new ScanOptions();
                options.Targets.Add(root);
                foreach (LanguageDef l in Languages.All) options.LanguageNames.Add(l.Name);
                options.ExcludeFolders.Add("node_modules");

                var files = Scanner.EnumerateFiles(options);
                Assert.AreEqual(3, files.Count); // a.cs, b.py, bin.cpp
                ScanReport report = Scanner.Count(files, options, null, CancellationToken.None);
                Assert.AreEqual(1, report.SkippedBinary);
                Assert.AreEqual(2, report.Files.Count);
                FileResult cs = report.Files.Single(f => f.Language == "C#");
                Assert.AreEqual(3, cs.Lines.Total);
                Assert.AreEqual(1, cs.Lines.Comment);
                Assert.AreEqual(1, cs.Lines.Blank);

                options.Recurse = false;
                Assert.AreEqual(0, Scanner.EnumerateFiles(options).Count);
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }
    }
}
