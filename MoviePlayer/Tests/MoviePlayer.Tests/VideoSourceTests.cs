using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using OpenCvSharp;

namespace MoviePlayer.Tests
{
    [TestClass]
    public class VideoSourceTests
    {
        private const int Frames = 90;
        private const int W = 160;
        private const int H = 90;

        private string _dir;

        [TestInitialize]
        public void Setup()
        {
            _dir = Path.Combine(Path.GetTempPath(), "MoviePlayerTests_" + Guid.NewGuid().ToString("N"), "テスト動画");
            Directory.CreateDirectory(_dir);
        }

        [TestCleanup]
        public void Cleanup()
        {
            try { Directory.Delete(Path.GetDirectoryName(_dir), true); } catch (IOException) { }
        }

        // フレーム i は「番号を2進数で表した白黒の7ブロック」(非可逆圧縮でも、ブロックの明暗から番号を読み戻せる)
        private string MakeVideo(string fileName, string fourcc)
        {
            string path = Path.Combine(_dir, fileName);
            using (var writer = new VideoWriter(path, FourCC.FromString(fourcc), 30, new Size(W, H)))
            {
                Assert.IsTrue(writer.IsOpened(), "VideoWriterを開けない: " + fourcc);
                for (int i = 0; i < Frames; i++)
                {
                    using (var m = new Mat(H, W, MatType.CV_8UC3, new Scalar(0, 0, 0)))
                    {
                        for (int bit = 0; bit < 7; bit++)
                        {
                            if ((i & (1 << bit)) != 0)
                            {
                                Cv2.Rectangle(m, new Rect(bit * 20, 0, 20, H), new Scalar(255, 255, 255), -1);
                            }
                        }
                        writer.Write(m);
                    }
                }
            }
            return path;
        }

        // 指定フレームを読んで、中に描いた番号を返す(読めなければ -1)
        private static int Read(VideoSource v, int index)
        {
            int result = -1;
            v.UseFrame(index, f => result = IndexOf(f));
            return result;
        }

        private static int IndexOf(Mat frame)
        {
            int index = 0;
            for (int bit = 0; bit < 7; bit++)
            {
                using (var block = new Mat(frame, new Rect(bit * 20 + 4, 20, 12, 50)))
                {
                    if (Cv2.Mean(block).Val0 > 128)
                    {
                        index |= 1 << bit;
                    }
                }
            }
            return index;
        }

        [TestMethod]
        public void 日本語パスのaviを開いて順に読める()
        {
            using (VideoSource v = VideoSource.Open(MakeVideo("日本語 動画.avi", "MJPG")))
            {
                Assert.AreEqual(W, v.Width);
                Assert.AreEqual(H, v.Height);
                Assert.AreEqual(Frames, v.FrameCount);
                for (int i = 0; i < Frames; i++)
                {
                    Assert.AreEqual(i, Read(v, i), "frame " + i);
                }
            }
        }

        [TestMethod]
        public void 逆順に読んでも番号どおり()
        {
            using (VideoSource v = VideoSource.Open(MakeVideo("rev.avi", "MJPG")))
            {
                Read(v, Frames - 1);
                for (int i = Frames - 1; i >= 0; i--)
                {
                    Assert.AreEqual(i, Read(v, i), "frame " + i);
                }
            }
        }

        [TestMethod]
        public void mp4でも飛び先とコマ戻しが正確()
        {
            using (VideoSource v = VideoSource.Open(MakeVideo("a.mp4", "mp4v")))
            {
                foreach (int target in new[] { 50, 51, 49, 10, 11, 0, 89, 88, 40 })
                {
                    Assert.AreEqual(target, Read(v, target), "frame " + target);
                }
            }
        }

        // 先読みスレッド経由で、目標を1コマずつ進めて(戻して)表示していっても、表示されるコマの中身が番号どおりか
        private static void PlayThrough(VideoSource v, int direction, int from, int to)
        {
            Read(v, from);
            v.SetPrefetch(direction, from);
            int target = from;
            var deadline = DateTime.UtcNow.AddSeconds(20);
            while (v.Current != to)
            {
                Assert.IsTrue(DateTime.UtcNow < deadline, "タイムアウト: Current=" + v.Current);
                if (target != to)
                {
                    target += direction;
                }
                v.SetPrefetch(direction, target);
                int shownIndex = -2;
                int expected = -2;
                if (v.TryUseLatest(target, direction, f => shownIndex = IndexOf(f)))
                {
                    expected = v.Current;
                    Assert.AreEqual(expected, shownIndex, "表示したコマの中身が番号と違う");
                }
                System.Threading.Thread.Sleep(3);
            }
            v.SetPrefetch(0, 0);
        }

        [TestMethod]
        public void 先読みで順方向に再生できる()
        {
            using (VideoSource v = VideoSource.Open(MakeVideo("pf.avi", "MJPG")))
            {
                PlayThrough(v, 1, 0, Frames - 1);
                Assert.AreEqual(Frames - 1, Read(v, Frames - 1));
            }
        }

        [TestMethod]
        public void 先読みで逆方向に再生できる()
        {
            using (VideoSource v = VideoSource.Open(MakeVideo("pb.avi", "MJPG")))
            {
                PlayThrough(v, -1, Frames - 1, 0);
                Assert.AreEqual(0, Read(v, 0));
            }
        }

        [TestMethod]
        public void 先読み中に飛んでも壊れない()
        {
            using (VideoSource v = VideoSource.Open(MakeVideo("pj.mp4", "mp4v")))
            {
                v.SetPrefetch(1, 0);
                foreach (int target in new[] { 70, 5, 60, 30 })
                {
                    Assert.AreEqual(target, Read(v, target));
                    v.SetPrefetch(1, target);
                    System.Threading.Thread.Sleep(50);
                }
                Assert.AreEqual(31, Read(v, 31));
            }
        }

        [TestMethod]
        public void 範囲外は端に寄る()
        {
            using (VideoSource v = VideoSource.Open(MakeVideo("edge.avi", "MJPG")))
            {
                Assert.AreEqual(Frames - 1, Read(v, 100000));
                Assert.AreEqual(Frames - 1, v.Current);
                Assert.AreEqual(0, Read(v, -5));
                Assert.AreEqual(0, v.Current);
            }
        }

        [TestMethod]
        public void 動画でないファイルはInvalidDataException()
        {
            string path = Path.Combine(_dir, "bad.mp4");
            File.WriteAllText(path, "これは動画じゃない");
            Assert.ThrowsException<InvalidDataException>(() => VideoSource.Open(path));
        }

        [TestMethod]
        public void 拡張子の判定()
        {
            Assert.IsTrue(VideoSource.IsSupported(@"C:\x\a.MOV"));
            Assert.IsTrue(VideoSource.IsSupported("b.mpg"));
            Assert.IsFalse(VideoSource.IsSupported("c.txt"));
        }
    }
}
