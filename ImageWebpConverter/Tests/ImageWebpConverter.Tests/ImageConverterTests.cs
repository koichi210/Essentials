using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ImageMagick;
using ImageMagick.Formats;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32.SafeHandles;

namespace ImageWebpConverter.Tests
{
    [TestClass]
    public class ImageConverterTests
    {
        private string _root;

        [TestInitialize]
        public void SetUp()
        {
            _root = Path.Combine(Path.GetTempPath(), "ImageWebpConverterTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
        }

        [TestCleanup]
        public void TearDown()
        {
            Directory.Delete(_root, true);
            // フォルダを丸ごと変換元にしたテストは、隣に「_webp」などができる
            foreach (string suffix in new[] { "_webp", "_png" })
            if (Directory.Exists(_root + suffix))
            {
                Directory.Delete(_root + suffix, true);
            }
        }

        // *******************************************************************************
        // テスト用の画像を作る(左半分が赤・右半分が青。alpha=true なら下半分を透明にする)

        private static byte[] MakeImage(MagickFormat format, int width = 64, int height = 32, bool alpha = false, Action<MagickImage> customize = null)
        {
            using (var image = new MagickImage(MagickColors.Red, (uint)width, (uint)height))
            {
                using (var blue = new MagickImage(MagickColors.Blue, (uint)(width / 2), (uint)height))
                {
                    image.Composite(blue, width / 2, 0, CompositeOperator.Over);
                }
                if (alpha)
                {
                    image.Alpha(AlphaOption.Set);
                    using (var clear = new MagickImage(MagickColors.Transparent, (uint)width, (uint)(height / 2)))
                    {
                        image.Composite(clear, 0, height / 2, CompositeOperator.Copy);
                    }
                }
                customize?.Invoke(image);
                return image.ToByteArray(format);
            }
        }

        private string Write(string relativePath, byte[] content)
        {
            string path = Path.Combine(_root, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllBytes(path, content);
            return path;
        }

        private static IMagickColor<byte> PixelAt(byte[] webp, int x, int y)
        {
            using (var image = new MagickImage(webp))
            using (var pixels = image.GetPixels())
            {
                return pixels.GetPixel(x, y).ToColor();
            }
        }

        private static void AssertRed(IMagickColor<byte> c)
        {
            Assert.IsTrue(c.R > 200 && c.G < 60 && c.B < 60, "赤のはず: " + c);
        }

        private static void AssertBlue(IMagickColor<byte> c)
        {
            Assert.IsTrue(c.B > 200 && c.R < 60 && c.G < 60, "青のはず: " + c);
        }

        private static ConvertOptions Options(params string[] sources)
        {
            return new ConvertOptions { Sources = sources.ToList(), MaxParallelism = 2 };
        }

        private static bool IsWebp(byte[] data)
        {
            // RIFF....WEBP
            return data.Length > 12 && Encoding.ASCII.GetString(data, 0, 4) == "RIFF" && Encoding.ASCII.GetString(data, 8, 4) == "WEBP";
        }

        // *******************************************************************************
        // 名前

        [TestMethod]
        public void GetOutputPath_ImageAndZip()
        {
            Assert.AreEqual(@"C:\a\b.webp", ImageConverter.GetOutputPath(@"C:\a\b.png"));
            Assert.AreEqual(@"C:\a\b.webp", ImageConverter.GetOutputPath(@"C:\a\b.JPEG"));
            Assert.AreEqual(@"C:\a\book.zip", ImageConverter.GetOutputPath(@"C:\a\book.zip"));
            Assert.AreEqual(@"C:\a\book_webp.zip", ImageConverter.GetOutputPath(@"C:\a\book.zip", keepSource: true));
            Assert.AreEqual(@"C:\a\b_webp.webp", ImageConverter.GetOutputPath(@"C:\a\b.jpg", keepSource: true));
            Assert.AreEqual(@"C:\a\in_webp", ImageConverter.GetOutputFolderPath(@"C:\a\in"));
        }

        [TestMethod]
        public void GetEntryOutputName_KeepsFolderAndHandlesDots()
        {
            Assert.AreEqual("a.webp", ImageConverter.GetEntryOutputName("a.png"));
            Assert.AreEqual("dir/b.webp", ImageConverter.GetEntryOutputName("dir/b.jpg"));
            // フォルダ名の . は拡張子ではない
            Assert.AreEqual("v1.2/page.webp", ImageConverter.GetEntryOutputName("v1.2/page.png"));
            Assert.AreEqual("a.b.webp", ImageConverter.GetEntryOutputName("a.b.jpeg"));
        }

        // *******************************************************************************
        // 画像1枚

        [TestMethod]
        public void ConvertImageBytes_Png_KeepsSizeColorAndAlpha()
        {
            byte[] webp = ImageConverter.ConvertImageBytes(MakeImage(MagickFormat.Png, alpha: true), 85, false);
            Assert.IsTrue(IsWebp(webp));
            using (var image = new MagickImage(webp))
            {
                Assert.AreEqual(64u, image.Width);
                Assert.AreEqual(32u, image.Height);
                Assert.IsTrue(image.HasAlpha);
            }
            AssertRed(PixelAt(webp, 5, 5));
            AssertBlue(PixelAt(webp, 60, 5));
            // 下半分は透明
            Assert.IsTrue(PixelAt(webp, 5, 28).A < 30);
        }

        [TestMethod]
        public void ConvertImageBytes_JpegAlwaysLossy_AffectsOnlyJpeg()
        {
            byte[] jpeg = MakeImage(MagickFormat.Jpeg);
            byte[] png = MakeImage(MagickFormat.Png);
            Func<byte[], bool, bool, byte[]> convert = (source, lossless, jpegAlwaysLossy) =>
                ImageConverter.ConvertImageBytes(source, 85, lossless, ConvertMode.ToWebp, jpegAlwaysLossy);

            CollectionAssert.AreEqual(convert(jpeg, false, false), convert(jpeg, true, true), "JPEGは画質指定になる");
            CollectionAssert.AreNotEqual(convert(jpeg, true, false), convert(jpeg, true, true), "オフならJPEGもロスレス");
            CollectionAssert.AreEqual(convert(png, true, false), convert(png, true, true), "PNGはロスレスのまま");
        }

        [TestMethod]
        public void ConvertImageBytes_Lossless_ReproducesPixelsExactly()
        {
            byte[] png = MakeImage(MagickFormat.Png);
            byte[] webp = ImageConverter.ConvertImageBytes(png, 85, true);
            using (var a = new MagickImage(png))
            using (var b = new MagickImage(webp))
            {
                Assert.AreEqual(0.0, a.Compare(b, ErrorMetric.RootMeanSquared), 1e-9);
            }
        }

        [TestMethod]
        public void ConvertImageBytes_QualityChangesSize()
        {
            // ノイズのある画像で、画質を下げると小さくなる
            byte[] jpeg = MakeImage(MagickFormat.Jpeg, 256, 256, customize: image => image.AddNoise(NoiseType.Gaussian));
            int high = ImageConverter.ConvertImageBytes(jpeg, 95, false).Length;
            int low = ImageConverter.ConvertImageBytes(jpeg, 50, false).Length;
            Assert.IsTrue(low < high, "q50=" + low + " q95=" + high);
        }

        [TestMethod]
        public void ConvertImageBytes_AppliesExifOrientation_AndDropsGps()
        {
            // 64x32 の画像に「右に90度回す」向きのEXIFと、撮影位置を入れておく
            byte[] jpeg = MakeImage(MagickFormat.Jpeg, customize: image =>
            {
                var exif = new ExifProfile();
                exif.SetValue(ExifTag.Orientation, (ushort)6);
                exif.SetValue(ExifTag.GPSLatitudeRef, "N");
                exif.SetValue(ExifTag.GPSLatitude, new[] { new Rational(35, 1), new Rational(40, 1), new Rational(0, 1) });
                image.SetProfile(exif);
                image.Orientation = OrientationType.RightTop;
            });
            using (var check = new MagickImage(jpeg))
            {
                Assert.AreEqual(OrientationType.RightTop, check.Orientation, "前提: テスト画像に向きがある");
                Assert.IsNotNull(check.GetExifProfile().GetValue(ExifTag.GPSLatitude), "前提: テスト画像にGPSがある");
            }

            byte[] webp = ImageConverter.ConvertImageBytes(jpeg, 85, false);
            using (var image = new MagickImage(webp))
            {
                // 向きが画素に反映されて 32x64 になる
                Assert.AreEqual(32u, image.Width);
                Assert.AreEqual(64u, image.Height);
                IExifProfile exif = image.GetExifProfile();
                Assert.IsTrue(exif == null || exif.Values.Count() == 0, "EXIFが残っている");
                Assert.IsNull(image.GetXmpProfile());
            }
            // 念のためバイト列にもGPSの文字が残っていない(EXIFチャンク自体が無い)
            Assert.AreEqual(-1, IndexOf(webp, Encoding.ASCII.GetBytes("EXIF")));
        }

        // *******************************************************************************
        // 小さくならない画像は元のまま

        // 画質の低いJPEGは、画質100のWebPにすると大きくなる
        private static byte[] MakeRoughJpeg()
        {
            return MakeImage(MagickFormat.Jpeg, 256, 256, customize: image =>
            {
                image.AddNoise(NoiseType.Gaussian);
                image.Quality = 20;
            });
        }

        private static ConvertOptions KeepSmallerOptions(params string[] sources)
        {
            ConvertOptions options = Options(sources);
            options.Quality = 100;
            options.KeepOriginalIfNotSmaller = true;
            return options;
        }

        private static List<string> EntryNames(string zipPath)
        {
            using (ZipArchive zip = ZipFile.OpenRead(zipPath))
            {
                return zip.Entries.Select(e => e.FullName).ToList();
            }
        }

        private string WriteZip(string name, params KeyValuePair<string, byte[]>[] entries)
        {
            string path = Path.Combine(_root, name);
            using (var stream = new FileStream(path, FileMode.Create))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                foreach (KeyValuePair<string, byte[]> pair in entries)
                {
                    using (Stream entry = zip.CreateEntry(pair.Key).Open())
                    {
                        entry.Write(pair.Value, 0, pair.Value.Length);
                    }
                }
            }
            return path;
        }

        private static KeyValuePair<string, byte[]> Entry(string name, byte[] data)
        {
            return new KeyValuePair<string, byte[]>(name, data);
        }

        [TestMethod]
        public void KeepSmaller_ImageFile_LeavesOriginalAndWritesNothing()
        {
            byte[] jpeg = MakeRoughJpeg();
            string path = Write("a.jpg", jpeg);
            ConvertOptions options = KeepSmallerOptions(path);
            options.KeepBackup = false;

            ConvertResult result = ImageConverter.Run(options, null, CancellationToken.None);

            Assert.AreEqual(1, result.KeptOriginals);
            Assert.AreEqual(0, result.Converted);
            Assert.AreEqual(result.InputBytes, result.OutputBytes);
            CollectionAssert.AreEqual(jpeg, File.ReadAllBytes(path));
            Assert.IsFalse(File.Exists(Path.Combine(_root, "a.webp")));
        }

        [TestMethod]
        public void KeepSmaller_Zip_MixesWebpAndOriginal()
        {
            byte[] big = MakeImage(MagickFormat.Png, 256, 256, customize: image => image.AddNoise(NoiseType.Gaussian));
            string zip = WriteZip("book.zip", Entry("1.jpg", MakeRoughJpeg()), Entry("2.png", big));
            ConvertOptions options = KeepSmallerOptions(zip);
            options.Quality = 50;
            // 1.jpg は画質20なので画質50でも大きくなり、2.png は小さくなる

            ConvertResult result = ImageConverter.Run(options, null, CancellationToken.None);

            Assert.AreEqual(1, result.KeptOriginals);
            Assert.AreEqual(1, result.Images);
            CollectionAssert.AreEqual(new[] { "1.jpg", "2.webp" }, EntryNames(Path.Combine(_root, "book_webp.zip")));
        }

        [TestMethod]
        public void KeepSmaller_ZipInPlace_AllKept_DoesNotRewrite()
        {
            string zip = WriteZip("book.zip", Entry("1.jpg", MakeRoughJpeg()));
            byte[] before = File.ReadAllBytes(zip);
            ConvertOptions options = KeepSmallerOptions(zip);
            options.KeepBackup = false;

            ConvertResult result = ImageConverter.Run(options, null, CancellationToken.None);

            Assert.AreEqual(1, result.KeptOriginals);
            Assert.AreEqual(0, result.Converted);
            Assert.AreEqual(0, result.Skipped);
            CollectionAssert.AreEqual(before, File.ReadAllBytes(zip));
            Assert.IsFalse(File.Exists(zip + ".tmp"));
        }

        [TestMethod]
        public void KeepSmaller_Folder_AllKept_MakesNoCopyAndSaysWhy()
        {
            Write("a.jpg", MakeRoughJpeg());

            ConvertResult result = ImageConverter.Run(KeepSmallerOptions(_root), null, CancellationToken.None);

            Assert.AreEqual(1, result.KeptOriginals);
            Assert.IsFalse(Directory.Exists(_root + "_webp"));
            Assert.IsTrue(result.Notes.Any(n => n.Contains("作りませんでした")));
        }

        [TestMethod]
        public void KeepSmaller_Zip_ComparesCompressedSize()
        {
            // 後ろに 0 を足したJPEGは、そのままのサイズは大きいが、zipに圧縮するとほとんど元に戻る
            byte[] jpeg = MakeRoughJpeg();
            Array.Resize(ref jpeg, jpeg.Length + 1024 * 1024);
            string zip = WriteZip("book.zip", Entry("1.jpg", jpeg));
            ConvertOptions options = KeepSmallerOptions(zip);

            ConvertResult result = ImageConverter.Run(options, null, CancellationToken.None);

            Assert.AreEqual(1, result.KeptOriginals);
            using (ZipArchive output = ZipFile.OpenRead(Path.Combine(_root, "book_webp.zip")))
            {
                Assert.AreEqual("1.jpg", output.Entries[0].FullName);
                Assert.IsTrue(output.Entries[0].CompressedLength < 100 * 1024, "圧縮して入れるはず");
            }
        }

        private static int IndexOf(byte[] data, byte[] pattern)
        {
            for (int i = 0; i <= data.Length - pattern.Length; i++)
            {
                int j = 0;
                while (j < pattern.Length && data[i + j] == pattern[j])
                {
                    j++;
                }
                if (j == pattern.Length)
                {
                    return i;
                }
            }
            return -1;
        }

        [TestMethod]
        public void ConvertImageBytes_Broken_ThrowsMagickException()
        {
            try
            {
                ImageConverter.ConvertImageBytes(Encoding.ASCII.GetBytes("not an image at all"), 85, false);
                Assert.Fail("例外になるはず");
            }
            catch (MagickException)
            {
            }
        }

        [TestMethod]
        public void ConvertImageBytes_TooLarge_ThrowsWithMessage()
        {
            // 幅17000(WebPの上限16383超え)。1行だけの細長い画像
            byte[] png = MakeImage(MagickFormat.Png, 17000, 1);
            ConvertFailedException ex = Assert.ThrowsException<ConvertFailedException>(() => ImageConverter.ConvertImageBytes(png, 85, false));
            StringAssert.Contains(ex.Message, "16383");
        }

        // *******************************************************************************
        // 画像ファイル

        [TestMethod]
        public void ConvertImageFile_WritesWebpNextToSource_KeepsSourceAndTimestamp()
        {
            string source = Write(@"photos\a.png", MakeImage(MagickFormat.Png));
            DateTime stamp = new DateTime(2020, 5, 6, 7, 8, 9, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(source, stamp);
            string output = ImageConverter.GetOutputPath(source);

            long inBytes, outBytes;
            JobOutcome outcome = ImageConverter.ConvertImageFile(source, output, new ConvertOptions { KeepTimestamps = true }, out inBytes, out outBytes);

            Assert.AreEqual(JobOutcome.Converted, outcome);
            Assert.IsTrue(IsWebp(File.ReadAllBytes(output)));
            Assert.IsTrue(File.Exists(source));
            Assert.AreEqual(stamp, File.GetLastWriteTimeUtc(output));
            Assert.AreEqual(new FileInfo(source).Length, inBytes);
            Assert.AreEqual(new FileInfo(output).Length, outBytes);
            Assert.IsFalse(File.Exists(output + ".tmp"));
        }

        [TestMethod]
        public void ConvertImageFile_ExistingOutput_SkippedUnlessOverwrite()
        {
            string source = Write("a.png", MakeImage(MagickFormat.Png));
            string output = Write("a.webp", Encoding.ASCII.GetBytes("old"));

            long inBytes, outBytes;
            Assert.AreEqual(JobOutcome.SkippedExists, ImageConverter.ConvertImageFile(source, output, new ConvertOptions(), out inBytes, out outBytes));
            CollectionAssert.AreEqual(Encoding.ASCII.GetBytes("old"), File.ReadAllBytes(output));

            Assert.AreEqual(JobOutcome.Converted, ImageConverter.ConvertImageFile(source, output, new ConvertOptions { Overwrite = true }, out inBytes, out outBytes));
            Assert.IsTrue(IsWebp(File.ReadAllBytes(output)));
        }

        // *******************************************************************************
        // zip

        private string MakeZip(string name, Action<ZipArchive> fill, Encoding nameEncoding = null)
        {
            string path = Path.Combine(_root, name);
            using (var stream = new FileStream(path, FileMode.Create))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, false, nameEncoding ?? new UTF8Encoding(false)))
            {
                fill(zip);
            }
            return path;
        }

        private static void AddEntry(ZipArchive zip, string name, byte[] data, DateTimeOffset? time = null)
        {
            ZipArchiveEntry entry = zip.CreateEntry(name);
            if (time.HasValue)
            {
                entry.LastWriteTime = time.Value;
            }
            using (Stream s = entry.Open())
            {
                s.Write(data, 0, data.Length);
            }
        }

        private static Dictionary<string, byte[]> ReadZip(string path, Encoding nameEncoding = null)
        {
            var result = new Dictionary<string, byte[]>();
            using (var zip = new ZipArchive(File.OpenRead(path), ZipArchiveMode.Read, false, nameEncoding ?? Encoding.UTF8))
            {
                foreach (ZipArchiveEntry entry in zip.Entries)
                {
                    using (Stream s = entry.Open())
                    using (var m = new MemoryStream())
                    {
                        s.CopyTo(m);
                        result[entry.FullName] = m.ToArray();
                    }
                }
            }
            return result;
        }

        private static byte[] Hash(string path)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                return sha.ComputeHash(File.ReadAllBytes(path));
            }
        }

        [TestMethod]
        public void ConvertZipFile_ReplacesImagesOnly_KeepsOthersAndOrder()
        {
            DateTimeOffset stamp = new DateTimeOffset(new DateTime(2021, 3, 4, 5, 6, 8, DateTimeKind.Local));
            byte[] note = Encoding.UTF8.GetBytes("メモ\r\n本文");
            string source = MakeZip("book.zip", zip =>
            {
                AddEntry(zip, "p01.png", MakeImage(MagickFormat.Png), stamp);
                AddEntry(zip, "readme.txt", note);
                zip.CreateEntry("sub/");
                AddEntry(zip, "sub/p02.JPG", MakeImage(MagickFormat.Jpeg), stamp);
                AddEntry(zip, "v1.2/p03.jpeg", MakeImage(MagickFormat.Jpeg));
            });
            byte[] before = Hash(source);
            string output = ImageConverter.GetOutputPath(source, keepSource: true);
            var warnings = new List<string>();

            int images;
            long inBytes, outBytes;
            JobOutcome outcome = ImageConverter.ConvertZipFile(source, new ConvertOptions { MaxParallelism = 2 }, warnings, null,
                CancellationToken.None, out images, out inBytes, out outBytes);

            Assert.AreEqual(JobOutcome.Converted, outcome);
            Assert.AreEqual(3, images);
            Assert.AreEqual(0, warnings.Count, string.Join("\n", warnings));
            // 元のzipはそのままで、変換後のzipが「名前_webp.zip」にできる
            Assert.AreEqual(Path.Combine(_root, "book_webp.zip"), output);
            CollectionAssert.AreEqual(before, Hash(source), "元のzipが変わっている");
            Assert.AreEqual(2, Directory.GetFiles(_root).Length, "book.zip と book_webp.zip だけ(一時ファイルが残っていない)");

            // 順番も名前も保たれ、画像だけ .webp になる
            using (var zip = new ZipArchive(File.OpenRead(output), ZipArchiveMode.Read))
            {
                CollectionAssert.AreEqual(new[] { "p01.webp", "readme.txt", "sub/", "sub/p02.webp", "v1.2/p03.webp" }, zip.Entries.Select(e => e.FullName).ToArray());
                Assert.AreEqual(stamp, zip.GetEntry("p01.webp").LastWriteTime);
                Assert.AreEqual(stamp, zip.GetEntry("sub/p02.webp").LastWriteTime);
            }
            Dictionary<string, byte[]> contents = ReadZip(output);
            CollectionAssert.AreEqual(note, contents["readme.txt"]);
            Assert.IsTrue(IsWebp(contents["p01.webp"]));
            AssertRed(PixelAt(contents["p01.webp"], 5, 5));
            AssertBlue(PixelAt(contents["sub/p02.webp"], 60, 5));
            Assert.IsTrue(inBytes > 0 && outBytes > 0);
            Assert.IsFalse(File.Exists(output + ".tmp"));
        }

        [TestMethod]
        public void ConvertZipFile_ManyImages_ParallelBatches_KeepOrder()
        {
            // バッチ(並列数×2)をまたいでも、順番が入れ替わらない
            string source = MakeZip("many.zip", zip =>
            {
                for (int i = 0; i < 11; i++)
                {
                    AddEntry(zip, string.Format("p{0:00}.png", i), MakeImage(MagickFormat.Png));
                    if (i % 4 == 3)
                    {
                        AddEntry(zip, string.Format("note{0}.txt", i), Encoding.ASCII.GetBytes("n" + i));
                    }
                }
            });
            string output = ImageConverter.GetOutputPath(source, keepSource: true);
            int images;
            long inBytes, outBytes;
            var progress = new List<int>();
            ImageConverter.ConvertZipFile(source, new ConvertOptions { MaxParallelism = 2 }, new List<string>(), (done, total) => progress.Add(done),
                CancellationToken.None, out images, out inBytes, out outBytes);

            Assert.AreEqual(11, images);
            string[] expected = Enumerable.Range(0, 11).SelectMany(i => i % 4 == 3
                ? new[] { string.Format("p{0:00}.webp", i), string.Format("note{0}.txt", i) }
                : new[] { string.Format("p{0:00}.webp", i) }).ToArray();
            using (var zip = new ZipArchive(File.OpenRead(output), ZipArchiveMode.Read))
            {
                CollectionAssert.AreEqual(expected, zip.Entries.Select(e => e.FullName).ToArray());
            }
            Assert.AreEqual(11, progress.Last());
        }

        [TestMethod]
        public void ConvertZipFile_BrokenImage_KeptAsIs_WithWarning()
        {
            byte[] junk = Encoding.ASCII.GetBytes("this is not a png");
            string source = MakeZip("z.zip", zip =>
            {
                AddEntry(zip, "ok.png", MakeImage(MagickFormat.Png));
                AddEntry(zip, "broken.png", junk);
            });
            var warnings = new List<string>();
            int images;
            long inBytes, outBytes;
            JobOutcome outcome = ImageConverter.ConvertZipFile(source, new ConvertOptions(), warnings, null,
                CancellationToken.None, out images, out inBytes, out outBytes);

            Assert.AreEqual(JobOutcome.Converted, outcome);
            Assert.AreEqual(1, images);
            Assert.AreEqual(1, warnings.Count);
            StringAssert.Contains(warnings[0], "broken.png");
            Dictionary<string, byte[]> contents = ReadZip(ImageConverter.GetOutputPath(source, keepSource: true));
            CollectionAssert.AreEquivalent(new[] { "ok.webp", "broken.png" }, contents.Keys.ToArray());
            CollectionAssert.AreEqual(junk, contents["broken.png"]);
        }

        [TestMethod]
        public void ConvertZipFile_NameCollision_SecondKeptAsIs()
        {
            byte[] jpeg = MakeImage(MagickFormat.Jpeg);
            byte[] existingWebp = Encoding.ASCII.GetBytes("pretend webp");
            string source = MakeZip("c.zip", zip =>
            {
                AddEntry(zip, "x.png", MakeImage(MagickFormat.Png));
                AddEntry(zip, "x.jpg", jpeg);
                // すでに .webp がある名前とも重なる
                AddEntry(zip, "y.png", MakeImage(MagickFormat.Png));
                AddEntry(zip, "y.webp", existingWebp);
            });
            var warnings = new List<string>();
            int images;
            long inBytes, outBytes;
            ImageConverter.ConvertZipFile(source, new ConvertOptions(), warnings, null,
                CancellationToken.None, out images, out inBytes, out outBytes);

            Assert.AreEqual(1, images);
            Assert.AreEqual(2, warnings.Count);
            Dictionary<string, byte[]> contents = ReadZip(ImageConverter.GetOutputPath(source, keepSource: true));
            CollectionAssert.AreEquivalent(new[] { "x.webp", "x.jpg", "y.png", "y.webp" }, contents.Keys.ToArray());
            CollectionAssert.AreEqual(jpeg, contents["x.jpg"]);
            CollectionAssert.AreEqual(existingWebp, contents["y.webp"]);
        }

        [TestMethod]
        public void ConvertZipFile_ShiftJisNames_ComeOutAsReadableUtf8()
        {
            // 日本語のWindows標準の圧縮(Shift_JIS名・UTF-8の印なし)で作ったzip
            string source = MakeZip("sjis.zip", zip =>
            {
                AddEntry(zip, "日本語/画像.png", MakeImage(MagickFormat.Png));
                AddEntry(zip, "日本語/説明.txt", Encoding.UTF8.GetBytes("x"));
            }, Encoding.GetEncoding(932));
            int images;
            long inBytes, outBytes;
            ImageConverter.ConvertZipFile(source, new ConvertOptions(), new List<string>(), null,
                CancellationToken.None, out images, out inBytes, out outBytes);

            Assert.AreEqual(1, images);
            // UTF-8として読んで日本語のまま(UTF-8の印が付いている)
            Dictionary<string, byte[]> contents = ReadZip(ImageConverter.GetOutputPath(source, keepSource: true), Encoding.GetEncoding(932));
            CollectionAssert.AreEquivalent(new[] { "日本語/画像.webp", "日本語/説明.txt" }, contents.Keys.ToArray(), string.Join(" | ", contents.Keys));
        }

        [TestMethod]
        public void ConvertZipFile_NoImages_NothingWritten()
        {
            string source = MakeZip("t.zip", zip => AddEntry(zip, "a.txt", Encoding.ASCII.GetBytes("a")));
            int images;
            long inBytes, outBytes;
            JobOutcome outcome = ImageConverter.ConvertZipFile(source, new ConvertOptions(), new List<string>(), null,
                CancellationToken.None, out images, out inBytes, out outBytes);

            Assert.AreEqual(JobOutcome.SkippedNoImages, outcome);
            Assert.IsFalse(File.Exists(ImageConverter.GetOutputPath(source, keepSource: true)), "何も作らない");
            Assert.AreEqual(1, Directory.GetFiles(_root).Length);
        }

        [TestMethod]
        public void ConvertZipFile_Cancelled_LeavesNoOutputOrTempFile()
        {
            string source = MakeZip("k.zip", zip => AddEntry(zip, "a.png", MakeImage(MagickFormat.Png)));
            byte[] before = Hash(source);
            var cts = new CancellationTokenSource();
            cts.Cancel();
            int images;
            long inBytes, outBytes;
            Assert.ThrowsException<OperationCanceledException>(() => ImageConverter.ConvertZipFile(source, new ConvertOptions(), new List<string>(), null,
                cts.Token, out images, out inBytes, out outBytes));
            CollectionAssert.AreEqual(before, Hash(source), "元のzipはそのまま");
            Assert.AreEqual(1, Directory.GetFiles(_root).Length, "新しいzipも一時ファイルも作られない");
        }

        [TestMethod]
        public void ConvertZipFile_NotAZip_ThrowsInvalidData()
        {
            string source = Write("bad.zip", Encoding.ASCII.GetBytes("definitely not a zip file"));
            int images;
            long inBytes, outBytes;
            Assert.ThrowsException<InvalidDataException>(() => ImageConverter.ConvertZipFile(source, new ConvertOptions(), new List<string>(), null,
                CancellationToken.None, out images, out inBytes, out outBytes));
            Assert.AreEqual(1, Directory.GetFiles(_root).Length, "新しいzipも一時ファイルも作られない");
        }

        [TestMethod]
        public void ConvertZipFile_OutputAlreadyExists_SkippedUnlessOverwrite()
        {
            string source = MakeZip("d.zip", zip => AddEntry(zip, "a.png", MakeImage(MagickFormat.Png)));
            string output = Write("d_webp.zip", Encoding.ASCII.GetBytes("previous"));
            byte[] before = Hash(source);
            int images;
            long inBytes, outBytes;
            JobOutcome outcome = ImageConverter.ConvertZipFile(source, new ConvertOptions(), new List<string>(), null,
                CancellationToken.None, out images, out inBytes, out outBytes);
            Assert.AreEqual(JobOutcome.SkippedExists, outcome);
            CollectionAssert.AreEqual(Encoding.ASCII.GetBytes("previous"), File.ReadAllBytes(output));

            outcome = ImageConverter.ConvertZipFile(source, new ConvertOptions { Overwrite = true }, new List<string>(), null,
                CancellationToken.None, out images, out inBytes, out outBytes);
            Assert.AreEqual(JobOutcome.Converted, outcome);
            CollectionAssert.AreEqual(new[] { "a.webp" }, ReadZip(output).Keys.ToArray());
            CollectionAssert.AreEqual(before, Hash(source), "元のzipはそのまま");
        }

        [TestMethod]
        public void ConvertZipFile_NoBackup_OverwritesSource()
        {
            string source = MakeZip("o.zip", zip => AddEntry(zip, "a.png", MakeImage(MagickFormat.Png)));
            int images;
            long inBytes, outBytes;
            JobOutcome outcome = ImageConverter.ConvertZipFile(source, new ConvertOptions { KeepBackup = false }, new List<string>(), null,
                CancellationToken.None, out images, out inBytes, out outBytes);

            Assert.AreEqual(JobOutcome.Converted, outcome);
            CollectionAssert.AreEqual(new[] { "a.webp" }, ReadZip(source).Keys.ToArray());
            Assert.AreEqual(1, Directory.GetFiles(_root).Length, "新しいzipも一時ファイルも残らない");
        }

        [TestMethod]
        public void ConvertZipFile_NoBackup_LeavesOldBackupUntouched()
        {
            string source = MakeZip("p.zip", zip => AddEntry(zip, "a.png", MakeImage(MagickFormat.Png)));
            string backup = Write("p_org.zip", Encoding.ASCII.GetBytes("previous original"));
            int images;
            long inBytes, outBytes;
            JobOutcome outcome = ImageConverter.ConvertZipFile(source, new ConvertOptions { KeepBackup = false }, new List<string>(), null,
                CancellationToken.None, out images, out inBytes, out outBytes);

            Assert.AreEqual(JobOutcome.Converted, outcome);
            CollectionAssert.AreEqual(Encoding.ASCII.GetBytes("previous original"), File.ReadAllBytes(backup));
            CollectionAssert.AreEqual(new[] { "a.webp" }, ReadZip(source).Keys.ToArray());
        }

        // *******************************************************************************
        // 変換予定・全体

        [TestMethod]
        public void PlanJobs_CollectsImagesAndZips_ThroughSubfolders_AndFlagsConflicts()
        {
            Write(@"a\1.png", MakeImage(MagickFormat.Png));
            Write(@"a\1.jpg", MakeImage(MagickFormat.Jpeg));
            Write(@"a\b\2.JPEG", MakeImage(MagickFormat.Jpeg));
            Write(@"a\b\notes.txt", Encoding.ASCII.GetBytes("x"));
            Write(@"a\b\3.zip", Encoding.ASCII.GetBytes("zip"));
            var failures = new List<string>();

            List<ConvertJob> jobs = ImageConverter.PlanJobs(new[] { Path.Combine(_root, "a"), Path.Combine(_root, @"a\1.png") }, true, failures, null, CancellationToken.None);

            Assert.AreEqual(0, failures.Count);
            Assert.AreEqual(4, jobs.Count, "同じファイルを2回指定しても1回だけ");
            Assert.AreEqual(1, jobs.Count(j => j.Kind == JobKind.Zip));
            // 名前順で先の 1.jpg が出力先を取り、1.png は重なるので変換しない
            Assert.IsNull(jobs.Single(j => j.SourcePath.EndsWith("1.jpg")).Conflict);
            Assert.IsNotNull(jobs.Single(j => j.SourcePath.EndsWith("1.png")).Conflict);
        }

        [TestMethod]
        public void PlanJobs_NoSubfolders_OnlyTopLevel()
        {
            Write(@"a\1.png", MakeImage(MagickFormat.Png));
            Write(@"a\b\2.png", MakeImage(MagickFormat.Png));
            List<ConvertJob> jobs = ImageConverter.PlanJobs(new[] { Path.Combine(_root, "a") }, false, new List<string>(), null, CancellationToken.None);
            Assert.AreEqual(1, jobs.Count);
        }

        [TestMethod]
        public void PlanJobs_MissingSource_IsFailure()
        {
            var failures = new List<string>();
            List<ConvertJob> jobs = ImageConverter.PlanJobs(new[] { Path.Combine(_root, "none.png") }, true, failures, null, CancellationToken.None);
            Assert.AreEqual(0, jobs.Count);
            Assert.AreEqual(1, failures.Count);
        }

        [TestMethod]
        public void Run_FolderWithImagesAndZip_ThenRerunSkips()
        {
            string png = Write(@"in\a.png", MakeImage(MagickFormat.Png));
            Write(@"in\sub\b.jpg", MakeImage(MagickFormat.Jpeg));
            Write(@"in\broken.png", Encoding.ASCII.GetBytes("junk"));
            MakeZip(@"in\book.zip", zip =>
            {
                AddEntry(zip, "1.png", MakeImage(MagickFormat.Png));
                AddEntry(zip, "2.jpg", MakeImage(MagickFormat.Jpeg));
            });
            ConvertOptions options = Options(Path.Combine(_root, "in"));

            ConvertResult first = ImageConverter.Run(options, null, CancellationToken.None);

            Assert.IsFalse(first.Cancelled);
            Assert.AreEqual(4, first.Total);
            Assert.AreEqual(3, first.Converted);
            Assert.AreEqual(4, first.Images, "a.png・b.jpg と zip の中の2枚");
            Assert.AreEqual(1, first.Failures.Count);
            StringAssert.Contains(first.Failures[0], "broken.png");
            Assert.IsTrue(File.Exists(Path.Combine(_root, @"in_webp\a.webp")));
            Assert.IsTrue(File.Exists(Path.Combine(_root, @"in_webp\sub\b.webp")));
            Assert.IsTrue(File.Exists(Path.Combine(_root, @"in_webp\book.zip")));
            Assert.IsFalse(File.Exists(Path.Combine(_root, @"in_webp\a.png")), "変換後のフォルダには元の画像を入れない");
            Assert.IsTrue(File.Exists(Path.Combine(_root, @"in_webp\broken.png")), "変換できなかった画像は残る");
            Assert.IsTrue(File.Exists(png));
            Assert.IsTrue(File.Exists(Path.Combine(_root, @"in\sub\b.jpg")));
            Assert.IsFalse(File.Exists(Path.Combine(_root, @"in\a.webp")), "元のフォルダは変えない");
            StringAssert.StartsWith(first.Failures[0], Path.Combine(_root, "in") + @"\", "コピー先ではなく元のパスで出す");
            Assert.AreEqual(2, Directory.GetDirectories(_root).Length, "in と in_webp だけ");

            // もう一度: in_webp があるので何もしない
            ConvertResult second = ImageConverter.Run(options, null, CancellationToken.None);
            Assert.AreEqual(0, second.Converted);
            Assert.AreEqual(1, second.Notes.Count);
            StringAssert.Contains(second.Notes[0], "in_webp");
        }

        [TestMethod]
        public void Run_FolderNoBackup_DeletesOnlyConvertedSources()
        {
            string png = Write(@"in\a.png", MakeImage(MagickFormat.Png));
            string broken = Write(@"in\broken.png", Encoding.ASCII.GetBytes("junk"));
            string skipped = Write(@"in\c.png", MakeImage(MagickFormat.Png));
            Write(@"in\c.webp", Encoding.ASCII.GetBytes("already"));
            ConvertOptions options = Options(Path.Combine(_root, "in"));
            options.KeepBackup = false;

            ImageConverter.Run(options, null, CancellationToken.None);

            Assert.IsFalse(File.Exists(png));
            Assert.IsTrue(File.Exists(Path.Combine(_root, @"in\a.webp")));
            Assert.IsTrue(File.Exists(broken), "変換に失敗した元は残る");
            Assert.IsTrue(File.Exists(skipped), "飛ばした元は残る");
            Assert.IsFalse(Directory.Exists(Path.Combine(_root, "in_webp")));
        }

        [TestMethod]
        public void Run_ImageFileWithBackup_KeepsSource()
        {
            string png = Write("a.png", MakeImage(MagickFormat.Png));
            ImageConverter.Run(Options(png), null, CancellationToken.None);
            Assert.IsTrue(File.Exists(png));
            Assert.IsTrue(File.Exists(Path.Combine(_root, "a_webp.webp")));
        }

        [TestMethod]
        public void Run_FolderWithNothingToConvert_MakesNoFolder()
        {
            Write(@"in\memo.txt", Encoding.ASCII.GetBytes("x"));
            MakeZip(@"in\docs.zip", zip => AddEntry(zip, "d.pdf", Encoding.ASCII.GetBytes("x")));
            ImageConverter.Run(Options(Path.Combine(_root, "in")), null, CancellationToken.None);
            Assert.AreEqual(1, Directory.GetDirectories(_root).Length, "in だけ(in_webp は作らない)");
        }

        [TestMethod]
        public void Run_FolderCancelledWhileCopying_LeavesSourceAsIs()
        {
            string png = Write(@"in\a.png", MakeImage(MagickFormat.Png));
            Write(@"in\b.png", MakeImage(MagickFormat.Png));
            var cts = new CancellationTokenSource();
            ConvertResult result = ImageConverter.Run(Options(Path.Combine(_root, "in")), new CancelOnReport(cts), cts.Token);
            Assert.IsTrue(result.Cancelled);
            Assert.IsTrue(File.Exists(png));
            Assert.AreEqual(1, Directory.GetDirectories(_root).Length);
            Assert.AreEqual(2, Directory.GetFiles(Path.Combine(_root, "in")).Length);
        }

        private sealed class CancelOnReport : IProgress<ConvertProgress>
        {
            private readonly CancellationTokenSource _cts;

            public CancelOnReport(CancellationTokenSource cts)
            {
                _cts = cts;
            }

            public void Report(ConvertProgress value)
            {
                _cts.Cancel();
            }
        }

        [TestMethod]
        public void Run_FolderInUse_StillConverts()
        {
            Write(@"in\a.png", MakeImage(MagickFormat.Png));
            string locked = Write(@"in\lock.txt", Encoding.ASCII.GetBytes("x"));
            // 元のフォルダは改名しないので、中のファイルが開かれていても変換できる
            using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                ConvertResult result = ImageConverter.Run(Options(Path.Combine(_root, "in")), null, CancellationToken.None);
                Assert.AreEqual(1, result.Converted);
                Assert.AreEqual(0, result.Failures.Count, string.Join("\n", result.Failures));
            }
            Assert.IsTrue(File.Exists(Path.Combine(_root, @"in_webp\a.webp")));
            Assert.IsTrue(File.Exists(Path.Combine(_root, @"in\a.png")));
        }

        // *******************************************************************************
        // 出力先の指定

        [TestMethod]
        public void OutputFolder_FolderZipImage_GoThere_SourcesUntouched()
        {
            byte[] png = MakeImage(MagickFormat.Png);
            string folder = Path.GetDirectoryName(Write(@"in\pics\a.png", png));
            Write(@"in\pics\sub\memo.txt", new byte[] { 1 });
            string image = Write(@"in\b.png", png);
            string zip = Path.Combine(_root, @"in\c.zip");
            using (ZipArchive archive = ZipFile.Open(zip, ZipArchiveMode.Create))
            using (Stream stream = archive.CreateEntry("x.png").Open())
            {
                stream.Write(png, 0, png.Length);
            }
            string[] before = Directory.GetFileSystemEntries(Path.Combine(_root, "in"), "*", SearchOption.AllDirectories);
            // まだないフォルダを指定する
            string output = Path.Combine(_root, @"out\new");
            ConvertOptions options = Options(folder, image, zip);
            options.OutputFolder = output;

            ConvertResult result = ImageConverter.Run(options, null, CancellationToken.None);

            Assert.AreEqual(0, result.Failures.Count, string.Join("\n", result.Failures));
            Assert.AreEqual(3, result.Converted);
            Assert.IsTrue(IsWebp(File.ReadAllBytes(Path.Combine(output, @"pics_webp\a.webp"))));
            Assert.IsTrue(File.Exists(Path.Combine(output, @"pics_webp\sub\memo.txt")));
            Assert.IsTrue(IsWebp(File.ReadAllBytes(Path.Combine(output, "b_webp.webp"))));
            using (ZipArchive archive = ZipFile.OpenRead(Path.Combine(output, "c_webp.zip")))
            {
                Assert.AreEqual("x.webp", archive.Entries.Single().FullName);
            }
            CollectionAssert.AreEquivalent(before, Directory.GetFileSystemEntries(Path.Combine(_root, "in"), "*", SearchOption.AllDirectories));
        }

        [TestMethod]
        public void OutputFolder_InsideSource_IsFailure_AndCopiesNothing()
        {
            string folder = Path.GetDirectoryName(Write(@"in\a.png", MakeImage(MagickFormat.Png)));
            foreach (string output in new[] { folder, Path.Combine(folder, "out") })
            {
                ConvertOptions options = Options(folder);
                options.OutputFolder = output;
                ConvertResult result = ImageConverter.Run(options, null, CancellationToken.None);
                Assert.AreEqual(1, result.Failures.Count);
                StringAssert.Contains(result.Failures[0], "出力先が変換元のフォルダの中");
                Assert.AreEqual(1, Directory.GetFileSystemEntries(folder).Length);
            }
        }

        [TestMethod]
        public void OutputFolder_SameNameFromTwoFolders_SecondIsNotLostSilently()
        {
            byte[] png = MakeImage(MagickFormat.Png);
            string first = Write(@"x\a.png", png);
            ConvertOptions options = Options(first, Write(@"y\a.png", png));
            options.OutputFolder = Path.Combine(_root, "out");
            options.Overwrite = true;
            ConvertResult result = ImageConverter.Run(options, null, CancellationToken.None);
            Assert.AreEqual(1, result.Converted);
            Assert.AreEqual(1, result.Failures.Count);
            StringAssert.Contains(result.Failures[0], first);
        }

        [TestMethod]
        public void OutputFolder_IgnoredWithoutBackup()
        {
            string png = Write(@"in\a.png", MakeImage(MagickFormat.Png));
            ConvertOptions options = Options(png);
            options.KeepBackup = false;
            options.OutputFolder = Path.Combine(_root, "out");
            ImageConverter.Run(options, null, CancellationToken.None);
            Assert.IsTrue(File.Exists(Path.ChangeExtension(png, ".webp")));
            Assert.IsFalse(Directory.Exists(options.OutputFolder));
        }

        [TestMethod]
        public void NormalizeOutputFolder_AcceptsFullPathsOnly()
        {
            string error;
            Assert.AreEqual(Path.Combine(_root, "new"), ImageConverter.NormalizeOutputFolder(" \"" + Path.Combine(_root, "new") + "\" ", out error));
            Assert.IsNull(error);
            string file = Write("file.txt", new byte[] { 1 });
            foreach (string bad in new[] { null, "", "  ", "abc", @"\abc", "C:abc", "C:\\a|b", file })
            {
                Assert.IsNull(ImageConverter.NormalizeOutputFolder(bad, out error), bad);
                Assert.IsNotNull(error, bad);
            }
        }

        [TestMethod]
        public void Run_CancelledBeforeStart_ReturnsCancelled()
        {
            Write("a.png", MakeImage(MagickFormat.Png));
            var cts = new CancellationTokenSource();
            cts.Cancel();
            ConvertResult result = ImageConverter.Run(Options(_root), null, cts.Token);
            Assert.IsTrue(result.Cancelled);
            Assert.IsFalse(File.Exists(Path.Combine(_root, "a_webp.webp")));
        }

        [TestMethod]
        public void Run_ZipWithOnlyBrokenZip_ReportsFailureAndContinues()
        {
            Write("bad.zip", Encoding.ASCII.GetBytes("not a zip"));
            Write("ok.png", MakeImage(MagickFormat.Png));
            ConvertResult result = ImageConverter.Run(Options(_root), null, CancellationToken.None);
            Assert.AreEqual(1, result.Converted);
            Assert.AreEqual(1, result.Failures.Count);
            StringAssert.Contains(result.Failures[0], "bad.zip");
        }

        // *******************************************************************************
        // WebP → PNG

        [TestMethod]
        public void ToPng_NamesAndSourceFilter()
        {
            Assert.AreEqual(@"C:\a\b.png", ImageConverter.GetOutputPath(@"C:\a\b.webp", ConvertMode.ToPng));
            Assert.AreEqual("dir/p.png", ImageConverter.GetEntryOutputName("dir/p.webp", ConvertMode.ToPng));
            Assert.IsTrue(ImageConverter.IsImage("x.WEBP", ConvertMode.ToPng));
            Assert.IsFalse(ImageConverter.IsImage("x.png", ConvertMode.ToPng));
            Assert.IsFalse(ImageConverter.IsImage("x.webp"), "PNG/JPEG→WebP の向きでは webp は変換元ではない");
        }

        [TestMethod]
        public void ConvertImageBytes_WebpToPng_KeepsPixelsAndAlpha()
        {
            // ロスレスのWebPからPNGにすると、画素がぴったり一致する
            byte[] source = MakeImage(MagickFormat.Png, alpha: true);
            byte[] webp = ImageConverter.ConvertImageBytes(source, 85, true);
            byte[] png = ImageConverter.ConvertImageBytes(webp, 85, false, ConvertMode.ToPng);

            Assert.AreEqual((byte)0x89, png[0]);
            Assert.AreEqual("PNG", Encoding.ASCII.GetString(png, 1, 3));
            using (var original = new MagickImage(source))
            using (var result = new MagickImage(png))
            {
                Assert.IsTrue(result.HasAlpha);
                Assert.AreEqual(0.0, original.Compare(result, ErrorMetric.RootMeanSquared), 1e-9);
            }
        }

        [TestMethod]
        public void ConvertImageBytes_WebpToPng_BrokenThrows()
        {
            try
            {
                ImageConverter.ConvertImageBytes(Encoding.ASCII.GetBytes("not a webp"), 85, false, ConvertMode.ToPng);
                Assert.Fail("例外になるはず");
            }
            catch (MagickException)
            {
            }
        }

        [TestMethod]
        public void Run_ToPng_FolderAndZip_RoundTrip()
        {
            byte[] webp = ImageConverter.ConvertImageBytes(MakeImage(MagickFormat.Png), 85, true);
            Write(@"in\a.webp", webp);
            Write(@"in\keep.png", MakeImage(MagickFormat.Png));
            byte[] pdf = Encoding.ASCII.GetBytes("%PDF-1.4 dummy");
            MakeZip(@"in\book.zip", zip =>
            {
                AddEntry(zip, "1.webp", webp);
                AddEntry(zip, "2.png", MakeImage(MagickFormat.Png));
                AddEntry(zip, "doc.pdf", pdf);
            });
            ConvertOptions options = Options(Path.Combine(_root, "in"));
            options.Mode = ConvertMode.ToPng;

            ConvertResult result = ImageConverter.Run(options, null, CancellationToken.None);

            Assert.AreEqual(0, result.Failures.Count, string.Join("\n", result.Failures));
            Assert.AreEqual(2, result.Total, "webp と zip だけが対象(png は対象外)");
            Assert.AreEqual(2, result.Converted);
            Assert.AreEqual(2, result.Images);
            Assert.IsTrue(File.Exists(Path.Combine(_root, @"in_png\a.png")));
            Assert.IsTrue(File.Exists(Path.Combine(_root, @"in\a.webp")), "元のwebpは残る");
            Dictionary<string, byte[]> contents = ReadZip(Path.Combine(_root, @"in_png\book.zip"));
            CollectionAssert.AreEquivalent(new[] { "1.png", "2.png", "doc.pdf" }, contents.Keys.ToArray());
            CollectionAssert.AreEqual(pdf, contents["doc.pdf"], "画像以外はそのまま");
            Assert.AreEqual((byte)0x89, contents["1.png"][0]);
            Assert.IsTrue(File.Exists(Path.Combine(_root, @"in\book.zip")));
        }

        [TestMethod]
        public void Run_ZipWithOutputAlreadyThere_AddsNoteNotFailure()
        {
            MakeZip("e.zip", zip => AddEntry(zip, "a.png", MakeImage(MagickFormat.Png)));
            Write("e_webp.zip", Encoding.ASCII.GetBytes("old"));
            ConvertResult result = ImageConverter.Run(Options(Path.Combine(_root, "e.zip")), null, CancellationToken.None);

            Assert.AreEqual(0, result.Converted);
            Assert.AreEqual(0, result.Failures.Count);
            Assert.AreEqual(1, result.Notes.Count);
            StringAssert.Contains(result.Notes[0], "e_webp.zip");
        }

        // *******************************************************************************
        // 他のプロセスが開いているとき

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

        // エクスプローラーなどが一覧を読んでいるのと同じ状態(改名はできるが、日時は変えられない)
        private static SafeFileHandle OpenFolderForListing(string folder)
        {
            const uint listDirectory = 1, shareAll = 7, openExisting = 3, backupSemantics = 0x02000000;
            SafeFileHandle handle = CreateFile(folder, listDirectory, shareAll, IntPtr.Zero, openExisting, backupSemantics, IntPtr.Zero);
            Assert.IsFalse(handle.IsInvalid);
            return handle;
        }

        private sealed class ActionProgress : IProgress<ConvertProgress>
        {
            private readonly Action<ConvertProgress> _action;

            public ActionProgress(Action<ConvertProgress> action)
            {
                _action = action;
            }

            public void Report(ConvertProgress value)
            {
                _action(value);
            }
        }

        // コピーが始まったところで作業用フォルダを開く。releaseAfterMs が 0 以上ならその時間で閉じる
        private ConvertResult RunWithWorkFolderOpened(string folder, int releaseAfterMs)
        {
            SafeFileHandle handle = null;
            var progress = new ActionProgress(value =>
            {
                if (value.Copying && handle == null)
                {
                    handle = OpenFolderForListing(Directory.GetDirectories(_root, "book_webp").Single());
                    if (releaseAfterMs >= 0)
                    {
                        SafeFileHandle opened = handle;
                        Task.Delay(releaseAfterMs).ContinueWith(_ => opened.Close());
                    }
                }
            });
            ConvertOptions options = Options(folder);
            options.KeepBackup = true;
            options.KeepTimestamps = true;
            try
            {
                ConvertResult result = ImageConverter.Run(options, progress, CancellationToken.None);
                Assert.IsNotNull(handle, "作業用フォルダを開けていない");
                return result;
            }
            finally
            {
                handle?.Close();
            }
        }

        [TestMethod]
        public void Run_FolderTimestampBlocked_StillConvertsAndAddsNote()
        {
            string source = Write(@"book\a.png", MakeImage(MagickFormat.Png));
            string folder = Path.GetDirectoryName(source);

            ConvertResult result = RunWithWorkFolderOpened(folder, -1);

            Assert.AreEqual(0, result.Failures.Count, string.Join("\n", result.Failures));
            Assert.AreEqual(1, result.Converted);
            Assert.IsTrue(File.Exists(Path.Combine(folder + "_webp", "a.webp")));
            Assert.IsTrue(File.Exists(Path.Combine(folder, "a.png")));
            Assert.IsTrue(result.Notes.Any(n => n.StartsWith(folder + ": 日時を元に合わせられませんでした")), string.Join("\n", result.Notes));
        }

        [TestMethod]
        public void Run_FolderTimestampBlockedBriefly_RetriesWithoutNote()
        {
            string source = Write(@"book\a.png", MakeImage(MagickFormat.Png));
            string folder = Path.GetDirectoryName(source);

            ConvertResult result = RunWithWorkFolderOpened(folder, 500);

            Assert.AreEqual(0, result.Failures.Count, string.Join("\n", result.Failures));
            Assert.AreEqual(1, result.Converted);
            Assert.AreEqual(0, result.Notes.Count, string.Join("\n", result.Notes));
        }
    }
}
