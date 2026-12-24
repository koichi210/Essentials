using System;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using NAudio.Wave;

namespace MoviePlayer
{
    /// <summary>
    /// 動画ファイルの音声トラックを鳴らす(Windows標準のMedia Foundationでデコード)。順方向の再生中だけ使う。
    /// ・音量は1.0(100%)を超えて増幅できる。速さを変えても音の高さは変わらない
    /// ・再生位置を時計として返すので、映像との音ズレを調べたり、映像側を合わせたりできる
    /// 出力は開いている間ずっと同じものを使い、止めている間は無音を流す(止めて作り直すと、古い再生スレッドと重なることがあるため)。
    /// </summary>
    internal sealed class AudioPlayer : IDisposable
    {
        private readonly MediaFoundationReader _reader;
        private readonly WaveOutEvent _output;
        private readonly Feeder _feeder;
        // 止めたら、出力に残っている音が流れ終わってから出力も休ませる(すぐ休ませると、次に始めたとき古い音が一瞬出る)
        private readonly DispatcherTimer _restTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        private double _startSeconds;
        private double _speed = 1.0;
        private int _startBytes;

        private AudioPlayer(MediaFoundationReader reader, WaveOutEvent output, Feeder feeder)
        {
            _reader = reader;
            _output = output;
            _feeder = feeder;
            _restTimer.Tick += (s, e) =>
            {
                _restTimer.Stop();
                _output.Pause();
            };
        }

        /// <summary>音声トラックがあれば開く。無い・デコードできない形式なら null(映像だけで再生する)</summary>
        public static AudioPlayer TryOpen(string path)
        {
            MediaFoundationReader reader = null;
            WaveOutEvent output = null;
            try
            {
                reader = new MediaFoundationReader(path);
                output = new WaveOutEvent { DesiredLatency = 120 };
                var feeder = new Feeder(reader);
                output.Init(feeder);
                return new AudioPlayer(reader, output, feeder);
            }
            catch (Exception ex) when (ex is COMException || ex is InvalidOperationException || ex is System.IO.IOException
                || ex is NAudio.MmException || ex is ArgumentException || ex is NotSupportedException)
            {
                output?.Dispose();
                reader?.Dispose();
                return null;
            }
        }

        /// <summary>鳴っている間 true。音声が最後まで流れ終わったら false</summary>
        public bool IsPlaying => _feeder.Active && !(_feeder.EndBytes is int end && Since(end) >= 0);

        /// <summary>いま聞こえている音の、動画内の時刻(秒)</summary>
        public double PlayedSeconds
        {
            get { return _startSeconds + (double)Since(_startBytes) / _output.OutputWaveFormat.AverageBytesPerSecond * _speed; }
        }

        /// <summary>音量。1.0 = 元のまま、2.0 = 2倍</summary>
        public float Volume
        {
            get { return _feeder.Gain; }
            set { _feeder.Gain = Math.Max(0f, value); }
        }

        /// <summary>
        /// seconds の位置から鳴らす。出力にはすでに少し先の分まで音が渡っているので、聞こえ始めるまでに遅れがある。
        /// followClock = true なら、その遅れの分だけ先の音から始める(先に進んでいる映像に、音のほうを合わせるとき)
        /// </summary>
        public void Start(double seconds, double speed, bool followClock)
        {
            _restTimer.Stop();
            double latency = followClock
                ? (double)-Since(_feeder.WrittenBytes) / _output.OutputWaveFormat.AverageBytesPerSecond * speed
                : 0;
            double from = Math.Max(0, Math.Min(seconds + Math.Max(0, latency), _reader.TotalTime.TotalSeconds));
            _startBytes = _feeder.Begin(from, speed);
            _startSeconds = from;
            _speed = speed;
            _output.Play();
        }

        /// <summary>
        /// 鳴らしたまま、音の位置を少しだけずらす(正 = 先へ飛ばす、負 = 無音をはさんで待つ)。
        /// 位置の指定し直し(Start)は読み込みに時間がかかり、また遅れてしまうので、小さなずれはこちらで直す
        /// </summary>
        public void Shift(double seconds)
        {
            _startSeconds += seconds;
            _feeder.Shift(seconds, _speed);
        }

        public void Stop()
        {
            if (_feeder.Active)
            {
                _feeder.Silence();
                _restTimer.Start();
            }
        }

        public void Dispose()
        {
            _restTimer.Stop();
            _feeder.Silence();
            _output.Dispose();
            _reader.Dispose();
        }

        // 出力が bytes の所まで流し終えてから何バイト進んだか。位置は32ビットで一周するので、差で比べる
        private int Since(int bytes)
        {
            return unchecked((int)_output.GetPosition() - bytes);
        }

        /// <summary>出力へ音を渡す係。渡した量を数え、止めている間は無音を渡す(再生スレッドから呼ばれるので lock で守る)</summary>
        private sealed class Feeder : IWaveProvider
        {
            private readonly object _gate = new object();
            private readonly MediaFoundationReader _reader;
            private readonly TempoSampleProvider _tempo;
            private readonly GainSampleProvider _gain;
            private readonly IWaveProvider _pcm;
            private bool _active;
            private int _written;
            private int? _end;
            private int _silenceBytes;
            private int _skipSamples;
            private readonly ISampleProvider _source;
            private readonly float[] _skipped = new float[4096];

            public Feeder(MediaFoundationReader reader)
            {
                _reader = reader;
                _source = reader.ToSampleProvider();
                _tempo = new TempoSampleProvider(_source);
                _gain = new GainSampleProvider(_tempo);
                _pcm = _gain.ToWaveProvider16();
            }

            public WaveFormat WaveFormat => _pcm.WaveFormat;
            public bool Active { get { lock (_gate) { return _active; } } }
            public int WrittenBytes { get { lock (_gate) { return _written; } } }
            public int? EndBytes { get { lock (_gate) { return _end; } } }

            public float Gain
            {
                get { return _gain.Gain; }
                set { _gain.Gain = value; }
            }

            /// <summary>読む位置と速さを変えて流し始める。流し始める時点の、出力への累計バイト数を返す</summary>
            public int Begin(double seconds, double speed)
            {
                lock (_gate)
                {
                    _reader.CurrentTime = TimeSpan.FromSeconds(seconds);
                    _tempo.Reset(speed);
                    _silenceBytes = 0;
                    _skipSamples = 0;
                    _end = null;
                    _active = true;
                    return _written;
                }
            }

            public void Shift(double seconds, double speed)
            {
                lock (_gate)
                {
                    if (seconds > 0)
                    {
                        _skipSamples += (int)(seconds * _source.WaveFormat.SampleRate) * _source.WaveFormat.Channels;
                    }
                    else
                    {
                        _silenceBytes += (int)(-seconds / speed * WaveFormat.SampleRate) * WaveFormat.BlockAlign;
                    }
                }
            }

            public void Silence()
            {
                lock (_gate)
                {
                    _active = false;
                }
            }

            public int Read(byte[] buffer, int offset, int count)
            {
                lock (_gate)
                {
                    int n = 0;
                    if (_active && _silenceBytes > 0)
                    {
                        n = Math.Min(count, _silenceBytes);
                        Array.Clear(buffer, offset, n);
                        _silenceBytes -= n;
                    }
                    while (_active && _skipSamples > 0)
                    {
                        int skipped = _source.Read(_skipped, 0, Math.Min(_skipped.Length, _skipSamples));
                        _skipSamples = skipped > 0 ? _skipSamples - skipped : 0;
                    }
                    while (_active && _end == null && n < count)
                    {
                        int read = _pcm.Read(buffer, offset + n, count - n);
                        n += read;
                        if (read == 0)
                        {
                            _end = unchecked(_written + n);
                        }
                    }
                    Array.Clear(buffer, offset + n, count - n);
                    _written = unchecked(_written + count);
                    return count;
                }
            }
        }
    }
}
