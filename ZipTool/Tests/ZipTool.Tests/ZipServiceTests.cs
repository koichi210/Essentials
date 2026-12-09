using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ZipTool.Tests
{
    [TestClass]
    public class ZipServiceTests
    {
        private string _root;
        private readonly ZipService _service = new ZipService();

        [TestInitialize]
        public void SetUp()
        {
            _root = Path.Combine(Path.GetTempPath(), "ZipToolTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
        }

        [TestCleanup]
        public void TearDown()
        {
            Directory.Delete(_root, true);
        }

        private string Write(string relativePath, string content)
        {
            string path = Path.Combine(_root, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, content, new UTF8Encoding(false));
            return path;
        }

        private string MakeFolder(string name)
        {
            Write(name + "\\a.txt", "あいうえお " + name);
            Write(name + "\\sub\\b.txt", new string('x', 20000));
            Directory.CreateDirectory(Path.Combine(_root, name, "empty"));
            return Path.Combine(_root, name);
        }

        [TestMethod]
        public void 圧縮して解凍すると元と同じ中身に戻る()
        {
            string folder = MakeFolder("データ");

            ZipResult zipped = _service.Compress(new[] { folder }, false, null, null, ZipLevel.Normal, CancellationToken.None);
            Assert.AreEqual(1, zipped.Succeeded);
            Assert.AreEqual(Path.Combine(_root, "データ.zip"), zipped.Outputs[0]);

            string outDir = Path.Combine(_root, "out");
            ZipResult extracted = _service.Extract(new[] { zipped.Outputs[0] }, true, outDir, CancellationToken.None);
            Assert.AreEqual(1, extracted.Succeeded);

            // zipの中が「データ」1フォルダだけなので、二重(out\データ\データ)にならない
            string restored = Path.Combine(outDir, "データ");
            Assert.AreEqual(File.ReadAllText(Path.Combine(folder, "a.txt")), File.ReadAllText(Path.Combine(restored, "a.txt")));
            Assert.AreEqual(File.ReadAllText(Path.Combine(folder, "sub", "b.txt")), File.ReadAllText(Path.Combine(restored, "sub", "b.txt")));
            Assert.IsTrue(Directory.Exists(Path.Combine(restored, "empty")), "空フォルダも残る");
        }

        [TestMethod]
        public void 圧縮率は最大が標準以下_標準が速い以下のサイズになる()
        {
            string folder = Path.Combine(_root, "big");
            Directory.CreateDirectory(folder);
            var rnd = new Random(1);
            var sb = new StringBuilder();
            for (int i = 0; i < 40000; i++)
            {
                sb.Append("line ").Append(rnd.Next(0, 300)).Append(" abcdefg\n");
            }
            File.WriteAllText(Path.Combine(folder, "t.txt"), sb.ToString());

            long Size(ZipLevel level, string outName)
            {
                string outDir = Path.Combine(_root, outName);
                ZipResult r = _service.Compress(new[] { folder }, false, null, outDir, level, CancellationToken.None);
                return new FileInfo(r.Outputs[0]).Length;
            }

            long fast = Size(ZipLevel.Fast, "o1");
            long normal = Size(ZipLevel.Normal, "o2");
            long max = Size(ZipLevel.Max, "o3");
            Assert.IsTrue(normal <= fast, "標準(" + normal + ")は速い(" + fast + ")以下");
            Assert.IsTrue(max <= normal, "最大(" + max + ")は標準(" + normal + ")以下");
            Assert.IsTrue(max < fast, "最大は速いより小さい(3段階が実際に効いている)");
        }

        [TestMethod]
        public void 複数フォルダは個別かまとめてを選べる()
        {
            string f1 = MakeFolder("A");
            string f2 = MakeFolder("B");

            ZipResult individual = _service.Compress(new[] { f1, f2 }, false, null, null, ZipLevel.Normal, CancellationToken.None);
            Assert.AreEqual(2, individual.Succeeded);
            Assert.IsTrue(File.Exists(Path.Combine(_root, "A.zip")));
            Assert.IsTrue(File.Exists(Path.Combine(_root, "B.zip")));

            ZipResult bundled = _service.Compress(new[] { f1, f2 }, true, "まとめ", null, ZipLevel.Normal, CancellationToken.None);
            Assert.AreEqual(1, bundled.Succeeded);
            using (ZipArchive za = ZipFile.OpenRead(Path.Combine(_root, "まとめ.zip")))
            {
                var tops = za.Entries.Select(e => e.FullName.Split('/')[0]).Distinct().OrderBy(s => s).ToList();
                CollectionAssert.AreEqual(new[] { "A", "B" }, tops);
            }
        }

        [TestMethod]
        public void 既にあるzipは上書きせず連番を付ける()
        {
            string folder = MakeFolder("X");
            File.WriteAllText(Path.Combine(_root, "X.zip"), "既存");

            ZipResult r = _service.Compress(new[] { folder }, false, null, null, ZipLevel.Normal, CancellationToken.None);

            Assert.AreEqual(Path.Combine(_root, "X (2).zip"), r.Outputs[0]);
            Assert.AreEqual("既存", File.ReadAllText(Path.Combine(_root, "X.zip")));
        }

        [TestMethod]
        public void 圧縮先がフォルダの中でもzip自身は入らない()
        {
            string folder = MakeFolder("Y");
            ZipResult r = _service.Compress(new[] { folder }, false, null, folder, ZipLevel.Normal, CancellationToken.None);

            using (ZipArchive za = ZipFile.OpenRead(r.Outputs[0]))
            {
                Assert.IsFalse(za.Entries.Any(e => e.FullName.EndsWith(".zip")), "作っている最中のzipを自分に入れない");
            }
        }

        [TestMethod]
        public void 解凍先を指定しなければzipと同じ場所にzip名のフォルダができる()
        {
            string src = MakeFolder("Z");
            string zip = _service.Compress(new[] { src }, false, null, null, ZipLevel.Normal, CancellationToken.None).Outputs[0];
            Directory.Delete(src, true);
            // ルート直下にファイルがあるzip(中身が1フォルダではない)を作る
            string flat = Path.Combine(_root, "flat.zip");
            using (ZipArchive za = ZipFile.Open(flat, ZipArchiveMode.Create))
            {
                za.CreateEntryFromFile(Write("tmp\\1.txt", "one"), "1.txt");
                za.CreateEntryFromFile(Write("tmp\\2.txt", "two"), "2.txt");
            }

            ZipResult r = _service.Extract(new[] { zip, flat }, true, null, CancellationToken.None);

            Assert.AreEqual(2, r.Succeeded);
            Assert.IsTrue(File.Exists(Path.Combine(_root, "Z", "a.txt")));
            Assert.IsTrue(File.Exists(Path.Combine(_root, "flat", "1.txt")));

            // もう一度解凍しても上書きせず「 (2)」にする
            ZipResult again = _service.Extract(new[] { flat }, true, null, CancellationToken.None);
            Assert.AreEqual(Path.Combine(_root, "flat (2)"), again.Outputs[0]);
        }

        [TestMethod]
        public void 名前のフォルダを作らない設定では解凍先に直接広げる()
        {
            string flat = Path.Combine(_root, "flat.zip");
            using (ZipArchive za = ZipFile.Open(flat, ZipArchiveMode.Create))
            {
                za.CreateEntryFromFile(Write("tmp\\1.txt", "one"), "1.txt");
            }
            string outDir = Path.Combine(_root, "direct");

            _service.Extract(new[] { flat }, false, outDir, CancellationToken.None);

            Assert.IsTrue(File.Exists(Path.Combine(outDir, "1.txt")));
        }

        [TestMethod]
        public void 展開先の外を指すエントリは書き出さない()
        {
            string evil = Path.Combine(_root, "evil.zip");
            using (ZipArchive za = ZipFile.Open(evil, ZipArchiveMode.Create))
            {
                using (var w = new StreamWriter(za.CreateEntry("..\\escaped.txt").Open())) { w.Write("bad"); }
                using (var w = new StreamWriter(za.CreateEntry("ok.txt").Open())) { w.Write("good"); }
            }
            string outDir = Path.Combine(_root, "safe");
            var logs = new List<string>();
            var service = new ZipService { Log = logs.Add };

            service.Extract(new[] { evil }, false, outDir, CancellationToken.None);

            Assert.IsFalse(File.Exists(Path.Combine(_root, "escaped.txt")), "外へ書かれていない");
            Assert.IsTrue(File.Exists(Path.Combine(outDir, "ok.txt")));
            Assert.IsTrue(logs.Any(l => l.Contains("飛ばしました")));
        }

        [TestMethod]
        public void ShiftJISで日本語名が入った古いzipも文字化けせず解凍できる()
        {
            Encoding sjis = Encoding.GetEncoding(932);
            string old = Path.Combine(_root, "old.zip");
            using (ZipArchive za = ZipFile.Open(old, ZipArchiveMode.Create, sjis))
            {
                using (var w = new StreamWriter(za.CreateEntry("旧フォルダ/日本語.txt").Open())) { w.Write("hello"); }
            }
            string outDir = Path.Combine(_root, "sjis");

            _service.Extract(new[] { old }, false, outDir, CancellationToken.None);

            Assert.IsTrue(File.Exists(Path.Combine(outDir, "旧フォルダ", "日本語.txt")));
        }

        [TestMethod]
        public void 壊れたzipは失敗として数え_ほかのzipは続ける()
        {
            string broken = Path.Combine(_root, "broken.zip");
            File.WriteAllText(broken, "zipではない");
            string src = MakeFolder("OK");
            string good = _service.Compress(new[] { src }, false, null, Path.Combine(_root, "g"), ZipLevel.Normal, CancellationToken.None).Outputs[0];

            ZipResult r = _service.Extract(new[] { broken, good }, true, Path.Combine(_root, "dest"), CancellationToken.None);

            Assert.AreEqual(1, r.Failed);
            Assert.AreEqual(1, r.Succeeded);
        }

        [TestMethod]
        public void 中止すると途中のzipを残さない()
        {
            string folder = MakeFolder("C");
            var cts = new CancellationTokenSource();
            cts.Cancel();

            Assert.ThrowsException<OperationCanceledException>(() =>
                _service.Compress(new[] { folder }, false, null, null, ZipLevel.Normal, cts.Token));

            Assert.IsFalse(File.Exists(Path.Combine(_root, "C.zip")));
        }

        [TestMethod]
        public void 名前の補助関数()
        {
            Assert.AreEqual("D_drive", ZipService.ItemName("D:\\"));
            Assert.AreEqual("abc", ZipService.ItemName("C:\\x\\abc\\"));
            Assert.AreEqual("x", ZipService.DefaultBundleName(new[] { "C:\\x\\abc" }));
            Assert.AreEqual("a_b", ZipService.SanitizeFileName("a:b"));
            Assert.AreEqual("archive", ZipService.SanitizeFileName("..."));
        }

        [TestMethod]
        public void 右クリックのコマンドはパスを引用符で囲む()
        {
            Assert.AreEqual("\"C:\\Program Files\\ZipTool.exe\" compress \"%1\"",
                ContextMenuRegistrar.BuildCommand("compress", "C:\\Program Files\\ZipTool.exe"));
        }
    }
}
