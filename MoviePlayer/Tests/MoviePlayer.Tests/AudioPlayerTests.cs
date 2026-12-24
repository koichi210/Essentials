using System;
using System.IO;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NAudio.Wave;

namespace MoviePlayer.Tests
{
    [TestClass]
    public class AudioPlayerTests
    {
        private string _dir;

        [TestInitialize]
        public void Setup()
        {
            _dir = Path.Combine(Path.GetTempPath(), "MoviePlayerAudio_" + Guid.NewGuid().ToString("N"), "音");
            Directory.CreateDirectory(_dir);
        }

        [TestCleanup]
        public void Cleanup()
        {
            try { Directory.Delete(Path.GetDirectoryName(_dir), true); } catch (IOException) { }
        }

        private string MakeWav(double seconds)
        {
            string path = Path.Combine(_dir, "音声.wav");
            using (var writer = new WaveFileWriter(path, new WaveFormat(44100, 16, 2)))
            {
                var buffer = new byte[44100 * 4];
                for (int i = 0; i < seconds; i++)
                {
                    writer.Write(buffer, 0, buffer.Length);
                }
            }
            return path;
        }

        [TestMethod]
        public void 音声のないファイルはnull()
        {
            string path = Path.Combine(_dir, "bad.mp4");
            File.WriteAllText(path, "音声じゃない");
            Assert.IsNull(AudioPlayer.TryOpen(path));
        }

        [TestMethod]
        public void 途中から鳴らすと再生位置が開始位置から進む()
        {
            using (AudioPlayer audio = AudioPlayer.TryOpen(MakeWav(5)))
            {
                if (audio == null)
                {
                    Assert.Inconclusive("音声デバイスがない環境");
                }
                audio.Volume = 0f;
                audio.Start(2.0, 1.0, false);
                Thread.Sleep(600);
                Assert.IsTrue(audio.IsPlaying);
                double played = audio.PlayedSeconds;
                Assert.IsTrue(played > 2.3 && played < 2.9, "PlayedSeconds=" + played);
                audio.Stop();
                Assert.IsFalse(audio.IsPlaying);
            }
        }

        [TestMethod]
        public void 倍速で鳴らすと再生位置もその速さで進む()
        {
            using (AudioPlayer audio = AudioPlayer.TryOpen(MakeWav(5)))
            {
                if (audio == null)
                {
                    Assert.Inconclusive("音声デバイスがない環境");
                }
                audio.Volume = 0f;
                audio.Start(0.5, 2.0, false);
                Thread.Sleep(700);
                double played = audio.PlayedSeconds;
                Assert.IsTrue(played > 1.3 && played < 2.1, "PlayedSeconds=" + played);
            }
        }

        [TestMethod]
        public void 鳴らしている途中で位置を変えても続けて鳴り_最後まで行ったら終わる()
        {
            using (AudioPlayer audio = AudioPlayer.TryOpen(MakeWav(5)))
            {
                if (audio == null)
                {
                    Assert.Inconclusive("音声デバイスがない環境");
                }
                audio.Volume = 0f;
                audio.Start(0, 1.0, true);
                Thread.Sleep(400);
                // 動いている映像に合わせるとき: 聞こえている位置が、頼んだ時刻とほぼ同じになる
                audio.Start(4.0, 1.0, true);
                Assert.AreEqual(4.0, audio.PlayedSeconds, 0.05);
                Assert.IsTrue(audio.IsPlaying);
                Thread.Sleep(1600);
                Assert.IsFalse(audio.IsPlaying, "最後まで行ったのに終わらない PlayedSeconds=" + audio.PlayedSeconds);
                audio.Start(1.0, 1.0, true);
                Assert.IsTrue(audio.IsPlaying);
            }
        }
    }
}
