using System;
using System.Collections.Generic;
using System.Drawing;

namespace LightLauncher.Gesture
{
    /// <summary>
    /// 右ボタンを押しながら描いた線が「時計回りの円」かを判定する(画面の座標は下向きが +y)。
    /// 線の外枠の真ん中から見た向きの変化を足していき、時計回りに 300 度以上回っていれば円とみなす。
    /// 小さすぎる・細長すぎる・行ったり来たりしている線は円にしない(ふつうの右ドラッグと間違えないように)。
    /// </summary>
    internal static class CircleRecognizer
    {
        /// <summary>円とみなす最小の大きさ(外枠の短い辺、物理ピクセル)</summary>
        public const int MinDiameter = 40;

        /// <summary>外枠の長い辺÷短い辺がこれより大きいと細長すぎる</summary>
        public const double MaxAspect = 3.0;

        /// <summary>これ以上(時計回りに)回っていれば円</summary>
        public const double MinSweepDegrees = 300;

        /// <summary>反時計回りに戻った分の合計がこれを超えたら、円ではなく行ったり来たり</summary>
        public const double MaxBackDegrees = 90;

        public static bool IsClockwiseCircle(IReadOnlyList<Point> points, out Point center)
        {
            center = Point.Empty;
            if (points == null || points.Count < 8)
            {
                return false;
            }

            int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
            foreach (Point p in points)
            {
                minX = Math.Min(minX, p.X);
                minY = Math.Min(minY, p.Y);
                maxX = Math.Max(maxX, p.X);
                maxY = Math.Max(maxY, p.Y);
            }
            int width = maxX - minX;
            int height = maxY - minY;
            int shortSide = Math.Min(width, height);
            if (shortSide < MinDiameter || Math.Max(width, height) > shortSide * MaxAspect)
            {
                return false;
            }

            double cx = (minX + maxX) / 2.0;
            double cy = (minY + maxY) / 2.0;
            // 真ん中のすぐ近くを通る点は向きが暴れるので数えない
            double minRadius = shortSide * 0.2;

            double forward = 0;
            double back = 0;
            double? previous = null;
            foreach (Point p in points)
            {
                double dx = p.X - cx;
                double dy = p.Y - cy;
                if (Math.Sqrt(dx * dx + dy * dy) < minRadius)
                {
                    continue;
                }
                double angle = Math.Atan2(dy, dx);
                if (previous.HasValue)
                {
                    double delta = angle - previous.Value;
                    while (delta > Math.PI)
                    {
                        delta -= 2 * Math.PI;
                    }
                    while (delta <= -Math.PI)
                    {
                        delta += 2 * Math.PI;
                    }
                    // 画面の座標(下向きが +y)では角度が増える向きが時計回り
                    if (delta >= 0)
                    {
                        forward += delta;
                    }
                    else
                    {
                        back -= delta;
                    }
                }
                previous = angle;
            }

            double forwardDegrees = forward * 180 / Math.PI;
            double backDegrees = back * 180 / Math.PI;
            if (forwardDegrees - backDegrees < MinSweepDegrees || backDegrees > MaxBackDegrees)
            {
                return false;
            }
            center = new Point((int)Math.Round(cx), (int)Math.Round(cy));
            return true;
        }
    }
}
