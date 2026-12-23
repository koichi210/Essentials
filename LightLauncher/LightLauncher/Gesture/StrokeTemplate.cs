using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Text;

namespace LightLauncher.Gesture
{
    /// <summary>
    /// 記録したジェスチャー(右ボタンを押しながら描いた形)と、描いた線がそれに似ているかの判定。
    ///
    /// ・線を等間隔の SampleCount 個の点に取り直し、重心を原点に、重心からの平均の広がりが 1 になるよう縮める
    ///   (大きさ・場所は見ない。縦横の比と向き・描いた順は見る＝ Z と逆から描いた Z、L と 90 度回した L は別物)
    /// ・同じ番号の点どうしの距離の平均が「ずれ」。記録した形(1〜MaxSamples 回分)のどれかとのずれが MatchThreshold 以下なら一致
    /// ・○や□のような閉じた形(描き始めと描き終わりが近い)は、描き始めの場所をずらしても比べる(どこから描き始めてもよい。回る向きは見る)
    /// </summary>
    internal sealed class StrokeTemplate
    {
        /// <summary>取り直す点の数</summary>
        public const int SampleCount = 32;

        /// <summary>何回分まで記録するか</summary>
        public const int MaxSamples = 3;

        /// <summary>ずれがこれ以下なら一致(手描きのばらつきは 0.27 くらいまで、違う形はほとんど 0.5 以上)</summary>
        public const double MatchThreshold = 0.45;

        /// <summary>記録するとき、前に描いた形とのずれがこれ以下なら受け付ける。描き方の幅も覚えられるよう判定よりゆるくし、明らかに別の形だけを断る</summary>
        public const double RecordThreshold = 0.75;

        /// <summary>これより小さい線(外枠の長い辺、物理ピクセル)は見ない(ふつうの右クリックの手ぶれと間違えないように)</summary>
        public const int MinSize = 40;

        /// <summary>描き始めと描き終わりの距離が、外枠の長い辺のこの割合以下なら閉じた形</summary>
        private const double ClosedRatio = 0.3;

        private readonly List<PointF[]> _samples;

        public StrokeTemplate(IEnumerable<PointF[]> samples, bool closed)
        {
            _samples = samples.Where(s => s != null && s.Length == SampleCount).Take(MaxSamples).ToList();
            Closed = closed;
        }

        /// <summary>記録した形(正規化済み)</summary>
        public IReadOnlyList<PointF[]> Samples => _samples;

        /// <summary>閉じた形として記録したか</summary>
        public bool Closed { get; }

        /// <summary>描いた線が記録した形と一致するか。center は線の外枠の真ん中(ランチャーを出す所)</summary>
        public bool Matches(IReadOnlyList<Point> points, out Point center)
        {
            center = Point.Empty;
            double score = Score(points);
            if (score > MatchThreshold)
            {
                return false;
            }
            Rectangle box = Bounds(points);
            center = new Point(box.Left + box.Width / 2, box.Top + box.Height / 2);
            return true;
        }

        /// <summary>記録した形とのずれ(いちばん近いもの)。小さすぎる線・記録が無いときは +∞</summary>
        public double Score(IReadOnlyList<Point> points)
        {
            PointF[] normalized = Normalize(points);
            if (normalized == null || _samples.Count == 0)
            {
                return double.PositiveInfinity;
            }
            return _samples.Min(s => Distance(s, normalized, Closed));
        }

        /// <summary>線を、比べられる形(等間隔 SampleCount 点・重心が原点・平均の広がり 1)にする。点が少ない・小さすぎるときは null</summary>
        public static PointF[] Normalize(IReadOnlyList<Point> points)
        {
            if (points == null || points.Count < 2)
            {
                return null;
            }
            Rectangle box = Bounds(points);
            if (Math.Max(box.Width, box.Height) < MinSize)
            {
                return null;
            }

            double length = 0;
            for (int i = 1; i < points.Count; i++)
            {
                length += Dist(points[i - 1], points[i]);
            }
            if (length <= 0)
            {
                return null;
            }

            // 線に沿って等間隔に取り直す
            var resampled = new PointF[SampleCount];
            double interval = length / (SampleCount - 1);
            resampled[0] = points[0];
            int n = 1;
            double carried = 0;
            double px = points[0].X;
            double py = points[0].Y;
            for (int i = 1; i < points.Count && n < SampleCount - 1; i++)
            {
                double qx = points[i].X;
                double qy = points[i].Y;
                double d = Math.Sqrt((qx - px) * (qx - px) + (qy - py) * (qy - py));
                while (carried + d >= interval && n < SampleCount - 1)
                {
                    double t = (interval - carried) / d;
                    px += (qx - px) * t;
                    py += (qy - py) * t;
                    resampled[n++] = new PointF((float)px, (float)py);
                    d = Math.Sqrt((qx - px) * (qx - px) + (qy - py) * (qy - py));
                    carried = 0;
                }
                carried += d;
                px = qx;
                py = qy;
            }
            while (n < SampleCount)
            {
                resampled[n++] = points[points.Count - 1];
            }

            double cx = resampled.Average(p => p.X);
            double cy = resampled.Average(p => p.Y);
            double spread = Math.Sqrt(resampled.Average(p => (p.X - cx) * (p.X - cx) + (p.Y - cy) * (p.Y - cy)));
            if (spread <= 0)
            {
                return null;
            }
            return resampled.Select(p => new PointF((float)((p.X - cx) / spread), (float)((p.Y - cy) / spread))).ToArray();
        }

        /// <summary>閉じた形か(描き始めと描き終わりが近い)</summary>
        public static bool IsClosed(IReadOnlyList<Point> points)
        {
            if (points == null || points.Count < 2)
            {
                return false;
            }
            Rectangle box = Bounds(points);
            return Dist(points[0], points[points.Count - 1]) <= Math.Max(box.Width, box.Height) * ClosedRatio;
        }

        /// <summary>ほぼまっすぐな線か(ふつうの右ドラッグと間違えやすいので、記録するときに注意を出す)</summary>
        public static bool LooksStraight(IReadOnlyList<Point> points)
        {
            if (points == null || points.Count < 2)
            {
                return false;
            }
            double length = 0;
            for (int i = 1; i < points.Count; i++)
            {
                length += Dist(points[i - 1], points[i]);
            }
            double direct = Dist(points[0], points[points.Count - 1]);
            return direct > 0 && length / direct < 1.15;
        }

        /// <summary>同じ番号の点どうしの距離の平均。閉じた形は b の描き始めをずらした中でいちばん近いもの</summary>
        public static double Distance(PointF[] a, PointF[] b, bool closed)
        {
            double best = Mean(a, b, 0);
            if (closed)
            {
                // 閉じた形の最後の点は最初の点とほぼ同じ所なので、最後の1点を除いた輪でずらす
                for (int shift = 1; shift < SampleCount - 1; shift++)
                {
                    best = Math.Min(best, Mean(a, b, shift));
                }
            }
            return best;
        }

        private static double Mean(PointF[] a, PointF[] b, int shift)
        {
            int ring = SampleCount - 1;
            double sum = 0;
            for (int i = 0; i < SampleCount; i++)
            {
                int j = shift == 0 ? i : (i % ring + shift) % ring;
                double dx = a[i].X - b[j].X;
                double dy = a[i].Y - b[j].Y;
                sum += Math.Sqrt(dx * dx + dy * dy);
            }
            return sum / SampleCount;
        }

        // ---------------------------------------------------------------- 設定ファイルの文字(1回分を "x,y x,y …" の1行に)

        public static string Format(PointF[] sample)
        {
            var sb = new StringBuilder();
            foreach (PointF p in sample)
            {
                if (sb.Length > 0)
                {
                    sb.Append(' ');
                }
                sb.Append(Math.Round(p.X, 3).ToString(CultureInfo.InvariantCulture)).Append(',').Append(Math.Round(p.Y, 3).ToString(CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        /// <summary>Format の逆。読めない・点の数が違うときは null</summary>
        public static PointF[] Parse(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }
            string[] pairs = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (pairs.Length != SampleCount)
            {
                return null;
            }
            var result = new PointF[SampleCount];
            for (int i = 0; i < SampleCount; i++)
            {
                string[] xy = pairs[i].Split(',');
                if (xy.Length != 2
                    || !float.TryParse(xy[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float x)
                    || !float.TryParse(xy[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float y)
                    || float.IsNaN(x) || float.IsNaN(y) || float.IsInfinity(x) || float.IsInfinity(y))
                {
                    return null;
                }
                result[i] = new PointF(x, y);
            }
            return result;
        }

        private static Rectangle Bounds(IReadOnlyList<Point> points)
        {
            int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
            foreach (Point p in points)
            {
                minX = Math.Min(minX, p.X);
                minY = Math.Min(minY, p.Y);
                maxX = Math.Max(maxX, p.X);
                maxY = Math.Max(maxY, p.Y);
            }
            return Rectangle.FromLTRB(minX, minY, maxX, maxY);
        }

        private static double Dist(Point a, Point b)
        {
            double dx = a.X - b.X;
            double dy = a.Y - b.Y;
            return Math.Sqrt(dx * dx + dy * dy);
        }
    }
}
