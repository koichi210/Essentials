using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using OpenCvSharp;

namespace MoviePlayer
{
    /// <summary>
    /// 動画1本をフレーム番号で読むラッパー。
    /// 順方向は読み進めるだけ、逆方向(逆コマ送り・逆再生)は「少し手前から読み直して塊でキャッシュ」して速くする。
    /// 再生中は専用スレッドが先読みするので、重い動画(4K)でも画面を止めずに表示できる。
    /// フレーム(Mat)はキャッシュが持っているので、UseFrame などの中でだけ使う(外へ持ち出さない・Dispose しない)。
    /// </summary>
    internal sealed class VideoSource : IDisposable
    {
        // 対応する拡張子(OpenCV同梱のFFmpegで読めるもの)
        public static readonly string[] Extensions =
        {
            ".mp4", ".m4v", ".mov", ".mpg", ".mpeg", ".avi", ".mkv", ".wmv", ".webm",
            ".flv", ".ts", ".m2ts", ".mts", ".3gp", ".vob", ".ogv", ".asf",
        };

        private const long CacheBytesLimit = 384L * 1024 * 1024;
        private const int ForwardSkipLimit = 30;
        private const int BackwardChunk = 24;

        private const int MaxReadAhead = 16;

        private readonly VideoCapture _capture;
        // _decodeLock: VideoCapture と _next を守る(読み込み中は持ち続ける)。
        // _cacheLock: キャッシュの出し入れと、フレームを使っている間を守る(短時間だけ持つ)。
        // 両方取るときは必ず _decodeLock → _cacheLock の順
        private readonly object _decodeLock = new object();
        private readonly object _cacheLock = new object();
        private readonly Dictionary<int, Mat> _cache = new Dictionary<int, Mat>();
        private readonly LinkedList<int> _lru = new LinkedList<int>(); // 先頭が最近使ったもの
        private readonly int _cacheCapacity;
        private readonly int _chunk;
        // キャプチャが次に返すフレームの番号
        private int _next;

        public string Path { get; }
        public int Width { get; private set; }
        public int Height { get; private set; }
        public double Fps { get; }
        /// <summary>フレーム数。ファイルの申告値で、読んでみて足りなければ小さくなる</summary>
        public int FrameCount { get; private set; }
        /// <summary>いま見せているフレームの番号</summary>
        public int Current { get; private set; }
        /// <summary>GPUでデコードしているか</summary>
        public bool HardwareDecoding { get; }

        // 先読みスレッド(再生中だけ動く)
        private readonly Thread _prefetchThread;
        private readonly AutoResetEvent _prefetchWake = new AutoResetEvent(false);
        private volatile bool _disposed;
        private volatile int _prefetchDirection; // 0=止める, 1=順方向, -1=逆方向
        private volatile int _prefetchTarget;

        public static bool IsSupported(string path)
        {
            string ext = System.IO.Path.GetExtension(path);
            return Array.Exists(Extensions, e => string.Equals(e, ext, StringComparison.OrdinalIgnoreCase));
        }

        private VideoSource(string path, VideoCapture capture)
        {
            Path = path;
            _capture = capture;
            double fps = capture.Get(VideoCaptureProperties.Fps);
            Fps = fps > 0.1 && fps < 1000 ? fps : 30.0;
            HardwareDecoding = capture.Get(VideoCaptureProperties.HwAcceleration) > 0;
            FrameCount = (int)Math.Max(0, capture.Get(VideoCaptureProperties.FrameCount));

            // 画角は申告値ではなく、実際に読めた1枚目で決める(スマホ動画の回転を反映した後の大きさになる)
            Mat first = ReadNextIntoCache(null);
            if (first == null)
            {
                throw new InvalidDataException("最初のフレームを読めませんでした。");
            }
            Width = first.Width;
            Height = first.Height;

            long frameBytes = Math.Max(1L, (long)Width * Height * 3);
            _cacheCapacity = (int)Math.Max(3, Math.Min(240, CacheBytesLimit / frameBytes));
            _chunk = Math.Max(1, Math.Min(BackwardChunk, _cacheCapacity - 1));

            if (FrameCount <= 0)
            {
                FrameCount = CountFrames();
            }
            Current = 0;

            _prefetchThread = new Thread(PrefetchLoop) { IsBackground = true, Name = "MoviePlayer-Prefetch" };
            _prefetchThread.Start();
        }

        /// <summary>
        /// 動画を開く。開けなければ InvalidDataException(メッセージは画面に出せる日本語)。
        /// 大きい動画(フルHD超え)は、CPUデコードとGPUデコードを実際に少し読んで比べ、速いほうを使う
        /// (GPUは読み出しの転送が重く、CPUのほうが速いこともあるため)。
        /// </summary>
        public static VideoSource Open(string path)
        {
            if (!File.Exists(path))
            {
                throw new InvalidDataException("ファイルが見つかりません: " + path);
            }

            // 日本語パスはバックエンドによって読めないことがあるので、順に試す
            foreach (string candidate in CandidatePaths(path))
            {
                VideoSource cpu = TryOpen(path, candidate, VideoCaptureAPIs.FFMPEG, false)
                    ?? TryOpen(path, candidate, VideoCaptureAPIs.MSMF, false);
                if (cpu == null)
                {
                    continue;
                }
                if ((long)cpu.Width * cpu.Height <= 1920L * 1080 || cpu.FrameCount < 16)
                {
                    return cpu;
                }

                double cpuFps = cpu.MeasureDecodeFps();
                if (cpuFps >= cpu.Fps * 1.5)
                {
                    return cpu; // 余裕で間に合うのでCPUのまま
                }
                VideoSource gpu = TryOpen(path, candidate, VideoCaptureAPIs.FFMPEG, true);
                if (gpu != null && gpu.HardwareDecoding && gpu.MeasureDecodeFps() > cpuFps * 1.15)
                {
                    cpu.Dispose();
                    return gpu;
                }
                gpu?.Dispose();
                return cpu;
            }
            throw new InvalidDataException("動画として開けませんでした(対応していない形式か、壊れている可能性があります): " + path);
        }

        private static VideoSource TryOpen(string path, string candidate, VideoCaptureAPIs api, bool hardware)
        {
            VideoCapture capture = null;
            try
            {
                capture = hardware
                    ? new VideoCapture(candidate, api, new[]
                    {
                        (int)VideoCaptureProperties.HwAcceleration, (int)VideoAccelerationType.Any,
                    })
                    : new VideoCapture(candidate, api);
                if (capture.IsOpened())
                {
                    return new VideoSource(path, capture);
                }
            }
            catch (Exception ex) when (ex is OpenCVException || ex is InvalidDataException)
            {
                // 開けなかった(GPUデコードで1枚目が読めない動画などは、呼び出し側がCPUで開き直す)
            }
            capture?.Dispose();
            return null;
        }

        /// <summary>先頭の数フレームを読んで、1秒あたり何フレーム読めるかを測る(測ったあとは先頭に戻す)</summary>
        private double MeasureDecodeFps()
        {
            const int Count = 10;
            UseFrame(0, f => { });
            var clock = System.Diagnostics.Stopwatch.StartNew();
            int read = 0;
            for (int i = 1; i <= Count; i++)
            {
                if (!UseFrame(i, f => { }))
                {
                    break;
                }
                read++;
            }
            double seconds = clock.Elapsed.TotalSeconds;
            UseFrame(0, f => { });
            return read > 0 && seconds > 0 ? read / seconds : 0;
        }

        private static IEnumerable<string> CandidatePaths(string path)
        {
            yield return path;
            bool ascii = true;
            foreach (char c in path)
            {
                if (c > 127)
                {
                    ascii = false;
                    break;
                }
            }
            if (!ascii)
            {
                // 8.3形式の短い名前(ASCIIだけ)で読み直す。8.3名が無効なドライブでは元のパスと同じになる
                var sb = new StringBuilder(512);
                if (GetShortPathName(path, sb, sb.Capacity) > 0 && sb.ToString() != path)
                {
                    yield return sb.ToString();
                }
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int GetShortPathName(string longPath, StringBuilder shortPath, int bufferSize);

        /// <summary>申告値が無い動画のフレーム数を、最後まで読み進めて数える(先頭に戻す)</summary>
        private int CountFrames()
        {
            int count = _next;
            while (_capture.Grab())
            {
                count++;
            }
            _capture.Set(VideoCaptureProperties.PosFrames, 0);
            _next = 0;
            return Math.Max(1, count);
        }

        // *******************************************************************************
        // 画面側から使う入口

        /// <summary>
        /// 指定フレームを(必要なら読み込んで)use に渡す。範囲外は端に寄せる。読めなければ false。
        /// コマ送り・シーク・キャプチャ用。読み込み中の先読みスレッドとは順番に待ち合う。
        /// </summary>
        public bool UseFrame(int index, Action<Mat> use)
        {
            lock (_decodeLock)
            {
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    index = Math.Max(0, Math.Min(index, FrameCount - 1));
                    if (Fetch(index) && UseCached(index, use))
                    {
                        return true;
                    }
                    if (index == 0)
                    {
                        return false;
                    }
                    // 申告より早く終わっている動画。そこを最後のフレームとして読み直す
                    FrameCount = index;
                }
                return false;
            }
        }

        /// <summary>
        /// 再生中の表示用。待たずに、キャッシュにある「target を超えない最新のフレーム」(逆方向なら「target 以上で最も小さいもの」)を
        /// 表示済みの番号より先にあるときだけ use に渡す。渡せたら true。
        /// </summary>
        public bool TryUseLatest(int target, int direction, Action<Mat> use)
        {
            lock (_cacheLock)
            {
                int displayed = Current;
                int found = -1;
                for (int step = 0; step <= 120; step++)
                {
                    int i = target - direction * step;
                    if (direction > 0 ? i <= displayed : i >= displayed)
                    {
                        break;
                    }
                    if (i >= 0 && i < FrameCount && _cache.ContainsKey(i))
                    {
                        found = i;
                        break;
                    }
                }
                if (found < 0)
                {
                    return false;
                }
                use(_cache[found]);
                Current = found;
                return true;
            }
        }

        private bool UseCached(int index, Action<Mat> use)
        {
            lock (_cacheLock)
            {
                if (!_cache.TryGetValue(index, out Mat mat))
                {
                    return false;
                }
                use(mat);
                Current = index;
                return true;
            }
        }

        /// <summary>別の仕組み(MediaElement)で再生している間の、いまのフレーム番号を知らせる(表示のための記録)</summary>
        public void MarkCurrent(int index)
        {
            lock (_cacheLock)
            {
                Current = Math.Max(0, Math.Min(index, FrameCount - 1));
            }
        }

        /// <summary>再生中の先読みを始める/目標フレームを更新する(direction=0で止める)</summary>
        public void SetPrefetch(int direction, int target)
        {
            _prefetchTarget = target;
            _prefetchDirection = direction;
            _prefetchWake.Set();
        }

        // *******************************************************************************
        // 読み込み(_decodeLock を持った状態で呼ぶ)

        private bool Fetch(int index)
        {
            if (IsCached(index, touch: true))
            {
                return true;
            }

            // すぐ先なら読み進める
            if (index >= _next && index - _next <= ForwardSkipLimit)
            {
                while (_next < index)
                {
                    if (!_capture.Grab())
                    {
                        return false;
                    }
                    _next++;
                }
                return ReadNextIntoCache(index) != null;
            }

            // 手前(逆方向)なら、少し前から読み直して塊でキャッシュする。遠い先ならその場所へ飛ぶ
            int start = index < _next ? Math.Max(0, index - _chunk + 1) : index;
            return DecodeRange(start, index);
        }

        /// <summary>start へ飛んで end まで読み、キャッシュに入れる</summary>
        private bool DecodeRange(int start, int end)
        {
            _capture.Set(VideoCaptureProperties.PosFrames, start);
            _next = start;
            for (int i = start; i <= end; i++)
            {
                if (ReadNextIntoCache(i) == null)
                {
                    return false;
                }
            }
            return true;
        }

        private bool IsCached(int index, bool touch)
        {
            lock (_cacheLock)
            {
                if (!_cache.ContainsKey(index))
                {
                    return false;
                }
                if (touch)
                {
                    Touch(index);
                }
                return true;
            }
        }

        private Mat ReadNextIntoCache(int? expectedIndex)
        {
            var mat = new Mat();
            if (!_capture.Read(mat) || mat.Empty())
            {
                mat.Dispose();
                return null;
            }
            int index = _next++;
            if (expectedIndex.HasValue && expectedIndex.Value != index)
            {
                mat.Dispose();
                return null;
            }
            AddToCache(index, mat);
            return mat;
        }

        private void AddToCache(int index, Mat mat)
        {
            lock (_cacheLock)
            {
                if (_cache.TryGetValue(index, out Mat old))
                {
                    old.Dispose();
                    _lru.Remove(index);
                }
                _cache[index] = mat;
                _lru.AddFirst(index);
                while (_cache.Count > _cacheCapacity && _lru.Count > 1)
                {
                    int victim = _lru.Last.Value;
                    _lru.RemoveLast();
                    _cache[victim].Dispose();
                    _cache.Remove(victim);
                }
            }
        }

        // _cacheLock を持った状態で呼ぶ
        private void Touch(int index)
        {
            if (_lru.First.Value != index)
            {
                _lru.Remove(index);
                _lru.AddFirst(index);
            }
        }

        // *******************************************************************************
        // 先読みスレッド

        private void PrefetchLoop()
        {
            while (!_disposed)
            {
                int direction = _prefetchDirection;
                if (direction == 0)
                {
                    _prefetchWake.WaitOne(100);
                    continue;
                }
                bool worked;
                lock (_decodeLock)
                {
                    worked = !_disposed && PrefetchStep(direction, _prefetchTarget);
                }
                if (!worked)
                {
                    // 先まで読み終えている。目標が動くまで少し待つ
                    _prefetchWake.WaitOne(2);
                }
            }
        }

        /// <summary>先読みを1単位(数フレーム)進める。やることが無ければ false</summary>
        private bool PrefetchStep(int direction, int target)
        {
            int ahead = Math.Min(MaxReadAhead, Math.Max(1, _cacheCapacity / 2));
            target = Math.Max(0, Math.Min(target, FrameCount - 1));
            try
            {
                return direction > 0 ? PrefetchForward(target, ahead) : PrefetchBackward(target, ahead);
            }
            catch (OpenCVException)
            {
                _prefetchDirection = 0;
                return false;
            }
        }

        private bool PrefetchForward(int target, int ahead)
        {
            if (_next < target || (_next > target && !IsCached(target, touch: false)))
            {
                // 遅れている(または目標が戻った)。近ければ読み捨てて、遠ければ飛んで、目標に追いつく
                if (_next < target && target - _next <= ForwardSkipLimit)
                {
                    for (int n = 0; n < 4 && _next < target; n++)
                    {
                        if (!_capture.Grab())
                        {
                            EndAt(_next);
                            return false;
                        }
                        _next++;
                    }
                    return true;
                }
                _capture.Set(VideoCaptureProperties.PosFrames, target);
                _next = target;
                return true;
            }

            if (_next <= target + ahead && _next < FrameCount)
            {
                if (ReadNextIntoCache(null) == null)
                {
                    EndAt(_next);
                    return false;
                }
                return true;
            }
            return false;
        }

        private bool PrefetchBackward(int target, int ahead)
        {
            int need = Math.Max(0, target - ahead);
            int lowest = IsCached(target, touch: false) ? target : target + 1;
            while (lowest - 1 >= need && IsCached(lowest - 1, touch: false))
            {
                lowest--;
            }
            if (lowest <= need)
            {
                return false;
            }
            int end = Math.Min(lowest - 1, FrameCount - 1);
            int start = Math.Max(0, end - Math.Max(1, Math.Min(12, _cacheCapacity / 2)) + 1);
            return DecodeRange(start, end);
        }

        // 申告より早く動画が終わっていたとき、ここを終端にする
        private void EndAt(int count)
        {
            if (count > 0 && count < FrameCount)
            {
                FrameCount = count;
            }
        }

        public void Dispose()
        {
            _disposed = true;
            _prefetchDirection = 0;
            _prefetchWake.Set();
            _prefetchThread?.Join();
            lock (_decodeLock)
            {
                lock (_cacheLock)
                {
                    foreach (Mat mat in _cache.Values)
                    {
                        mat.Dispose();
                    }
                    _cache.Clear();
                    _lru.Clear();
                }
                _capture.Dispose();
            }
            _prefetchWake.Dispose();
        }
    }
}
