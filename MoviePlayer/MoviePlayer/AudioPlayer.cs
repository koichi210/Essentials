using System;
using System.Runtime.InteropServices;
using NAudio.Wave;

namespace MoviePlayer
{
    /// <summary>
    /// 動画ファイルの音声トラックを鳴らす(Windows標準のMedia Foundationでデコード)。
    /// 鳴らすのは「順方向・等速の再生中」だけ。コマ送り・逆再生・倍速では止める。
    /// 再生位置を時計として返すので、映像側はこれに合わせて音ズレを防ぐ。
    /// </summary>
    internal sealed class AudioPlayer : IDisposable
    {
        private readonly MediaFoundationReader _reader;
        private readonly WaveOutEvent _output;
        private double _startSeconds;

        private AudioPlayer(MediaFoundationReader reader, WaveOutEvent output)
        {
            _reader = reader;
            _output = output;
        }

        /// <summary>音声トラックがあれば開く。無い・デコードできない形式なら null(映像だけで再生する)</summary>
        public static AudioPlayer TryOpen(string path)
        {
            MediaFoundationReader reader = null;
            WaveOutEvent output = null;
            try
            {
                reader = new MediaFoundationReader(path);
                output = new WaveOutEvent { DesiredLatency = 80 };
                output.Init(reader);
                return new AudioPlayer(reader, output);
            }
            catch (Exception ex) when (ex is COMException || ex is InvalidOperationException || ex is System.IO.IOException
                || ex is NAudio.MmException || ex is ArgumentException || ex is NotSupportedException)
            {
                output?.Dispose();
                reader?.Dispose();
                return null;
            }
        }

        public bool IsPlaying => _output.PlaybackState == PlaybackState.Playing;

        /// <summary>鳴らし始めてから実際に聞こえた分を足した、動画内の時刻(秒)</summary>
        public double PlayedSeconds => _startSeconds + (double)_output.GetPosition() / _reader.WaveFormat.AverageBytesPerSecond;

        public float Volume
        {
            get { return _output.Volume; }
            set { _output.Volume = Math.Max(0f, Math.Min(1f, value)); }
        }

        public void Start(double seconds)
        {
            _output.Stop();
            _reader.CurrentTime = TimeSpan.FromSeconds(Math.Max(0, Math.Min(seconds, _reader.TotalTime.TotalSeconds)));
            _startSeconds = _reader.CurrentTime.TotalSeconds;
            _output.Play();
        }

        public void Stop()
        {
            if (_output.PlaybackState != PlaybackState.Stopped)
            {
                _output.Stop();
            }
        }

        public void Dispose()
        {
            _output.Dispose();
            _reader.Dispose();
        }
    }
}
