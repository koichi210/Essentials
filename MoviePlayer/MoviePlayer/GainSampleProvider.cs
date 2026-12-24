using System;
using NAudio.Wave;

namespace MoviePlayer
{
    /// <summary>
    /// 音の大きさを変える(1.0 = 元のまま。1を超えると増幅)。
    /// 増幅で上限を超えそうな大きな音は、なめらかに抑えてバリバリという音割れを防ぐ。
    /// </summary>
    internal sealed class GainSampleProvider : ISampleProvider
    {
        // ここまでは元の形のまま。超えた分だけを 1.0 に近づけるように丸める
        private const float Knee = 0.8f;

        private readonly ISampleProvider _source;

        public GainSampleProvider(ISampleProvider source)
        {
            _source = source;
        }

        public WaveFormat WaveFormat => _source.WaveFormat;

        public float Gain { get; set; } = 1f;

        public int Read(float[] buffer, int offset, int count)
        {
            int n = _source.Read(buffer, offset, count);
            float gain = Gain;
            for (int i = offset; i < offset + n; i++)
            {
                buffer[i] = gain > 1f ? Limit(buffer[i] * gain) : buffer[i] * gain;
            }
            return n;
        }

        internal static float Limit(float value)
        {
            float size = Math.Abs(value);
            if (size <= Knee)
            {
                return value;
            }
            float limited = Knee + (1 - Knee) * (float)Math.Tanh((size - Knee) / (1 - Knee));
            return value < 0 ? -limited : limited;
        }
    }
}
