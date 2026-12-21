using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using OpenCvSharp;

namespace MoviePlayer
{
    /// <summary>
    /// 動画1本をフレーム番号で読むラッパー。
    /// 順方向は読み進めるだけ、逆方向(逆コマ送り・逆再生)は「少し手前から読み直して塊でキャッシュ」して速くする。
    /// 返す Mat はキャッシュが持っている(呼び出し側で Dispose しない・保持し続けない)。UIスレッドから使う前提。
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

        private readonly VideoCapture _capture;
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
        }

        /// <summary>動画を開く。開けなければ InvalidDataException(メッセージは画面に出せる日本語)</summary>
        public static VideoSource Open(string path)
        {
            if (!File.Exists(path))
            {
                throw new InvalidDataException("ファイルが見つかりません: " + path);
            }

            // 日本語パスはバックエンドによって読めないことがあるので、順に試す
            foreach (string candidate in CandidatePaths(path))
            {
                foreach (VideoCaptureAPIs api in new[] { VideoCaptureAPIs.FFMPEG, VideoCaptureAPIs.MSMF })
                {
                    VideoCapture capture = null;
                    try
                    {
                        capture = new VideoCapture(candidate, api);
                        if (capture.IsOpened())
                        {
                            return new VideoSource(path, capture);
                        }
                    }
                    catch (Exception ex) when (ex is OpenCVException || ex is InvalidDataException)
                    {
                        // 次の候補へ
                    }
                    capture?.Dispose();
                }
            }
            throw new InvalidDataException("動画として開けませんでした(対応していない形式か、壊れている可能性があります): " + path);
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

        /// <summary>指定フレームを返す。範囲外は端に寄せる。読めなければ null</summary>
        public Mat GetFrame(int index)
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                index = Math.Max(0, Math.Min(index, FrameCount - 1));
                Mat frame = Fetch(index);
                if (frame != null)
                {
                    Current = index;
                    return frame;
                }
                if (index == 0)
                {
                    return null;
                }
                // 申告より早く終わっている動画。そこを最後のフレームとして読み直す
                FrameCount = index;
            }
            return null;
        }

        private Mat Fetch(int index)
        {
            if (_cache.TryGetValue(index, out Mat hit))
            {
                Touch(index);
                return hit;
            }

            // すぐ先なら読み進める
            if (index >= _next && index - _next <= ForwardSkipLimit)
            {
                while (_next < index)
                {
                    if (!_capture.Grab())
                    {
                        return null;
                    }
                    _next++;
                }
                return ReadNextIntoCache(index);
            }

            // 手前(逆方向)なら、少し前から読み直して塊でキャッシュする。遠い先ならその場所へ飛ぶ
            int start = index < _next ? Math.Max(0, index - _chunk + 1) : index;
            _capture.Set(VideoCaptureProperties.PosFrames, start);
            _next = start;
            Mat result = null;
            for (int i = start; i <= index; i++)
            {
                result = ReadNextIntoCache(i);
                if (result == null)
                {
                    return null;
                }
            }
            return result;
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

        private void Touch(int index)
        {
            if (_lru.First.Value != index)
            {
                _lru.Remove(index);
                _lru.AddFirst(index);
            }
        }

        public void Dispose()
        {
            foreach (Mat mat in _cache.Values)
            {
                mat.Dispose();
            }
            _cache.Clear();
            _lru.Clear();
            _capture.Dispose();
        }
    }
}
