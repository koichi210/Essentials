using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using ImageMagick;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace EpubImageConverter.Tests
{
    [TestClass]
    public class ImageEpubConverterTests
    {
        private string _root;

        [TestInitialize]
        public void Setup()
        {
            _root = Path.Combine(Path.GetTempPath(), "EpubImageConverterTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
            // テストではごみ箱を使わずに消す
            ImageEpubConverter.RemoveOldOutput = File.Delete;
        }

        [TestCleanup]
        public void Cleanup()
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, true);
            }
        }

        // *******************************************************************************
        // テスト用の画像と本(画像は単色の四角)

        private static byte[] MakeImage(int width, int height, string color, MagickFormat format)
        {
            using (var image = new MagickImage(new MagickColor(color), (uint)width, (uint)height))
            {
                return image.ToByteArray(format);
            }
        }

        private string NewFolder(string name, params Tuple<string, byte[]>[] files)
        {
            string folder = Path.Combine(_root, name);
            Directory.CreateDirectory(folder);
            foreach (Tuple<string, byte[]> file in files)
            {
                File.WriteAllBytes(Path.Combine(folder, file.Item1), file.Item2);
            }
            return folder;
        }

        private static Tuple<string, byte[]> Png(string name, int width, int height, string color = "red")
        {
            return Tuple.Create(name, MakeImage(width, height, color, MagickFormat.Png));
        }

        private static Tuple<string, byte[]> Jpeg(string name, int width, int height, string color = "blue")
        {
            return Tuple.Create(name, MakeImage(width, height, color, MagickFormat.Jpeg));
        }

        private string NewImageZip(string name, params Tuple<string, byte[]>[] files)
        {
            string path = Path.Combine(_root, name);
            using (ZipArchive zip = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                foreach (Tuple<string, byte[]> file in files)
                {
                    using (Stream stream = zip.CreateEntry(file.Item1).Open())
                    {
                        stream.Write(file.Item2, 0, file.Item2.Length);
                    }
                }
            }
            return path;
        }

        private ImageBookJob FolderJob(string folder, string outputFolder = null)
        {
            outputFolder = outputFolder ?? Path.Combine(_root, "out");
            Directory.CreateDirectory(outputFolder);
            return new ImageBookJob
            {
                SourcePath = folder,
                IsArchive = false,
                OutputPath = ImageEpubConverter.GetEpubPath(outputFolder, folder, false),
            };
        }

        private static byte[] ReadEntry(ZipArchive zip, string name)
        {
            ZipArchiveEntry entry = zip.GetEntry(name);
            Assert.IsNotNull(entry, name + " が入っていません");
            using (Stream stream = entry.Open())
            using (var buffer = new MemoryStream())
            {
                stream.CopyTo(buffer);
                return buffer.ToArray();
            }
        }

        private static XDocument ReadXml(ZipArchive zip, string name)
        {
            using (Stream stream = zip.GetEntry(name).Open())
            {
                return XDocument.Load(stream);
            }
        }

        // 圧縮方式を調べる(0 = 無圧縮)。zipのローカルヘッダの先頭から読む
        private static int GetMethodOfFirstEntry(string path, out string firstName)
        {
            byte[] bytes = File.ReadAllBytes(path);
            Assert.AreEqual(0x04034b50u, BitConverter.ToUInt32(bytes, 0), "zipの先頭がファイルヘッダではありません");
            int method = BitConverter.ToUInt16(bytes, 8);
            int nameLength = BitConverter.ToUInt16(bytes, 26);
            firstName = Encoding.ASCII.GetString(bytes, 30, nameLength);
            return method;
        }

        // *******************************************************************************
        // 並び順

        [TestMethod]
        public void NaturalComparer_数字は数の大きさで比べる()
        {
            var names = new List<string> { "10.png", "2.png", "1.png", "02.png", "a10.png", "a9.png", "B1.png" };
            names.Sort(NaturalComparer.Instance);
            CollectionAssert.AreEqual(new[] { "1.png", "02.png", "2.png", "10.png", "a9.png", "a10.png", "B1.png" }, names);
        }

        [TestMethod]
        public void NaturalComparer_同じ数なら元の文字列で順番が決まる()
        {
            Assert.AreNotEqual(0, NaturalComparer.Instance.Compare("001.png", "1.png"));
            Assert.AreEqual(-Math.Sign(NaturalComparer.Instance.Compare("001.png", "1.png")), Math.Sign(NaturalComparer.Instance.Compare("1.png", "001.png")));
            Assert.AreEqual(0, NaturalComparer.Instance.Compare("a.png", "A.png".ToLowerInvariant()));
        }

        // *******************************************************************************
        // 変換元の集め方

        [TestMethod]
        public void PlanJobs_画像の入ったフォルダが1冊_サブフォルダも拾う()
        {
            string root = NewFolder("本棚");
            string a = NewFolder(@"本棚\本A", Png("1.png", 10, 10));
            string b = NewFolder(@"本棚\本B", Jpeg("1.jpg", 10, 10));
            NewFolder(@"本棚\文字だけ", Tuple.Create("memo.txt", new byte[] { 1 }));
            string deep = NewFolder(@"本棚\本B\おまけ", Png("1.png", 10, 10));
            string zip = NewImageZip(@"本棚\本C.zip", Png("1.png", 10, 10));
            File.WriteAllBytes(Path.Combine(_root, @"本棚\本D.cbz"), File.ReadAllBytes(zip));

            var failures = new List<string>();
            List<ImageBookJob> jobs = ImageEpubConverter.PlanJobs(new[] { root }, true, Path.Combine(_root, "out"), failures, null, CancellationToken.None);

            CollectionAssert.AreEquivalent(new[] { a, b, deep, zip, Path.Combine(_root, @"本棚\本D.cbz") }, jobs.Select(j => j.SourcePath).ToArray());
            Assert.AreEqual(0, failures.Count);
            Assert.IsTrue(jobs.Single(j => j.SourcePath == zip).IsArchive);
            Assert.IsFalse(jobs.Single(j => j.SourcePath == a).IsArchive);
            Assert.AreEqual(Path.Combine(_root, @"out\本A.epub"), jobs.Single(j => j.SourcePath == a).OutputPath);
            Assert.AreEqual(Path.Combine(_root, @"out\本C.epub"), jobs.Single(j => j.SourcePath == zip).OutputPath);
        }

        [TestMethod]
        public void PlanJobs_サブフォルダを含めないときは直下だけ()
        {
            string root = NewFolder("本棚", Png("1.png", 10, 10));
            NewFolder(@"本棚\本A", Png("1.png", 10, 10));

            List<ImageBookJob> jobs = ImageEpubConverter.PlanJobs(new[] { root }, false, Path.Combine(_root, "out"), new List<string>(), null, CancellationToken.None);

            Assert.AreEqual(1, jobs.Count);
            Assert.AreEqual(root, jobs[0].SourcePath);
        }

        [TestMethod]
        public void PlanJobs_画像ファイルを指定するとそのフォルダが1冊_同じものは1回だけ()
        {
            string folder = NewFolder("本A", Png("1.png", 10, 10), Png("2.png", 10, 10));

            List<ImageBookJob> jobs = ImageEpubConverter.PlanJobs(
                new[] { Path.Combine(folder, "1.png"), Path.Combine(folder, "2.png"), folder },
                true, Path.Combine(_root, "out"), new List<string>(), null, CancellationToken.None);

            Assert.AreEqual(1, jobs.Count);
            Assert.AreEqual(folder, jobs[0].SourcePath);
        }

        [TestMethod]
        public void PlanJobs_出力先のEPUB名が重なるものは後の方を変換しない()
        {
            string a = NewFolder(@"棚1\本", Png("1.png", 10, 10));
            string b = NewFolder(@"棚2\本", Png("1.png", 10, 10));

            List<ImageBookJob> jobs = ImageEpubConverter.PlanJobs(new[] { a, b }, true, Path.Combine(_root, "out"), new List<string>(), null, CancellationToken.None);

            Assert.AreEqual(2, jobs.Count);
            Assert.IsNull(jobs[0].Conflict);
            Assert.IsNotNull(jobs[1].Conflict);
        }

        [TestMethod]
        public void PlanJobs_無いパスは失敗に積んで続ける()
        {
            var failures = new List<string>();
            List<ImageBookJob> jobs = ImageEpubConverter.PlanJobs(new[] { Path.Combine(_root, "ない") }, true, Path.Combine(_root, "out"), failures, null, CancellationToken.None);

            Assert.AreEqual(0, jobs.Count);
            Assert.AreEqual(1, failures.Count);
        }

        [TestMethod]
        public void GetBookName_ドライブ直下はimages()
        {
            Assert.AreEqual("images", ImageEpubConverter.GetBookName(@"D:\", false));
            Assert.AreEqual("本", ImageEpubConverter.GetBookName(@"D:\棚\本\", false));
            Assert.AreEqual("本", ImageEpubConverter.GetBookName(@"D:\棚\本.cbz", true));
        }

        // *******************************************************************************
        // EPUBの中身

        [TestMethod]
        public async Task 変換_フォルダの画像がページ順にEPUBになる()
        {
            string folder = NewFolder("テストの本",
                Png("10.png", 300, 400, "green"), Png("2.png", 100, 200, "red"), Jpeg("1.jpg", 120, 160, "blue"));
            ImageBookJob job = FolderJob(folder);
            var progress = new List<int>();

            BookOutcome outcome = await ImageEpubConverter.ConvertBookAsync(job, false, true, (done, count) => progress.Add(done * 10 + count), CancellationToken.None);

            Assert.AreEqual(BookOutcome.Converted, outcome);
            Assert.IsTrue(File.Exists(job.OutputPath));
            Assert.IsFalse(File.Exists(job.OutputPath + ImageEpubConverter.PartSuffix), "書きかけは残らない");
            CollectionAssert.AreEqual(new[] { 13, 23, 33 }, progress);

            using (ZipArchive zip = ZipFile.OpenRead(job.OutputPath))
            {
                // 1.jpg → 2.png → 10.png の順で、画像は作り直さずそのまま入っている
                CollectionAssert.AreEqual(File.ReadAllBytes(Path.Combine(folder, "1.jpg")), ReadEntry(zip, "OEBPS/images/i0001.jpg"));
                CollectionAssert.AreEqual(File.ReadAllBytes(Path.Combine(folder, "2.png")), ReadEntry(zip, "OEBPS/images/i0002.png"));
                CollectionAssert.AreEqual(File.ReadAllBytes(Path.Combine(folder, "10.png")), ReadEntry(zip, "OEBPS/images/i0003.png"));

                // どのXMLも読める
                foreach (string name in new[] { "META-INF/container.xml", "OEBPS/content.opf", "OEBPS/nav.xhtml", "OEBPS/toc.ncx", "OEBPS/p0001.xhtml", "OEBPS/p0003.xhtml" })
                {
                    Assert.IsNotNull(ReadXml(zip, name), name);
                }

                string page2 = Encoding.UTF8.GetString(ReadEntry(zip, "OEBPS/p0002.xhtml"));
                StringAssert.Contains(page2, "width=100, height=200");
                StringAssert.Contains(page2, "images/i0002.png");

                XDocument opf = ReadXml(zip, "OEBPS/content.opf");
                XNamespace ns = "http://www.idpf.org/2007/opf";
                Assert.AreEqual("rtl", (string)opf.Root.Element(ns + "spine").Attribute("page-progression-direction"));
                CollectionAssert.AreEqual(new[] { "p0001", "p0002", "p0003" },
                    opf.Root.Element(ns + "spine").Elements(ns + "itemref").Select(e => (string)e.Attribute("idref")).ToArray());
                Assert.IsTrue(opf.Root.Element(ns + "metadata").Elements(ns + "meta")
                    .Any(m => (string)m.Attribute("property") == "rendition:layout" && m.Value == "pre-paginated"), "固定レイアウトの印");
                // 表紙は1ページ目の画像
                XElement cover = opf.Root.Element(ns + "manifest").Elements(ns + "item").Single(e => ((string)e.Attribute("properties") ?? "").Contains("cover-image"));
                Assert.AreEqual("images/i0001.jpg", (string)cover.Attribute("href"));
                Assert.AreEqual("image/jpeg", (string)cover.Attribute("media-type"));
                // マニフェストに載っているファイルは、すべてzipの中にある
                foreach (XElement item in opf.Root.Element(ns + "manifest").Elements(ns + "item"))
                {
                    Assert.IsNotNull(zip.GetEntry("OEBPS/" + (string)item.Attribute("href")), (string)item.Attribute("href"));
                }
                Assert.AreEqual("テストの本", opf.Root.Descendants().First(e => e.Name.LocalName == "title").Value);
            }
        }

        [TestMethod]
        public async Task 変換_左から右を選ぶとltrになる()
        {
            ImageBookJob job = FolderJob(NewFolder("本", Png("1.png", 10, 10)));

            await ImageEpubConverter.ConvertBookAsync(job, false, false, null, CancellationToken.None);

            using (ZipArchive zip = ZipFile.OpenRead(job.OutputPath))
            {
                StringAssert.Contains(Encoding.UTF8.GetString(ReadEntry(zip, "OEBPS/content.opf")), "page-progression-direction=\"ltr\"");
            }
        }

        [TestMethod]
        public async Task 変換_mimetypeは先頭で無圧縮()
        {
            ImageBookJob job = FolderJob(NewFolder("本", Png("1.png", 40, 40), Jpeg("2.jpg", 40, 40)));

            await ImageEpubConverter.ConvertBookAsync(job, false, true, null, CancellationToken.None);

            string firstName;
            Assert.AreEqual(0, GetMethodOfFirstEntry(job.OutputPath, out firstName), "mimetypeは無圧縮(Stored)");
            Assert.AreEqual("mimetype", firstName);
            using (ZipArchive zip = ZipFile.OpenRead(job.OutputPath))
            {
                Assert.AreEqual("mimetype", zip.Entries[0].FullName);
                Assert.AreEqual("application/epub+zip", Encoding.ASCII.GetString(ReadEntry(zip, "mimetype")));
                // XMLは圧縮されて入っていても、中身は元通りに読める(CRCも合う)
                Assert.IsTrue(ReadEntry(zip, "OEBPS/content.opf").Length > 100);
            }
        }

        [TestMethod]
        public void ZipFileWriter_CRCと中身が合う()
        {
            string path = Path.Combine(_root, "t.zip");
            byte[] big = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("あいうえお abc 123\n", 500)));
            byte[] random = new byte[1000];
            new Random(1).NextBytes(random);
            using (var writer = new ZipFileWriter(new FileStream(path, FileMode.Create)))
            {
                writer.AddStored("a.bin", random);
                writer.AddCompressed("b.txt", big);
                writer.AddCompressed("c/日本語.txt", Encoding.UTF8.GetBytes("名前もUTF-8"));
                writer.AddCompressed("d.bin", random);
                writer.Finish();
            }

            using (ZipArchive zip = ZipFile.OpenRead(path))
            {
                Assert.AreEqual(4, zip.Entries.Count);
                CollectionAssert.AreEqual(random, ReadEntry(zip, "a.bin"));
                CollectionAssert.AreEqual(big, ReadEntry(zip, "b.txt"));
                CollectionAssert.AreEqual(random, ReadEntry(zip, "d.bin"));
                Assert.AreEqual("名前もUTF-8", Encoding.UTF8.GetString(ReadEntry(zip, "c/日本語.txt")));
                Assert.IsTrue(zip.GetEntry("b.txt").CompressedLength < big.Length / 5, "文字は小さく圧縮される");
            }
            // 既知のCRC32: "123456789" → CBF43926
            Assert.AreEqual(0xCBF43926u, ZipFileWriter.Crc32(Encoding.ASCII.GetBytes("123456789")));
        }

        [TestMethod]
        public async Task 変換_EPUBをPNG側で読み直すと元の画像が同じ大きさで戻る()
        {
            string folder = NewFolder("往復",
                Png("001.png", 120, 180, "red"), Jpeg("002.jpg", 90, 140, "blue"), Png("003.png", 120, 180, "green"));
            ImageBookJob job = FolderJob(folder);
            await ImageEpubConverter.ConvertBookAsync(job, false, true, null, CancellationToken.None);

            string work = Path.Combine(_root, "work");
            EpubBook book = EpubConverter.ExtractBook(job.OutputPath, work, CancellationToken.None);

            Assert.AreEqual("往復", book.Title);
            Assert.AreEqual(3, book.Pages.Count);
            Assert.IsTrue(book.Pages.All(p => p.Kind == PageKind.Image), "画像だけのページとして読める(描画に回らない)");

            string[] originals = { "001.png", "002.jpg", "003.png" };
            for (int i = 0; i < 3; i++)
            {
                string extracted = EpubConverter.ToLocalPath(work, book.Pages[i].ImagePath);
                CollectionAssert.AreEqual(File.ReadAllBytes(Path.Combine(folder, originals[i])), File.ReadAllBytes(extracted), originals[i]);
            }
        }

        [TestMethod]
        public async Task 変換_zipとcbzの中の画像をページ順に入れる_余計なものは無視()
        {
            string zip = NewImageZip("本.cbz",
                Png("p/10.png", 30, 30), Png("p/2.png", 20, 20), Png("__MACOSX/p/._2.png", 5, 5),
                Tuple.Create("p/memo.txt", new byte[] { 1, 2, 3 }), Png("p/._hidden.png", 5, 5));
            var job = new ImageBookJob { SourcePath = zip, IsArchive = true, OutputPath = Path.Combine(_root, "本.epub") };

            BookOutcome outcome = await ImageEpubConverter.ConvertBookAsync(job, false, true, null, CancellationToken.None);

            Assert.AreEqual(BookOutcome.Converted, outcome);
            using (ZipArchive epub = ZipFile.OpenRead(job.OutputPath))
            {
                Assert.IsNotNull(epub.GetEntry("OEBPS/images/i0002.png"));
                Assert.IsNull(epub.GetEntry("OEBPS/images/i0003.png"), "2枚だけ");
                StringAssert.Contains(Encoding.UTF8.GetString(ReadEntry(epub, "OEBPS/p0001.xhtml")), "width=20, height=20");
                StringAssert.Contains(Encoding.UTF8.GetString(ReadEntry(epub, "OEBPS/p0002.xhtml")), "width=30, height=30");
            }
        }

        [TestMethod]
        public async Task 変換_WebPはPNGにして入れる()
        {
            string folder = NewFolder("本",
                Tuple.Create("1.webp", MakeImage(64, 48, "red", MagickFormat.WebP)), Png("2.png", 10, 10));
            ImageBookJob job = FolderJob(folder);

            await ImageEpubConverter.ConvertBookAsync(job, false, true, null, CancellationToken.None);

            using (ZipArchive zip = ZipFile.OpenRead(job.OutputPath))
            {
                Assert.IsNull(zip.GetEntry("OEBPS/images/i0001.webp"));
                byte[] converted = ReadEntry(zip, "OEBPS/images/i0001.png");
                var info = new MagickImageInfo(converted);
                Assert.AreEqual(MagickFormat.Png, info.Format);
                Assert.AreEqual(64u, info.Width);
                StringAssert.Contains(Encoding.UTF8.GetString(ReadEntry(zip, "OEBPS/content.opf")), "image/png");
            }
        }

        [TestMethod]
        public async Task 変換_拡張子と中身が食い違っていても中身の形式で入れる()
        {
            // 中身はPNGだが名前は .jpg
            string folder = NewFolder("本", Tuple.Create("1.jpg", MakeImage(20, 30, "red", MagickFormat.Png)));
            ImageBookJob job = FolderJob(folder);

            await ImageEpubConverter.ConvertBookAsync(job, false, true, null, CancellationToken.None);

            using (ZipArchive zip = ZipFile.OpenRead(job.OutputPath))
            {
                Assert.IsNotNull(zip.GetEntry("OEBPS/images/i0001.png"));
            }
        }

        [TestMethod]
        public async Task 変換_タイトルに記号があってもXMLとして読める()
        {
            string folder = NewFolder("A&B 'q' [本] #1", Png("1.png", 10, 10));
            ImageBookJob job = FolderJob(folder);

            await ImageEpubConverter.ConvertBookAsync(job, false, true, null, CancellationToken.None);

            using (ZipArchive zip = ZipFile.OpenRead(job.OutputPath))
            {
                foreach (string name in new[] { "OEBPS/content.opf", "OEBPS/nav.xhtml", "OEBPS/toc.ncx", "OEBPS/p0001.xhtml" })
                {
                    ReadXml(zip, name);
                }
                Assert.AreEqual("A&B 'q' [本] #1", ReadXml(zip, "OEBPS/content.opf").Descendants().First(e => e.Name.LocalName == "title").Value);
            }
        }

        [TestMethod]
        public void EpubXml_タイトルの記号や制御文字はXMLとして読める形になる()
        {
            string title = "A&B <本> \"1\" 'x'\u0001";
            XDocument.Parse(EpubXml.Page(title, "images/i0001.png", 10, 20));
            XDocument.Parse(EpubXml.Nav(title, "p0001.xhtml"));
            XDocument.Parse(EpubXml.Ncx(title, "p0001.xhtml", "urn:uuid:x"));
            XDocument opf = XDocument.Parse(EpubXml.Package(title, "urn:uuid:x", "i0001", "", "", true));
            Assert.AreEqual("A&B <本> \"1\" 'x'", opf.Descendants().First(e => e.Name.LocalName == "title").Value);
        }

        // *******************************************************************************
        // 上書き・中止・失敗

        [TestMethod]
        public async Task 変換_出力先にEPUBがあれば飛ばす_上書きなら作り直す()
        {
            string folder = NewFolder("本", Png("1.png", 10, 10));
            ImageBookJob job = FolderJob(folder);
            File.WriteAllText(job.OutputPath, "前のもの");

            Assert.AreEqual(BookOutcome.Skipped, await ImageEpubConverter.ConvertBookAsync(job, false, true, null, CancellationToken.None));
            Assert.AreEqual("前のもの", File.ReadAllText(job.OutputPath));

            Assert.AreEqual(BookOutcome.Converted, await ImageEpubConverter.ConvertBookAsync(job, true, true, null, CancellationToken.None));
            using (ZipArchive zip = ZipFile.OpenRead(job.OutputPath))
            {
                Assert.IsNotNull(zip.GetEntry("mimetype"));
            }
        }

        [TestMethod]
        public async Task 変換_中止すると書きかけを残さない()
        {
            string folder = NewFolder("本", Png("1.png", 10, 10), Png("2.png", 10, 10), Png("3.png", 10, 10));
            ImageBookJob job = FolderJob(folder);
            var cts = new CancellationTokenSource();

            try
            {
                await ImageEpubConverter.ConvertBookAsync(job, false, true, (done, count) => { if (done == 2) { cts.Cancel(); } }, cts.Token);
                Assert.Fail("中止の例外が出るはず");
            }
            catch (OperationCanceledException)
            {
            }

            Assert.IsFalse(File.Exists(job.OutputPath));
            Assert.IsFalse(File.Exists(job.OutputPath + ImageEpubConverter.PartSuffix));
        }

        [TestMethod]
        public async Task 変換_壊れた画像があるとその本だけ失敗して書きかけを残さない()
        {
            string folder = NewFolder("本", Png("1.png", 10, 10), Tuple.Create("2.png", new byte[] { 1, 2, 3, 4, 5 }));
            ImageBookJob job = FolderJob(folder);

            try
            {
                await ImageEpubConverter.ConvertBookAsync(job, false, true, null, CancellationToken.None);
                Assert.Fail("失敗するはず");
            }
            catch (InvalidDataException ex)
            {
                StringAssert.Contains(ex.Message, "2.png");
            }

            Assert.IsFalse(File.Exists(job.OutputPath));
            Assert.IsFalse(File.Exists(job.OutputPath + ImageEpubConverter.PartSuffix));
        }

        [TestMethod]
        public async Task 変換_壊れたzipは分かる日本語で失敗する()
        {
            string zip = Path.Combine(_root, "壊れ.zip");
            File.WriteAllBytes(zip, Encoding.ASCII.GetBytes("zipではありません"));
            var job = new ImageBookJob { SourcePath = zip, IsArchive = true, OutputPath = Path.Combine(_root, "壊れ.epub") };

            try
            {
                await ImageEpubConverter.ConvertBookAsync(job, false, true, null, CancellationToken.None);
                Assert.Fail("失敗するはず");
            }
            catch (InvalidDataException ex)
            {
                StringAssert.Contains(ex.Message, "開けません");
            }
            Assert.IsFalse(File.Exists(job.OutputPath));
        }

        [TestMethod]
        public async Task 一括変換_1冊失敗しても残りは変換する()
        {
            string root = NewFolder("本棚");
            NewFolder(@"本棚\a", Png("1.png", 10, 10));
            NewFolder(@"本棚\b", Tuple.Create("1.png", new byte[] { 9, 9, 9 }));
            NewFolder(@"本棚\c", Png("1.png", 10, 10), Png("2.png", 10, 10));
            string output = Path.Combine(_root, "out");
            Directory.CreateDirectory(output);
            File.WriteAllText(Path.Combine(output, "c.epub"), "前のもの");

            ConvertResult result = await ImageEpubConverter.RunAsync(
                new ImageEpubOptions { Sources = { root }, OutputFolder = output }, null, CancellationToken.None);

            Assert.AreEqual(3, result.Total);
            Assert.AreEqual(1, result.Converted);
            Assert.AreEqual(1, result.Skipped, "c は出力先にEPUBがあるので飛ばす");
            Assert.AreEqual(1, result.Failures.Count);
            StringAssert.Contains(result.Failures[0], "1.png");
            Assert.AreEqual(1, result.PagesWritten);
            Assert.IsTrue(File.Exists(Path.Combine(output, "a.epub")));
            Assert.IsFalse(File.Exists(Path.Combine(output, "b.epub")));
            Assert.AreEqual(0, Directory.GetFiles(output, "*.part").Length);
        }
    }
}
