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
                audio.Start(2.0);
                Thread.Sleep(600);
                Assert.IsTrue(audio.IsPlaying);
                double played = audio.PlayedSeconds;
                Assert.IsTrue(played > 2.3 && played < 2.9, "PlayedSeconds=" + played);
                audio.Stop();
                Assert.IsFalse(audio.IsPlaying);
            }
        }
    }
}
