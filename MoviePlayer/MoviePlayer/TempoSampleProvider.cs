using System;
using NAudio.Wave;

namespace MoviePlayer
{
    /// <summary>
    /// 音の高さを変えずに速さだけを変える(WSOLA)。音を短い断片に切り、波形がいちばん似ている場所でつなぎ直す。
    /// 等速のときは何もせず、そのまま通す。
    /// </summary>
    internal sealed class TempoSampleProvider : ISampleProvider
    {
        private const double SequenceSeconds = 0.060;
        private const double OverlapSeconds = 0.012;
        private const double SeekSeconds = 0.015;

        private readonly ISampleProvider _source;
        private readonly int _channels;
        private readonly int _sequence;
        private readonly int _overlap;
        private readonly int _seek;

        private float[] _input = new float[0];
        private int _inputFrames;
        private double _skipFraction;
        private readonly float[] _tail;
        private bool _hasTail;
        private bool _sourceEnded;
        private readonly float[] _output;
        private int _outputFrames;
        private int _outputPosition;

        public TempoSampleProvider(ISampleProvider source)
        {
            _source = source;
            _channels = source.WaveFormat.Channels;
            int rate = source.WaveFormat.SampleRate;
            _sequence = (int)(rate * SequenceSeconds);
            _overlap = (int)(rate * OverlapSeconds);
            _seek = (int)(rate * SeekSeconds);
            _tail = new float[_overlap * _channels];
            _output = new float[(_sequence - _overlap) * _channels];
        }

        public WaveFormat WaveFormat => _source.WaveFormat;

        public double Speed { get; private set; } = 1.0;

        /// <summary>速さを決め、ためてある音を捨てて次の音から始め直す(再生位置を変えたあとに呼ぶ)</summary>
        public void Reset(double speed)
        {
            Speed = speed;
            _inputFrames = 0;
            _skipFraction = 0;
            _hasTail = false;
            _sourceEnded = false;
            _outputFrames = 0;
            _outputPosition = 0;
        }

        public int Read(float[] buffer, int offset, int count)
        {
            if (Speed == 1.0)
            {
                return _source.Read(buffer, offset, count);
            }
            int written = 0;
            while (written < count)
            {
                if (_outputPosition >= _outputFrames * _channels && !MakeSegment())
                {
                    break;
                }
                int n = Math.Min(count - written, _outputFrames * _channels - _outputPosition);
                Array.Copy(_output, _outputPosition, buffer, offset + written, n);
                _outputPosition += n;
                written += n;
            }
            return written;
        }

        /// <summary>断片を1つ作って _output に入れる。元の音が終わって、もう作れなければ false</summary>
        private bool MakeSegment()
        {
            int step = _sequence - _overlap;
            double exactSkip = step * Speed + _skipFraction;
            int skip = (int)exactSkip;
            if (!Fill(Math.Max(skip, _seek + _sequence)))
            {
                return false;
            }
            _skipFraction = exactSkip - skip;

            int start = _hasTail ? BestOffset() : 0;
            Array.Copy(_input, start * _channels, _output, 0, step * _channels);
            if (_hasTail)
            {
                for (int i = 0; i < _overlap; i++)
                {
                    float fadeIn = (float)i / _overlap;
                    for (int c = 0; c < _channels; c++)
                    {
                        int k = i * _channels + c;
                        _output[k] = _tail[k] * (1 - fadeIn) + _output[k] * fadeIn;
                    }
                }
            }
            Array.Copy(_input, (start + step) * _channels, _tail, 0, _tail.Length);
            _hasTail = true;
            _outputFrames = step;
            _outputPosition = 0;

            _inputFrames = Math.Max(0, _inputFrames - skip);
            Array.Copy(_input, skip * _channels, _input, 0, _inputFrames * _channels);
            return true;
        }

        // 前の断片の終わりと、いちばん波形が似ている開始位置を探す(計算を減らすため、2段階で探す)
        private int BestOffset()
        {
            int coarse = Search(0, _seek, 8, 4);
            return Search(Math.Max(0, coarse - 7), Math.Min(_seek, coarse + 7), 1, 2);
        }

        private int Search(int from, int to, int step, int sampleStep)
        {
            int best = from;
            double bestScore = double.NegativeInfinity;
            for (int offset = from; offset <= to; offset += step)
            {
                double cross = 0;
                double energy = 1e-9;
                for (int i = 0; i < _overlap; i += sampleStep)
                {
                    float a = _tail[i * _channels];
                    float b = _input[(offset + i) * _channels];
                    cross += a * b;
                    energy += b * b;
                }
                double score = cross / Math.Sqrt(energy);
                if (score > bestScore)
                {
                    bestScore = score;
                    best = offset;
                }
            }
            return best;
        }

        // 元の音を読み足す。終わりまで来たら、足りない分は無音で埋めて、残りを出し切る
        private bool Fill(int frames)
        {
            if (_input.Length < frames * _channels)
            {
                Array.Resize(ref _input, frames * _channels);
            }
            while (!_sourceEnded && _inputFrames < frames)
            {
                int n = _source.Read(_input, _inputFrames * _channels, (frames - _inputFrames) * _channels);
                if (n <= 0)
                {
                    _sourceEnded = true;
                }
                _inputFrames += n / _channels;
            }
            if (_inputFrames <= 0)
            {
                return false;
            }
            if (_inputFrames < frames)
            {
                Array.Clear(_input, _inputFrames * _channels, (frames - _inputFrames) * _channels);
            }
            return true;
        }
    }
}
