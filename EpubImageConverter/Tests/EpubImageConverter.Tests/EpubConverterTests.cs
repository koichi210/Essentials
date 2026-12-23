using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ImageMagick;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace EpubImageConverter.Tests
{
    [TestClass]
    public class EpubConverterTests
    {
        private string _root;

        [TestInitialize]
        public void Setup()
        {
            _root = Path.Combine(Path.GetTempPath(), "EpubImageConverterTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
            // テストではごみ箱を使わずに消す
            EpubConverter.RemoveOldOutput = folder => Directory.Delete(folder, true);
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
        // テスト用のEPUBを作る(文章はダミー、画像は単色の四角)

        private sealed class TestBook
        {
            public string OpfFolder = "OEBPS";
            public string PackageAttributes = "";
            public string Metadata = "";
            public List<Tuple<string, string, string>> Manifest = new List<Tuple<string, string, string>>();
            public List<string> Spine = new List<string>();
            public Dictionary<string, byte[]> Files = new Dictionary<string, byte[]>();
            public Dictionary<string, string> SpineProperties = new Dictionary<string, string>();

            public void AddPage(string id, string href, string xhtml, string properties = null)
            {
                Manifest.Add(Tuple.Create(id, href, "application/xhtml+xml"));
                Spine.Add(id);
                Files[OpfFolder + "/" + href] = Encoding.UTF8.GetBytes(xhtml);
                if (properties != null)
                {
                    SpineProperties[id] = properties;
                }
            }

            public void AddImage(string id, string href, byte[] data, string mediaType = "image/jpeg")
            {
                Manifest.Add(Tuple.Create(id, href, mediaType));
                Files[OpfFolder + "/" + href] = data;
            }

            public string Save(string path)
            {
                using (ZipArchive zip = ZipFile.Open(path, ZipArchiveMode.Create))
                {
                    WriteEntry(zip, "mimetype", Encoding.ASCII.GetBytes("application/epub+zip"));
                    WriteEntry(zip, "META-INF/container.xml", Encoding.UTF8.GetBytes(
                        "<?xml version=\"1.0\"?><container version=\"1.0\" xmlns=\"urn:oasis:names:tc:opendocument:xmlns:container\">"
                        + "<rootfiles><rootfile full-path=\"" + OpfFolder + "/content.opf\" media-type=\"application/oebps-package+xml\"/></rootfiles></container>"));
                    var opf = new StringBuilder();
                    opf.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?><package xmlns=\"http://www.idpf.org/2007/opf\" version=\"3.0\" " + PackageAttributes + ">");
                    opf.Append("<metadata xmlns:dc=\"http://purl.org/dc/elements/1.1/\"><dc:title>テストの本</dc:title>" + Metadata + "</metadata><manifest>");
                    foreach (Tuple<string, string, string> item in Manifest)
                    {
                        opf.AppendFormat("<item id=\"{0}\" href=\"{1}\" media-type=\"{2}\"/>", item.Item1, item.Item2, item.Item3);
                    }
                    opf.Append("</manifest><spine>");
                    foreach (string id in Spine)
                    {
                        string properties;
                        opf.AppendFormat(SpineProperties.TryGetValue(id, out properties)
                            ? "<itemref idref=\"{0}\" properties=\"" + properties + "\"/>"
                            : "<itemref idref=\"{0}\"/>", id);
                    }
                    opf.Append("</spine></package>");
                    WriteEntry(zip, OpfFolder + "/content.opf", Encoding.UTF8.GetBytes(opf.ToString()));
                    foreach (KeyValuePair<string, byte[]> file in Files)
                    {
                        WriteEntry(zip, file.Key, file.Value);
                    }
                }
                return path;
            }

            private static void WriteEntry(ZipArchive zip, string name, byte[] data)
            {
                using (Stream stream = zip.CreateEntry(name).Open())
                {
                    stream.Write(data, 0, data.Length);
                }
            }
        }

        private static string Xhtml(string body, string head = "")
        {
            return "<?xml version=\"1.0\" encoding=\"UTF-8\"?><!DOCTYPE html><html xmlns=\"http://www.w3.org/1999/xhtml\" xmlns:epub=\"http://www.idpf.org/2007/ops\">"
                + "<head><title>p</title>" + head + "</head><body>" + body + "</body></html>";
        }

        private static string ImgPage(string src)
        {
            return Xhtml("<div class=\"main\"><img src=\"" + src + "\" alt=\"\"/></div>");
        }

        private static string SvgPage(string href, int width, int height)
        {
            return Xhtml("<div><svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\" version=\"1.1\" width=\"100%\" height=\"100%\" viewBox=\"0 0 "
                + width + " " + height + "\"><image width=\"" + width + "\" height=\"" + height + "\" xlink:href=\"" + href + "\"/></svg></div>",
                "<meta name=\"viewport\" content=\"width=" + width + ", height=" + height + "\"/>");
        }

        private static byte[] MakeJpeg(int width, int height, string color)
        {
            using (var image = new MagickImage(new MagickColor(color), (uint)width, (uint)height))
            {
                return image.ToByteArray(MagickFormat.Jpeg);
            }
        }

        private string NewEpub(TestBook book, string name = "book.epub")
        {
            return book.Save(Path.Combine(_root, name));
        }

        private EpubBook ReadBook(string epubPath)
        {
            using (ZipArchive zip = ZipFile.OpenRead(epubPath))
            {
                return EpubBook.Read(zip);
            }
        }

        // 描くページの代わりに、決まった枚数の小さなPNGを返す偽物
        private sealed class FakeRenderer : IPageRenderer
        {
            public int PagesPerItem = 2;
            public List<EpubPage> Rendered = new List<EpubPage>();
            public Action OnRender;
            public bool Opened;
            public bool Closed;

            public Task OpenBookAsync(string bookFolder)
            {
                Opened = true;
                return Task.CompletedTask;
            }

            public async Task RenderAsync(EpubPage page, RenderOptions options, Func<byte[], Task> onPage, CancellationToken token)
            {
                Rendered.Add(page);
                OnRender?.Invoke();
                for (int i = 0; i < PagesPerItem; i++)
                {
                    token.ThrowIfCancellationRequested();
                    using (var image = new MagickImage(MagickColors.White, (uint)options.PageWidth, (uint)options.PageHeight))
                    {
                        await onPage(image.ToByteArray(MagickFormat.Png));
                    }
                }
            }

            public Task CloseBookAsync()
            {
                Closed = true;
                return Task.CompletedTask;
            }
        }

        private static RenderOptions SmallPages()
        {
            return new RenderOptions { PageWidth = 300, PageHeight = 400, FontSize = 16, Margin = 20 };
        }

        // *******************************************************************************
        // ページの振り分け

        [TestMethod]
        public void Read_ClassifiesImageTextAndFixedPages()
        {
            var book = new TestBook();
            book.AddImage("i1", "image/a.jpg", MakeJpeg(10, 10, "red"));
            book.AddImage("i2", "image/b.jpg", MakeJpeg(10, 10, "blue"));
            book.AddPage("p1", "text/p1.xhtml", ImgPage("../image/a.jpg"));
            book.AddPage("p2", "text/p2.xhtml", SvgPage("../image/b.jpg", 600, 800), "rendition:layout-pre-paginated");
            book.AddPage("p3", "text/p3.xhtml", Xhtml("<p>　これはダミーの本文です。</p>"));
            book.AddPage("p4", "text/p4.xhtml", Xhtml("<p>挿絵と文字</p><img src=\"../image/a.jpg\"/>"));
            book.AddPage("p5", "text/p5.xhtml", Xhtml("<p>&nbsp;</p>"));
            book.AddPage("p6", "text/p6.xhtml", Xhtml("<h1>文字だけの固定ページ</h1>", "<meta name=\"viewport\" content=\"width=1000, height=1500\"/>"),
                "rendition:layout-pre-paginated");

            EpubBook result = ReadBook(NewEpub(book));

            Assert.AreEqual("テストの本", result.Title);
            CollectionAssert.AreEqual(
                new[] { PageKind.Image, PageKind.Image, PageKind.Flowing, PageKind.Flowing, PageKind.Flowing, PageKind.Fixed },
                result.Pages.Select(p => p.Kind).ToArray());
            Assert.AreEqual("OEBPS/image/a.jpg", result.Pages[0].ImagePath);
            // 固定レイアウトでも画像1枚だけのページは取り出す(svgのimage・xlink:href)
            Assert.AreEqual("OEBPS/image/b.jpg", result.Pages[1].ImagePath);
            Assert.AreEqual("OEBPS/text/p3.xhtml", result.Pages[2].ContentPath);
            Assert.AreEqual(1000, result.Pages[5].ViewportWidth);
            Assert.AreEqual(1500, result.Pages[5].ViewportHeight);
        }

        [TestMethod]
        public void Read_WholeBookFixedLayout_MakesTextPagesFixed()
        {
            var book = new TestBook { PackageAttributes = "prefix=\"rendition: http://www.idpf.org/vocab/rendition/#\"" };
            book.Metadata = "<meta property=\"rendition:layout\">pre-paginated</meta>";
            book.AddPage("p1", "p1.xhtml", Xhtml("<p>文字</p>"));
            book.AddPage("p2", "p2.xhtml", Xhtml("<p>文字</p>"), "rendition:layout-reflowable");

            EpubBook result = ReadBook(NewEpub(book));

            Assert.AreEqual(PageKind.Fixed, result.Pages[0].Kind);
            Assert.AreEqual(PageKind.Flowing, result.Pages[1].Kind);
        }

        [TestMethod]
        public void Read_KindleStyleFixedLayoutMeta_IsFixed()
        {
            var book = new TestBook { Metadata = "<meta name=\"fixed-layout\" content=\"true\"/>" };
            book.AddPage("p1", "p1.xhtml", Xhtml("<p>文字</p>"));

            Assert.AreEqual(PageKind.Fixed, ReadBook(NewEpub(book)).Pages[0].Kind);
        }

        [TestMethod]
        public void Read_ImageWithEncodedNameAndDifferentCase_IsFound()
        {
            var book = new TestBook();
            book.AddImage("i1", "Images/Page%201.JPG", MakeJpeg(10, 10, "red"));
            book.Files.Remove("OEBPS/Images/Page%201.JPG");
            book.Files["OEBPS/Images/Page 1.JPG"] = MakeJpeg(10, 10, "red");
            book.AddPage("p1", "p1.xhtml", ImgPage("images/page%201.jpg#frag"));

            EpubBook result = ReadBook(NewEpub(book));

            Assert.AreEqual(PageKind.Image, result.Pages[0].Kind);
            // zipの中の実際の綴りにそろえる
            Assert.AreEqual("OEBPS/Images/Page 1.JPG", result.Pages[0].ImagePath);
        }

        [TestMethod]
        public void Read_ImageMissingOrRemoteOrInlineData_IsRendered()
        {
            var book = new TestBook();
            book.AddPage("p1", "p1.xhtml", ImgPage("nothing.jpg"));
            book.AddPage("p2", "p2.xhtml", ImgPage("https://example.com/a.jpg"));
            book.AddPage("p3", "p3.xhtml", ImgPage("data:image/png;base64,AAAA"));
            book.AddPage("p4", "p4.xhtml", Xhtml("<video src=\"a.mp4\"/>"));

            EpubBook result = ReadBook(NewEpub(book));

            Assert.IsTrue(result.Pages.All(p => p.Kind == PageKind.Flowing));
        }

        [TestMethod]
        public void Read_SpineItemThatIsImage_IsImagePage()
        {
            var book = new TestBook();
            book.AddImage("i1", "a.png", MakeJpeg(10, 10, "red"), "image/png");
            book.Spine.Add("i1");

            EpubBook result = ReadBook(NewEpub(book));

            Assert.AreEqual(PageKind.Image, result.Pages[0].Kind);
            Assert.AreEqual("OEBPS/a.png", result.Pages[0].ImagePath);
        }

        [TestMethod]
        public void Read_NotEpub_Throws()
        {
            string path = Path.Combine(_root, "empty.epub");
            using (ZipArchive zip = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                zip.CreateEntry("hello.txt");
            }
            Assert.ThrowsException<InvalidDataException>(() => ReadBook(path));
        }

        [TestMethod]
        public void ResolvePath_HandlesRelativeEncodedAndOutside()
        {
            Assert.AreEqual("OEBPS/image/a b.jpg", EpubBook.ResolvePath("OEBPS/text", "../image/a%20b.jpg?x=1#top"));
            Assert.AreEqual("OEBPS/text/a.jpg", EpubBook.ResolvePath("OEBPS/text", "./a.jpg"));
            Assert.AreEqual("a.jpg", EpubBook.ResolvePath("", "a.jpg"));
            Assert.AreEqual("root/a.jpg", EpubBook.ResolvePath("OEBPS/text", "/root/a.jpg"));
            Assert.IsNull(EpubBook.ResolvePath("OEBPS", "../../a.jpg"));
            Assert.IsNull(EpubBook.ResolvePath("OEBPS", "http://example.com/a.jpg"));
            Assert.IsNull(EpubBook.ResolvePath("OEBPS", "#note"));
        }

        // *******************************************************************************
        // 書き出し

        [TestMethod]
        public async Task ConvertBook_MixedPages_WritesPngsInReadingOrder()
        {
            var book = new TestBook();
            book.AddImage("i1", "a.jpg", MakeJpeg(64, 96, "red"));
            book.AddImage("i2", "b.jpg", MakeJpeg(80, 40, "blue"));
            book.AddPage("p1", "p1.xhtml", ImgPage("a.jpg"));
            book.AddPage("p2", "p2.xhtml", Xhtml("<p>ダミーの本文</p>"));
            book.AddPage("p3", "p3.xhtml", ImgPage("b.jpg"));
            string epub = NewEpub(book);
            string output = Path.Combine(_root, "out", "book");
            var renderer = new FakeRenderer();

            BookOutcome outcome = await EpubConverter.ConvertBookAsync(epub, output, false, SmallPages(), renderer, null, CancellationToken.None);

            Assert.AreEqual(BookOutcome.Converted, outcome);
            CollectionAssert.AreEqual(new[] { "0001.png", "0002.png", "0003.png", "0004.png" },
                Directory.GetFiles(output).Select(Path.GetFileName).OrderBy(n => n).ToArray());
            AssertPng(Path.Combine(output, "0001.png"), 64, 96, MagickColors.Red);
            AssertPng(Path.Combine(output, "0002.png"), 300, 400, MagickColors.White);
            AssertPng(Path.Combine(output, "0003.png"), 300, 400, MagickColors.White);
            AssertPng(Path.Combine(output, "0004.png"), 80, 40, MagickColors.Blue);
            Assert.IsTrue(renderer.Opened && renderer.Closed);
            Assert.IsFalse(Directory.Exists(output + EpubConverter.PartSuffix));
        }

        private static void AssertPng(string path, int width, int height, MagickColor expected)
        {
            using (var image = new MagickImage(path))
            {
                Assert.AreEqual(MagickFormat.Png, image.Format);
                Assert.AreEqual((uint)width, image.Width);
                Assert.AreEqual((uint)height, image.Height);
                IPixel<byte> pixel = image.GetPixels().GetPixel(width / 2, height / 2);
                MagickColor actual = pixel.ToColor() as MagickColor;
                // JPEGを経ているので少しの誤差は許す
                Assert.IsTrue(Math.Abs(actual.R - expected.R) < 8 && Math.Abs(actual.G - expected.G) < 8 && Math.Abs(actual.B - expected.B) < 8,
                    path + " の色が違う: " + actual);
            }
        }

        [TestMethod]
        public async Task ConvertBook_RemovesExifButKeepsPixels()
        {
            byte[] jpeg;
            using (var image = new MagickImage(MagickColors.Green, 20, 20))
            {
                var exif = new ExifProfile();
                // ダミーの撮影位置(どこでもない座標)
                exif.SetValue(ExifTag.GPSLatitude, new[] { new Rational(1, 1), new Rational(2, 1), new Rational(3, 1) });
                exif.SetValue(ExifTag.Make, "DummyCamera");
                image.SetProfile(exif);
                jpeg = image.ToByteArray(MagickFormat.Jpeg);
            }
            var book = new TestBook();
            book.AddImage("i1", "a.jpg", jpeg);
            book.AddPage("p1", "p1.xhtml", ImgPage("a.jpg"));
            string output = Path.Combine(_root, "out", "book");

            await EpubConverter.ConvertBookAsync(NewEpub(book), output, false, SmallPages(), new FakeRenderer(), null, CancellationToken.None);

            string png = Path.Combine(output, "0001.png");
            using (var image = new MagickImage(png))
            {
                Assert.IsNull(image.GetExifProfile());
            }
            string raw = Encoding.ASCII.GetString(File.ReadAllBytes(png));
            Assert.IsFalse(raw.Contains("DummyCamera"));
            Assert.IsFalse(raw.Contains("eXIf"));
        }

        [TestMethod]
        public async Task ConvertBook_ExistingFolder_SkipsUnlessOverwrite()
        {
            var book = new TestBook();
            book.AddImage("i1", "a.jpg", MakeJpeg(10, 10, "red"));
            book.AddPage("p1", "p1.xhtml", ImgPage("a.jpg"));
            string epub = NewEpub(book);
            string output = Path.Combine(_root, "out", "book");
            Directory.CreateDirectory(output);
            File.WriteAllText(Path.Combine(output, "old.txt"), "old");

            BookOutcome skipped = await EpubConverter.ConvertBookAsync(epub, output, false, SmallPages(), new FakeRenderer(), null, CancellationToken.None);
            Assert.AreEqual(BookOutcome.Skipped, skipped);
            Assert.IsTrue(File.Exists(Path.Combine(output, "old.txt")));

            BookOutcome converted = await EpubConverter.ConvertBookAsync(epub, output, true, SmallPages(), new FakeRenderer(), null, CancellationToken.None);
            Assert.AreEqual(BookOutcome.Converted, converted);
            Assert.IsFalse(File.Exists(Path.Combine(output, "old.txt")));
            Assert.IsTrue(File.Exists(Path.Combine(output, "0001.png")));
        }

        [TestMethod]
        public async Task ConvertBook_Cancelled_LeavesNoPartialFolder()
        {
            var book = new TestBook();
            book.AddImage("i1", "a.jpg", MakeJpeg(10, 10, "red"));
            book.AddPage("p1", "p1.xhtml", ImgPage("a.jpg"));
            book.AddPage("p2", "p2.xhtml", Xhtml("<p>本文</p>"));
            book.AddPage("p3", "p3.xhtml", Xhtml("<p>本文</p>"));
            string output = Path.Combine(_root, "out", "book");
            using (var cts = new CancellationTokenSource())
            {
                var renderer = new FakeRenderer { OnRender = () => cts.Cancel() };

                await Assert.ThrowsExceptionAsync<OperationCanceledException>(() =>
                    EpubConverter.ConvertBookAsync(NewEpub(book), output, false, SmallPages(), renderer, null, cts.Token));

                Assert.IsTrue(renderer.Closed);
            }
            Assert.IsFalse(Directory.Exists(output));
            Assert.IsFalse(Directory.Exists(output + EpubConverter.PartSuffix));
        }

        [TestMethod]
        public async Task ConvertBook_ZipEntryOutsideWorkFolder_Fails()
        {
            var book = new TestBook();
            book.AddImage("i1", "a.jpg", MakeJpeg(10, 10, "red"));
            book.AddPage("p1", "p1.xhtml", ImgPage("a.jpg"));
            book.Files["../../escaped.txt"] = Encoding.ASCII.GetBytes("x");
            string output = Path.Combine(_root, "out", "book");

            await Assert.ThrowsExceptionAsync<InvalidDataException>(() =>
                EpubConverter.ConvertBookAsync(NewEpub(book), output, false, SmallPages(), new FakeRenderer(), null, CancellationToken.None));

            Assert.IsFalse(Directory.Exists(output));
            Assert.IsFalse(Directory.Exists(output + EpubConverter.PartSuffix));
            Assert.IsFalse(File.Exists(Path.Combine(Path.GetTempPath(), "escaped.txt")));
        }

        [TestMethod]
        public async Task Run_ReportsFailuresAndContinues()
        {
            var good = new TestBook();
            good.AddImage("i1", "a.jpg", MakeJpeg(10, 10, "red"));
            good.AddPage("p1", "p1.xhtml", ImgPage("a.jpg"));
            string goodPath = NewEpub(good, "good.epub");
            string brokenPath = Path.Combine(_root, "broken.epub");
            File.WriteAllText(brokenPath, "これはzipではない");
            File.WriteAllText(Path.Combine(_root, "note.txt"), "EPUBではない");
            var options = new ConvertOptions
            {
                Sources = new List<string> { _root },
                OutputFolder = Path.Combine(_root, "out"),
                Render = SmallPages(),
            };

            ConvertResult result = await EpubConverter.RunAsync(options, new FakeRenderer(), null, CancellationToken.None);

            Assert.AreEqual(2, result.Total);
            Assert.AreEqual(1, result.Converted);
            Assert.AreEqual(1, result.PagesWritten);
            Assert.AreEqual(1, result.Failures.Count);
            StringAssert.StartsWith(result.Failures[0], brokenPath);
            // zipとして読めない理由は、OSの言語に関係なく日本語の固定文言で出る
            StringAssert.Contains(result.Failures[0], "EPUB(zip)として開けません");
            Assert.IsTrue(File.Exists(Path.Combine(_root, "out", "good", "0001.png")));
        }

        [TestMethod]
        public async Task RunAsync_BrokenEntryInZip_ReportsFileNameInJapanese()
        {
            var book = new TestBook();
            book.AddImage("i1", "a.jpg", MakeJpeg(10, 10, "red"));
            book.AddPage("p1", "p1.xhtml", ImgPage("a.jpg"));
            string path = NewEpub(book, "half.epub");
            BreakZipEntry(path, "a.jpg");
            var options = new ConvertOptions
            {
                Sources = new List<string> { path },
                OutputFolder = Path.Combine(_root, "out"),
                Render = SmallPages(),
            };

            ConvertResult result = await EpubConverter.RunAsync(options, new FakeRenderer(), null, CancellationToken.None);

            Assert.AreEqual(1, result.Failures.Count);
            StringAssert.Contains(result.Failures[0], "a.jpg)が壊れていて取り出せません");
        }

        // zipの目次はそのままで、指定した名前のファイルの中身だけを壊す
        private static void BreakZipEntry(string zipPath, string entryName)
        {
            byte[] bytes = File.ReadAllBytes(zipPath);
            for (int i = 0; i + 30 < bytes.Length; i++)
            {
                if (BitConverter.ToUInt32(bytes, i) != 0x04034b50)
                {
                    continue;
                }
                int nameLength = BitConverter.ToUInt16(bytes, i + 26);
                string name = System.Text.Encoding.UTF8.GetString(bytes, i + 30, nameLength);
                if (name.EndsWith(entryName, StringComparison.Ordinal))
                {
                    int data = i + 30 + nameLength + BitConverter.ToUInt16(bytes, i + 28);
                    for (int k = 0; k < 8; k++)
                    {
                        bytes[data + k] = 0xFF;
                    }
                    File.WriteAllBytes(zipPath, bytes);
                    return;
                }
            }
            Assert.Fail(entryName + " がzipの中に見つからない");
        }

        [TestMethod]
        public void PlanJobs_SameBookNameInTwoFolders_ConvertsFirstOnly()
        {
            Directory.CreateDirectory(Path.Combine(_root, "a"));
            Directory.CreateDirectory(Path.Combine(_root, "b"));
            File.WriteAllText(Path.Combine(_root, "a", "本.epub"), "");
            File.WriteAllText(Path.Combine(_root, "b", "本.EPUB"), "");
            var failures = new List<string>();

            List<BookJob> jobs = EpubConverter.PlanJobs(new[] { _root, Path.Combine(_root, "a", "本.epub") }, true, @"D:\out", failures, null, CancellationToken.None);

            Assert.AreEqual(2, jobs.Count);
            Assert.IsNull(jobs[0].Conflict);
            Assert.AreEqual(@"D:\out\本", jobs[0].OutputFolder);
            Assert.IsNotNull(jobs[1].Conflict);
            Assert.AreEqual(0, failures.Count);
        }

        [TestMethod]
        public void PlanJobs_WithoutSubfolders_IgnoresNested()
        {
            Directory.CreateDirectory(Path.Combine(_root, "sub"));
            File.WriteAllText(Path.Combine(_root, "top.epub"), "");
            File.WriteAllText(Path.Combine(_root, "sub", "nested.epub"), "");

            List<BookJob> jobs = EpubConverter.PlanJobs(new[] { _root }, false, @"D:\out", new List<string>(), null, CancellationToken.None);

            Assert.AreEqual(1, jobs.Count);
            StringAssert.EndsWith(jobs[0].SourcePath, "top.epub");
        }
    }
}
