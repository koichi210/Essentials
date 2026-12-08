using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using LightLauncher.Gesture;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LightLauncher.Tests
{
    /// <summary>「右ボタンを押しながら時計回りの円」の判定と、右ボタンの見張り役のテスト</summary>
    [TestClass]
    public class GestureTests
    {
        // 画面の座標(下向きが +y)で、右端から始めて turns 周する円。clockwise=false なら反時計回り
        private static List<Point> CirclePoints(int cx, int cy, int rx, int ry, double turns, bool clockwise, double startDegrees = 0, int steps = 48, int noise = 0)
        {
            var random = new Random(1);
            var points = new List<Point>();
            int count = (int)(steps * turns);
            for (int i = 0; i <= count; i++)
            {
                double a = (startDegrees + (clockwise ? 1 : -1) * 360.0 * i / steps) * Math.PI / 180;
                int jx = noise == 0 ? 0 : random.Next(-noise, noise + 1);
                int jy = noise == 0 ? 0 : random.Next(-noise, noise + 1);
                points.Add(new Point(cx + (int)Math.Round(rx * Math.Cos(a)) + jx, cy + (int)Math.Round(ry * Math.Sin(a)) + jy));
            }
            return points;
        }

        // ---------------------------------------------------------------- 円の判定

        [TestMethod]
        public void ClockwiseCircle_IsRecognized_WithItsCenter()
        {
            Assert.IsTrue(CircleRecognizer.IsClockwiseCircle(CirclePoints(500, 400, 80, 80, 1.0, true), out Point center));
            Assert.AreEqual(500, center.X, 2);
            Assert.AreEqual(400, center.Y, 2);
        }

        [TestMethod]
        public void HandDrawnCircles_AreRecognized()
        {
            Assert.IsTrue(CircleRecognizer.IsClockwiseCircle(CirclePoints(300, 300, 120, 70, 1.0, true), out _), "横長");
            Assert.IsTrue(CircleRecognizer.IsClockwiseCircle(CirclePoints(300, 300, 60, 60, 0.9, true, startDegrees: 200), out _), "少し足りない(324度)・上から");
            Assert.IsTrue(CircleRecognizer.IsClockwiseCircle(CirclePoints(300, 300, 70, 70, 1.6, true), out _), "回りすぎ");
            Assert.IsTrue(CircleRecognizer.IsClockwiseCircle(CirclePoints(300, 300, 70, 70, 1.0, true, noise: 6), out _), "手ぶれ");
        }

        [TestMethod]
        public void CounterClockwiseCircle_IsNot()
        {
            Assert.IsFalse(CircleRecognizer.IsClockwiseCircle(CirclePoints(500, 400, 80, 80, 1.0, false), out _));
        }

        [TestMethod]
        public void HalfCircle_SmallCircle_Line_AndZigzag_AreNot()
        {
            Assert.IsFalse(CircleRecognizer.IsClockwiseCircle(CirclePoints(300, 300, 80, 80, 0.5, true), out _), "半円");
            Assert.IsFalse(CircleRecognizer.IsClockwiseCircle(CirclePoints(300, 300, 12, 12, 1.0, true), out _), "小さすぎ");
            Assert.IsFalse(CircleRecognizer.IsClockwiseCircle(CirclePoints(300, 300, 200, 30, 1.0, true), out _), "細長すぎ");
            Assert.IsFalse(CircleRecognizer.IsClockwiseCircle(Enumerable.Range(0, 30).Select(i => new Point(100 + i * 10, 200)).ToList(), out _), "まっすぐ");
            var zigzag = CirclePoints(300, 300, 80, 80, 0.5, true).Concat(CirclePoints(300, 300, 80, 80, 0.5, false, startDegrees: 180)).Concat(CirclePoints(300, 300, 80, 80, 0.9, true)).ToList();
            Assert.IsFalse(CircleRecognizer.IsClockwiseCircle(zigzag, out _), "行ったり来たり");
            Assert.IsFalse(CircleRecognizer.IsClockwiseCircle(new List<Point>(), out _), "点なし");
        }

        // ---------------------------------------------------------------- 右ボタンの見張り役

        private static (HookVerdict Verdict, GestureEffect Effect) Down(GestureTracker t, Point p, long time, bool allowed = true)
        {
            HookVerdict v = t.OnRightDown(p, time, allowed, out GestureEffect e);
            return (v, e);
        }

        private static (HookVerdict Verdict, GestureEffect Effect) Up(GestureTracker t, Point p, long time)
        {
            HookVerdict v = t.OnRightUp(p, time, out GestureEffect e);
            return (v, e);
        }

        [TestMethod]
        public void PlainRightClick_IsHeldThenReplayed()
        {
            var t = new GestureTracker();
            Assert.AreEqual(HookVerdict.Swallow, Down(t, new Point(10, 10), 0).Verdict);
            Assert.AreEqual(HookVerdict.Pass, t.OnMove(new Point(12, 11), 20, out _), "動きは止めない");
            var up = Up(t, new Point(12, 11), 80);
            Assert.AreEqual(HookVerdict.Swallow, up.Verdict);
            Assert.IsInstanceOfType(up.Effect, typeof(ReplayClick));
            Assert.IsFalse(t.NeedsTick);
        }

        [TestMethod]
        public void LongPressWithoutMoving_IsHandedToTheApp()
        {
            var t = new GestureTracker();
            Down(t, new Point(10, 10), 1000);
            Assert.IsTrue(t.NeedsTick);
            Assert.IsNull(t.OnTick(1000 + GestureTracker.HoldTimeoutMs - 1));
            Assert.IsInstanceOfType(t.OnTick(1000 + GestureTracker.HoldTimeoutMs), typeof(ReplayDown));
            Assert.IsFalse(t.NeedsTick);
            // そのあとの動き・離すのはアプリへそのまま
            Assert.AreEqual(HookVerdict.Pass, t.OnMove(new Point(200, 200), 1600, out _));
            var up = Up(t, new Point(200, 200), 1700);
            Assert.AreEqual(HookVerdict.Pass, up.Verdict);
            Assert.IsNull(up.Effect);
        }

        [TestMethod]
        public void ClockwiseCircle_TriggersAndNothingReachesTheApp()
        {
            var t = new GestureTracker();
            List<Point> circle = CirclePoints(400, 300, 70, 70, 1.0, true);
            Assert.AreEqual(HookVerdict.Swallow, Down(t, circle[0], 0).Verdict);
            long time = 0;
            foreach (Point p in circle.Skip(1))
            {
                time += 8;
                t.OnMove(p, time, out _);
                Assert.IsNull(t.OnTick(time), "動かしているので長押しにはならない");
            }
            var up = Up(t, circle[^1], time + 10);
            Assert.AreEqual(HookVerdict.Swallow, up.Verdict);
            var triggered = up.Effect as Triggered;
            Assert.IsNotNull(triggered);
            Assert.AreEqual(400, triggered.Center.X, 3);
            Assert.AreEqual(300, triggered.Center.Y, 3);
        }

        [TestMethod]
        public void DragThatIsNotACircle_IsReplayedAsADrag()
        {
            var t = new GestureTracker();
            Down(t, new Point(100, 100), 0);
            for (int i = 1; i <= 20; i++)
            {
                t.OnMove(new Point(100 + i * 10, 100), i * 10, out _);
            }
            var up = Up(t, new Point(300, 100), 300);
            Assert.AreEqual(HookVerdict.Swallow, up.Verdict);
            Assert.AreEqual(new ReplayDrag(new Point(100, 100), new Point(300, 100)), up.Effect);
        }

        [TestMethod]
        public void CounterClockwise_IsReplayedAsADrag()
        {
            var t = new GestureTracker();
            List<Point> circle = CirclePoints(400, 300, 70, 70, 1.0, false);
            Down(t, circle[0], 0);
            foreach (Point p in circle.Skip(1))
            {
                t.OnMove(p, 10, out _);
            }
            Assert.IsInstanceOfType(Up(t, circle[^1], 20).Effect, typeof(ReplayDrag));
        }

        [TestMethod]
        public void NotAllowed_PassesEverything()
        {
            var t = new GestureTracker();
            var down = Down(t, new Point(10, 10), 0, allowed: false);
            Assert.AreEqual(HookVerdict.Pass, down.Verdict);
            Assert.IsFalse(t.NeedsTick);
            foreach (Point p in CirclePoints(400, 300, 70, 70, 1.0, true))
            {
                Assert.AreEqual(HookVerdict.Pass, t.OnMove(p, 10, out _));
            }
            var up = Up(t, new Point(470, 300), 20);
            Assert.AreEqual(HookVerdict.Pass, up.Verdict);
            Assert.IsNull(up.Effect);
        }

        [TestMethod]
        public void UpWithoutDown_Passes_AndAMissedUpIsForgotten()
        {
            var t = new GestureTracker();
            Assert.AreEqual(HookVerdict.Pass, Up(t, new Point(1, 1), 0).Verdict);

            // 離したのを見落としたまま、次に押された → 前のは忘れて新しく始める
            Down(t, new Point(10, 10), 0);
            t.OnMove(new Point(100, 100), 10, out _);
            Assert.AreEqual(HookVerdict.Swallow, Down(t, new Point(50, 50), 100).Verdict);
            Assert.IsInstanceOfType(Up(t, new Point(50, 50), 150).Effect, typeof(ReplayClick));

            // 描いている途中で長く放置 → 忘れる(時計も止まる)
            Down(t, new Point(10, 10), 0);
            t.OnMove(new Point(100, 100), 10, out _);
            Assert.IsNull(t.OnTick(GestureTracker.StaleMs));
            Assert.IsFalse(t.NeedsTick);
            Assert.AreEqual(HookVerdict.Pass, Up(t, new Point(100, 100), GestureTracker.StaleMs + 10).Verdict);
        }
    }
}
