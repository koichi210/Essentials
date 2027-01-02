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
        public void 単独でもまとめるを選べばまとめた名前になる()
        {
            string f = MakeFolder("C");
            ZipResult r = _service.Compress(new[] { f }, true, "指定名", null, ZipLevel.Normal, CancellationToken.None);
            Assert.AreEqual(1, r.Succeeded);
            Assert.AreEqual(Path.Combine(_root, "指定名.zip"), r.Outputs[0]);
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
        public void 失敗の理由は日本語で出す()
        {
            string broken = Path.Combine(_root, "broken.zip");
            File.WriteAllText(broken, "zipではない");
            string locked = Path.Combine(_root, "locked.zip");
            File.WriteAllText(locked, "x");
            var logs = new System.Collections.Generic.List<string>();
            _service.Log = logs.Add;

            using (new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                _service.Extract(new[] { broken, locked, Path.Combine(_root, "none.zip") }, true, Path.Combine(_root, "dest"), CancellationToken.None);
            }

            Assert.AreEqual(3, logs.Count);
            StringAssert.EndsWith(logs[0], "壊れているか、zip・rar ではないため読めません");
            StringAssert.EndsWith(logs[1], "ほかのアプリが使っているため、読み書きできません");
            StringAssert.EndsWith(logs[2], "ファイルかフォルダが見つかりません");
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
            Assert.AreEqual("abc", ZipService.DefaultBundleName(new[] { "C:\\x\\abc", "C:\\x\\def" }), "先頭の対象の名前(存在しない=フォルダ扱い)");
            Assert.AreEqual("a_b", ZipService.SanitizeFileName("a:b"));
            Assert.AreEqual("archive", ZipService.SanitizeFileName("..."));
        }

        [TestMethod]
        public void 右クリックの設定jsonは圧縮3つと解凍2つ()
        {
            // 16個以上の選択でメニューが消えないよう、verb 方式でなく ShellMenu(シェル拡張)に、この json でメニューを出させる
            string json = System.IO.Path.Combine(AppContext.BaseDirectory, ContextMenuRegistrar.JsonName);
            Assert.IsTrue(System.IO.File.Exists(json), "ShellMenu.json が exe と同じ場所にコピーされる");
            string clsid = ContextMenuRegistrar.ReadClsid(json);
            Assert.IsNotNull(clsid);
            Assert.AreEqual(38, clsid.Length);

            var items = Newtonsoft.Json.Linq.JObject.Parse(System.IO.File.ReadAllText(json))["items"];
            Assert.AreEqual(5, items.Count());
            string[] verbs = items.Select(i => (string)i["args"]).ToArray();
            CollectionAssert.AreEqual(new[] { "compress", "compresseach", "compressbundle", "extract", "extracthere" }, verbs);
            Assert.AreEqual("ZipToolを起動", (string)items[0]["text"]);
            Assert.AreEqual("ZipToolを起動", (string)items[3]["text"]);
            Assert.IsTrue((bool)items[0]["separatorBefore"] && (bool)items[2]["separatorAfter"], "フォルダのメニューは上下に区切り線");
            Assert.AreEqual("ここに解凍", (string)items[4]["text"]);
        }

        // ---- rar(解凍・読み取り) ----

        private string Fixture(string name)
        {
            string dest = Path.Combine(_root, name);
            File.Copy(Path.Combine(AppContext.BaseDirectory, "TestData", name), dest);
            return dest;
        }

        [TestMethod]
        public void RAR5とRAR4を解凍できる()
        {
            foreach (string name in new[] { "sample5.rar", "sample4.rar" })
            {
                string rar = Fixture(name);
                string outDir = Path.Combine(_root, "out_" + name);

                ZipResult r = _service.Extract(new[] { rar }, true, outDir, CancellationToken.None);

                Assert.AreEqual(1, r.Succeeded, name);
                // 中身が「サンプル」1フォルダだけなので、二重にならない
                Assert.IsTrue(File.ReadAllText(Path.Combine(outDir, "サンプル", "a.txt")).Contains("rar test あいう"), name);
                Assert.IsTrue(File.Exists(Path.Combine(outDir, "サンプル", "sub", "b.txt")), name);
            }
        }

        [TestMethod]
        public void RARの中身を一覧できる()
        {
            using (ArchiveFile archive = ArchiveFile.Open(Fixture("sample5.rar")))
            {
                var files = archive.Items.Where(i => !i.IsDirectory).Select(i => i.Path).OrderBy(p => p).ToList();
                CollectionAssert.AreEqual(new[] { "サンプル/a.txt", "サンプル/sub/b.txt" }, files);
                Assert.AreEqual("サンプル", ArchiveFile.SingleTopFolder(archive.Items));
            }
        }

        // ---- zipの名前変更・削除 ----

        private string MakeZip(string name, params string[] entries)
        {
            string zip = Path.Combine(_root, name);
            using (ZipArchive za = ZipFile.Open(zip, ZipArchiveMode.Create))
            {
                foreach (string e in entries)
                {
                    ZipArchiveEntry entry = za.CreateEntry(e);
                    if (!e.EndsWith("/"))
                    {
                        using (var w = new StreamWriter(entry.Open())) { w.Write("中身:" + e); }
                    }
                }
            }
            return zip;
        }

        private static List<string> Paths(string zip)
        {
            using (ArchiveFile a = ArchiveFile.Open(zip))
            {
                return a.Items.Select(i => i.Path).OrderBy(p => p, StringComparer.Ordinal).ToList();
            }
        }

        [TestMethod]
        public void zipのファイル名を変えると中身はそのまま残る()
        {
            string zip = MakeZip("e.zip", "d/a.txt", "d/b.txt");

            ZipEditor.Rename(zip, "d/a.txt", "新.txt");

            CollectionAssert.AreEqual(new[] { "d/b.txt", "d/新.txt" }, Paths(zip));
            using (ArchiveFile a = ArchiveFile.Open(zip))
            using (var r = new StreamReader(a.OpenItem(a.Items.First(i => i.Path == "d/新.txt"))))
            {
                Assert.AreEqual("中身:d/a.txt", r.ReadToEnd());
            }
        }

        [TestMethod]
        public void zipのフォルダ名を変えると中身の位置も変わる()
        {
            string zip = MakeZip("e.zip", "d/", "d/a.txt", "d/s/b.txt", "other.txt");

            ZipEditor.Rename(zip, "d", "D2");

            CollectionAssert.AreEqual(new[] { "D2", "D2/a.txt", "D2/s/b.txt", "other.txt" }, Paths(zip));
        }

        [TestMethod]
        public void 同じ名前があるときの変更は断り_zipは変わらない()
        {
            string zip = MakeZip("e.zip", "a.txt", "b.txt");
            byte[] before = File.ReadAllBytes(zip);

            Assert.ThrowsException<InvalidOperationException>(() => ZipEditor.Rename(zip, "a.txt", "b.txt"));
            Assert.ThrowsException<InvalidOperationException>(() => ZipEditor.Rename(zip, "a.txt", "x/y"));

            CollectionAssert.AreEqual(before, File.ReadAllBytes(zip));
            Assert.AreEqual(1, Directory.GetFiles(_root).Length, "一時ファイルが残っていない");
        }

        [TestMethod]
        public void zipから削除できる_フォルダは中身ごと()
        {
            string zip = MakeZip("e.zip", "d/a.txt", "d/s/b.txt", "keep.txt");

            ZipEditor.Delete(zip, new[] { "d" });

            CollectionAssert.AreEqual(new[] { "keep.txt" }, Paths(zip));
        }

        [TestMethod]
        public void 名前に使えない文字は断る()
        {
            Assert.IsNotNull(ZipEditor.ValidateName(""));
            Assert.IsNotNull(ZipEditor.ValidateName("a/b"));
            Assert.IsNotNull(ZipEditor.ValidateName("a:b"));
            Assert.IsNull(ZipEditor.ValidateName("日本語 name.txt"));
        }

        [TestMethod]
        public void 同じ名前のzipになる複数の対象も_別々の名前で作る()
        {
            // 別々の場所にある同名フォルダを、同じ出力先へ個別に圧縮する(どちらも「Data.zip」になりうる)
            string a = MakeFolder("a\\Data");
            string b = MakeFolder("b\\Data");
            string outDir = Path.Combine(_root, "out");

            ZipResult r = _service.Compress(new[] { a, b }, false, null, outDir, ZipLevel.Normal, CancellationToken.None);

            Assert.AreEqual(0, r.Failed, "2つ目が「既にある」で失敗しない");
            Assert.AreEqual(2, r.Succeeded);
            CollectionAssert.AreEquivalent(
                new[] { Path.Combine(outDir, "Data.zip"), Path.Combine(outDir, "Data (2).zip") }, r.Outputs);
        }
    }
}
