using System;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NAudio.Wave;

namespace MoviePlayer.Tests
{
    [TestClass]
    public class SoundProviderTests
    {
        private const int Rate = 44100;

        // 左右に同じ音が入った、seconds 秒のサイン波
        private sealed class Sine : ISampleProvider
        {
            private readonly double _hz;
            private readonly float _size;
            private readonly int _frames;
            private int _position;

            public Sine(double hz, float size, double seconds)
            {
                _hz = hz;
                _size = size;
                _frames = (int)(Rate * seconds);
            }

            public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(Rate, 2);

            public int Read(float[] buffer, int offset, int count)
            {
                int frames = Math.Min(count / 2, _frames - _position);
                for (int i = 0; i < frames; i++)
                {
                    float v = _size * (float)Math.Sin(2 * Math.PI * _hz * (_position + i) / Rate);
                    buffer[offset + i * 2] = v;
                    buffer[offset + i * 2 + 1] = v;
                }
                _position += frames;
                return frames * 2;
            }
        }

        private static float[] ReadAll(ISampleProvider source)
        {
            var all = new System.Collections.Generic.List<float>();
            var buffer = new float[3000];
            int n;
            while ((n = source.Read(buffer, 0, buffer.Length)) > 0)
            {
                all.AddRange(buffer.Take(n));
                Assert.IsTrue(all.Count < Rate * 2 * 60, "いつまでも終わらない");
            }
            return all.ToArray();
        }

        // 左の音が0を上向きに横切る回数から、音の高さ(Hz)を出す
        private static double Pitch(float[] samples)
        {
            int count = 0;
            for (int i = 2; i < samples.Length; i += 2)
            {
                if (samples[i - 2] < 0 && samples[i] >= 0) { count++; }
            }
            return count / (samples.Length / 2.0 / Rate);
        }

        [DataTestMethod]
        [DataRow(0.5)]
        [DataRow(0.9)]
        [DataRow(1.0)]
        [DataRow(1.3)]
        [DataRow(2.0)]
        [DataRow(4.0)]
        public void 速さを変えると長さだけが変わり_音の高さは変わらない(double speed)
        {
            var tempo = new TempoSampleProvider(new Sine(440, 0.5f, 4));
            tempo.Reset(speed);
            float[] result = ReadAll(tempo);
            Assert.AreEqual(4 / speed, result.Length / 2.0 / Rate, 0.15, "長さ");
            float[] middle = result.Skip(result.Length / 4 * 2 / 2).Take(result.Length / 4 * 2).ToArray();
            Assert.AreEqual(440, Pitch(middle), 9, "高さ");
            Assert.IsTrue(result.Max() < 0.6f, "つなぎ目で音が跳ねている: " + result.Max());
        }

        [TestMethod]
        public void 音量200パーセントは小さい音なら2倍になる()
        {
            var gain = new GainSampleProvider(new Sine(440, 0.2f, 0.5)) { Gain = 2f };
            Assert.AreEqual(0.4f, ReadAll(gain).Max(), 0.01f);
        }

        [TestMethod]
        public void 大きい音を200パーセントにしても上限を超えない()
        {
            var gain = new GainSampleProvider(new Sine(440, 1f, 0.5)) { Gain = 2f };
            float[] result = ReadAll(gain);
            Assert.IsTrue(result.Max() <= 1f && result.Min() >= -1f);
            Assert.IsTrue(result.Max() > 0.95f);
        }

        [TestMethod]
        public void 百パーセント以下なら元の形のまま小さくなる()
        {
            var gain = new GainSampleProvider(new Sine(440, 1f, 0.5)) { Gain = 1f };
            Assert.AreEqual(1f, ReadAll(gain).Max(), 0.001f);
            gain = new GainSampleProvider(new Sine(440, 1f, 0.5)) { Gain = 0.5f };
            Assert.AreEqual(0.5f, ReadAll(gain).Max(), 0.001f);
        }
    }
}
