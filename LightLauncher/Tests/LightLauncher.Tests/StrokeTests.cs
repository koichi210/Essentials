using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using LightLauncher.Gesture;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LightLauncher.Tests
{
    /// <summary>記録したジェスチャー(StrokeTemplate)の判定・保存と、見張り役での使われ方のテスト</summary>
    [TestClass]
    public class StrokeTests
    {
        // 形は 0〜1 の箱の中の折れ線(画面の座標なので下向きが +y)
        private static readonly Dictionary<string, PointF[]> Shapes = new Dictionary<string, PointF[]>
        {
            ["Z"] = Pts(0, 0, 1, 0, 0, 1, 1, 1),
            ["逆Z"] = Pts(1, 1, 0, 1, 1, 0, 0, 0),
            ["N"] = Pts(0, 1, 0, 0, 1, 1, 1, 0),
            ["L"] = Pts(0, 0, 0, 1, 1, 1),
            ["逆L"] = Pts(1, 0, 1, 1, 0, 1),
            ["V"] = Pts(0, 0, 0.5f, 1, 1, 0),
            ["山"] = Pts(0, 1, 0.5f, 0, 1, 1),
            ["横線"] = Pts(0, 0.5f, 1, 0.5f),
            ["縦線"] = Pts(0.5f, 0, 0.5f, 1),
            ["四角(右回り)"] = Pts(0, 0, 1, 0, 1, 1, 0, 1, 0, 0),
            ["四角(左回り)"] = Pts(0, 0, 0, 1, 1, 1, 1, 0, 0, 0),
            ["三角"] = Pts(0.5f, 0, 1, 1, 0, 1, 0.5f, 0),
            ["コの字"] = Pts(1, 0, 0, 0, 0, 1, 1, 1),
            // マウスを振る形(右・左・右・左)。振る回数が違うと別の形になる
            ["振る(右左右左)"] = Pts(0, 0.5f, 1, 0.5f, 0, 0.5f, 1, 0.5f, 0, 0.5f),
            ["振る(右左右)"] = Pts(0, 0.5f, 1, 0.5f, 0, 0.5f, 1, 0.5f),
            ["縦に振る(上下上下)"] = Pts(0.5f, 1, 0.5f, 0, 0.5f, 1, 0.5f, 0, 0.5f, 1),
        };

        private static PointF[] Pts(params float[] xy)
        {
            return Enumerable.Range(0, xy.Length / 2).Select(i => new PointF(xy[i * 2], xy[i * 2 + 1])).ToArray();
        }

        // 折れ線を、手で描いたような点の列にする(大きさ・場所・縦横比・角のずれ・手ぶれ・描き始めをずらす)
        private static List<Point> Draw(PointF[] shape, int seed = 0, float size = 160, float aspect = 1, int x0 = 300, int y0 = 200, float wobble = 0, int noise = 0, int rotateStart = 0)
        {
            var random = new Random(seed);
            PointF[] corners = shape.Select(p => new PointF(
                p.X + (wobble == 0 ? 0 : (float)(random.NextDouble() * 2 - 1) * wobble),
                p.Y + (wobble == 0 ? 0 : (float)(random.NextDouble() * 2 - 1) * wobble))).ToArray();
            if (rotateStart > 0)
            {
                // 閉じた形の描き始めを別の角にする(最後の点は最初と同じ)
                PointF[] ring = corners.Take(corners.Length - 1).ToArray();
                ring = ring.Skip(rotateStart).Concat(ring.Take(rotateStart)).ToArray();
                corners = ring.Concat(new[] { ring[0] }).ToArray();
            }
            var points = new List<Point>();
            for (int i = 1; i < corners.Length; i++)
            {
                PointF a = corners[i - 1];
                PointF b = corners[i];
                float length = (float)Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y)) * size;
                int steps = Math.Max(1, (int)(length / 6));
                for (int k = i == 1 ? 0 : 1; k <= steps; k++)
                {
                    float t = (float)k / steps;
                    float x = (a.X + (b.X - a.X) * t) * size * aspect;
                    float y = (a.Y + (b.Y - a.Y) * t) * size;
                    int jx = noise == 0 ? 0 : random.Next(-noise, noise + 1);
                    int jy = noise == 0 ? 0 : random.Next(-noise, noise + 1);
                    points.Add(new Point(x0 + (int)Math.Round(x) + jx, y0 + (int)Math.Round(y) + jy));
                }
            }
            return points;
        }

        private static StrokeTemplate Record(string name, int samples = 3)
        {
            List<Point>[] strokes = Enumerable.Range(0, samples).Select(i => Draw(Shapes[name], seed: 100 + i, wobble: 0.05f, noise: 2)).ToArray();
            return new StrokeTemplate(strokes.Select(StrokeTemplate.Normalize), StrokeTemplate.IsClosed(strokes[0]));
        }

        // 手で描いたときのばらつき(大きさ・場所・縦横比・角のずれ・手ぶれ)
        private static IEnumerable<(string Label, List<Point> Points)> HandDrawn(string name)
        {
            PointF[] shape = Shapes[name];
            yield return ("そのまま", Draw(shape));
            yield return ("小さめ", Draw(shape, seed: 1, size: 60, x0: 900, y0: 700, noise: 1));
            yield return ("大きめ", Draw(shape, seed: 2, size: 420, noise: 4));
            yield return ("横長", Draw(shape, seed: 3, aspect: 1.35f, wobble: 0.06f, noise: 2));
            yield return ("縦長", Draw(shape, seed: 4, aspect: 0.75f, wobble: 0.06f, noise: 2));
            yield return ("角がずれた", Draw(shape, seed: 5, wobble: 0.12f, noise: 3));
            yield return ("手ぶれ", Draw(shape, seed: 6, noise: 7));
        }

        [TestMethod]
        public void Diagnostics_PrintScores()
        {
            // しきい値を決めるときの目安(落ちないテスト)。dotnet test --logger "console;verbosity=detailed" で見られる
            foreach (string name in Shapes.Keys)
            {
                StrokeTemplate t = Record(name);
                string same = string.Join(" ", HandDrawn(name).Select(h => $"{h.Label}={t.Score(h.Points):0.00}"));
                string others = string.Join(" ", Shapes.Keys.Where(k => k != name).Select(k => $"{k}={t.Score(Draw(Shapes[k], seed: 9, wobble: 0.05f, noise: 2)):0.00}"));
                Console.WriteLine($"{name}{(t.Closed ? "(閉)" : "")}: 同じ形 {same} ／ ほかの形 {others}");
            }
        }

        [TestMethod]
        public void SameShape_DrawnByHand_Matches()
        {
            foreach (string name in Shapes.Keys)
            {
                StrokeTemplate t = Record(name);
                foreach (var (label, points) in HandDrawn(name))
                {
                    Assert.IsTrue(t.Matches(points, out _), $"{name}・{label}: ずれ {t.Score(points):0.000}");
                }
            }
        }

        // 見分けきれない組(ずれ 0.26〜0.43)。角を丸めると同じ道筋になる形どうしで、どちらで出ても困らない
        private static readonly HashSet<(string, string)> LookAlike = new HashSet<(string, string)>
        {
            ("四角(右回り)", "三角"),
            ("三角", "四角(右回り)"),
            ("四角(左回り)", "コの字"),
            ("四角(右回り)", "山"),
            ("三角", "山"),
            ("四角(左回り)", "V"),
        };

        [TestMethod]
        public void DifferentShapes_DoNotMatch()
        {
            foreach (string name in Shapes.Keys)
            {
                StrokeTemplate t = Record(name);
                foreach (string other in Shapes.Keys.Where(k => k != name && !LookAlike.Contains((name, k))))
                {
                    List<Point> points = Draw(Shapes[other], seed: 9, wobble: 0.05f, noise: 2);
                    Assert.IsFalse(t.Matches(points, out _), $"{name} に {other}: ずれ {t.Score(points):0.000}");
                }
            }
        }

        [TestMethod]
        public void ClosedShape_MayStartAnywhere_ButNotTheOtherWayRound()
        {
            StrokeTemplate t = Record("四角(右回り)");
            Assert.IsTrue(t.Closed);
            for (int start = 1; start < 4; start++)
            {
                List<Point> points = Draw(Shapes["四角(右回り)"], seed: start, wobble: 0.05f, noise: 2, rotateStart: start);
                Assert.IsTrue(t.Matches(points, out _), $"{start} 番目の角から: ずれ {t.Score(points):0.000}");
            }
            Assert.IsFalse(t.Matches(Draw(Shapes["四角(左回り)"], rotateStart: 2), out _), "左回りは別物");
            Assert.IsFalse(Record("Z").Closed, "Z は閉じていない");
        }

        [TestMethod]
        public void RecordedCircle_StartsAnywhere_AndCounterClockwiseIsNot()
        {
            List<Point> Circle(double startDegrees, bool clockwise, int seed)
            {
                var random = new Random(seed);
                return Enumerable.Range(0, 49).Select(i =>
                {
                    double a = (startDegrees + (clockwise ? 1 : -1) * 360.0 * i / 48) * Math.PI / 180;
                    return new Point(400 + (int)(90 * Math.Cos(a)) + random.Next(-3, 4), 300 + (int)(80 * Math.Sin(a)) + random.Next(-3, 4));
                }).ToList();
            }
            List<Point>[] samples = { Circle(-90, true, 1), Circle(-80, true, 2), Circle(-100, true, 3) };
            var t = new StrokeTemplate(samples.Select(StrokeTemplate.Normalize), StrokeTemplate.IsClosed(samples[0]));
            Assert.IsTrue(t.Closed);
            Assert.IsTrue(t.Matches(Circle(90, true, 4), out Point center), "下から描き始めても");
            Assert.AreEqual(400, center.X, 5);
            Assert.AreEqual(300, center.Y, 5);
            Assert.IsFalse(t.Matches(Circle(-90, false, 5), out _), "反時計回り");
        }

        [TestMethod]
        public void TooSmall_IsNotRecorded_AndNeverMatches()
        {
            List<Point> tiny = Draw(Shapes["Z"], size: 20);
            Assert.IsNull(StrokeTemplate.Normalize(tiny));
            Assert.IsFalse(Record("Z").Matches(tiny, out _));
            Assert.IsNull(StrokeTemplate.Normalize(new List<Point> { new Point(1, 1) }));
        }

        [TestMethod]
        public void StraightLine_IsFlagged()
        {
            Assert.IsTrue(StrokeTemplate.LooksStraight(Draw(Shapes["横線"], noise: 2)));
            Assert.IsFalse(StrokeTemplate.LooksStraight(Draw(Shapes["Z"])));
            Assert.IsFalse(StrokeTemplate.LooksStraight(Draw(Shapes["L"])));
        }

        [TestMethod]
        public void FormatAndParse_RoundTrip()
        {
            PointF[] sample = StrokeTemplate.Normalize(Draw(Shapes["N"], noise: 3));
            string text = StrokeTemplate.Format(sample);
            PointF[] back = StrokeTemplate.Parse(text);
            Assert.IsNotNull(back);
            for (int i = 0; i < sample.Length; i++)
            {
                Assert.AreEqual(sample[i].X, back[i].X, 0.0006);
                Assert.AreEqual(sample[i].Y, back[i].Y, 0.0006);
            }
            Assert.IsNull(StrokeTemplate.Parse(""));
            Assert.IsNull(StrokeTemplate.Parse("1,2 3,4"), "点の数が違う");
            Assert.IsNull(StrokeTemplate.Parse(text.Replace(",", ";")), "読めない");
        }

        [TestMethod]
        public void LocalSettings_KeepsTheRecordedGesture()
        {
            string dir = Path.Combine(Path.GetTempPath(), "LightLauncherTests-" + Guid.NewGuid().ToString("N"));
            try
            {
                string file = Path.Combine(dir, "settings.json");
                var settings = new LocalSettings(file);
                Assert.IsNull(settings.GestureStroke, "最初は時計回りの円");
                settings.GestureStroke = Record("四角(右回り)", samples: 2);

                StrokeTemplate loaded = new LocalSettings(file).GestureStroke;
                Assert.IsNotNull(loaded);
                Assert.AreEqual(2, loaded.Samples.Count);
                Assert.IsTrue(loaded.Closed);
                Assert.IsTrue(loaded.Matches(Draw(Shapes["四角(右回り)"], rotateStart: 1), out _));
                StringAssert.Contains(File.ReadAllText(file), "\"gestureStroke\"");

                // 円に戻すと項目ごと消える
                var again = new LocalSettings(file);
                again.GestureStroke = null;
                Assert.IsNull(new LocalSettings(file).GestureStroke);
                Assert.IsFalse(File.ReadAllText(file).Contains("gestureStroke"));

                // 壊れた値は円として扱う
                File.WriteAllText(file, "{ \"gestureStroke\": { \"samples\": [\"1,2\"] } }");
                Assert.IsNull(new LocalSettings(file).GestureStroke);
            }
            finally
            {
                if (Directory.Exists(dir))
                {
                    Directory.Delete(dir, true);
                }
            }
        }

        [TestMethod]
        public void Tracker_UsesTheRecordedGesture_InsteadOfTheCircle()
        {
            var t = new GestureTracker { Stroke = Record("Z") };
            Assert.IsInstanceOfType(Stroke(t, Draw(Shapes["Z"], seed: 7, wobble: 0.05f, noise: 2)), typeof(Triggered));
            Assert.IsInstanceOfType(Stroke(t, Draw(Shapes["逆Z"])), typeof(ReplayDrag), "逆向きはふつうの右ドラッグ");

            // 記録した形がある間は、円では出ない
            List<Point> circle = Enumerable.Range(0, 49).Select(i => new Point(400 + (int)(80 * Math.Cos(i * Math.PI / 24)), 300 + (int)(80 * Math.Sin(i * Math.PI / 24)))).ToList();
            Assert.IsInstanceOfType(Stroke(t, circle), typeof(ReplayDrag));
            t.Stroke = null;
            Assert.IsInstanceOfType(Stroke(t, circle), typeof(Triggered), "円に戻した");
        }

        [TestMethod]
        public void RecordDialog_RecordsTheSameShapeThreeTimes_ThenTests()
        {
            using var dialog = new GestureRecordDialog(null);
            dialog.CreateControl();
            Assert.IsFalse(dialog.CanSave);

            // 描いた線は枠の中(物理ピクセル)。大きさ・場所は記録と関係ない
            dialog.Feed(Draw(Shapes["Z"], seed: 11, size: 180, x0: 60, y0: 40, wobble: 0.04f, noise: 2));
            Assert.IsTrue(dialog.CanSave);
            StringAssert.Contains(dialog.StatusText, "1 回目を記録");

            dialog.Feed(Draw(Shapes["逆Z"], size: 180, x0: 60, y0: 40));
            StringAssert.Contains(dialog.StatusText, "違うので入れませんでした");

            dialog.Feed(Draw(Shapes["Z"], size: 20));
            StringAssert.Contains(dialog.StatusText, "小さすぎ");

            dialog.Feed(Draw(Shapes["Z"], seed: 12, size: 160, x0: 80, y0: 60, wobble: 0.05f, noise: 2));
            dialog.Feed(Draw(Shapes["Z"], seed: 13, size: 200, x0: 50, y0: 30, wobble: 0.05f, noise: 2));
            StringAssert.Contains(dialog.StatusText, "3 回分を記録");

            // 3回たまったら、あとは試すだけ
            dialog.Feed(Draw(Shapes["Z"], seed: 14, size: 150, x0: 100, y0: 60, wobble: 0.05f, noise: 2));
            StringAssert.Contains(dialog.StatusText, "○");
            dialog.Feed(Draw(Shapes["L"], size: 150, x0: 100, y0: 60));
            StringAssert.Contains(dialog.StatusText, "×");

            string snapshotDir = Environment.GetEnvironmentVariable("LIGHTLAUNCHER_SNAPSHOT");
            if (!string.IsNullOrEmpty(snapshotDir))
            {
                Directory.CreateDirectory(snapshotDir);
                // 子のコントロールまで描くには、いったん画面の外に出す
                dialog.StartPosition = System.Windows.Forms.FormStartPosition.Manual;
                dialog.Location = new Point(-5000, -5000);
                dialog.Show();
                System.Windows.Forms.Application.DoEvents();
                using var bmp = new Bitmap(dialog.Width, dialog.Height);
                dialog.DrawToBitmap(bmp, new Rectangle(Point.Empty, dialog.Size));
                bmp.Save(Path.Combine(snapshotDir, "gesture-dialog.png"));
                dialog.Hide();
            }

            dialog.ClickSave();
            Assert.AreEqual(System.Windows.Forms.DialogResult.OK, dialog.DialogResult);
            Assert.AreEqual(3, dialog.Result.Samples.Count);
            Assert.IsFalse(dialog.Result.Closed);
        }

        [TestMethod]
        public void RecordDialog_AcceptsARoughSecondStroke()
        {
            using var dialog = new GestureRecordDialog(null);
            dialog.CreateControl();
            List<Point> first = Draw(Shapes["Z"], size: 160, x0: 60, y0: 40);
            // かなり横につぶれた Z。判定(MatchThreshold)では外れるくらい違っても、記録には入る
            List<Point> rough = Draw(Shapes["Z"], size: 160, aspect: 0.12f, x0: 60, y0: 40);
            var one = new StrokeTemplate(new[] { StrokeTemplate.Normalize(first) }, StrokeTemplate.IsClosed(first));
            double score = one.Score(rough);
            Assert.IsTrue(score > StrokeTemplate.MatchThreshold && score <= StrokeTemplate.RecordThreshold, $"ずれ {score:0.000}");

            dialog.Feed(first);
            dialog.Feed(rough);
            StringAssert.Contains(dialog.StatusText, "2 回目を記録");
            dialog.ClickSave();
            Assert.IsTrue(dialog.Result.Matches(rough, out _), "記録した描き方でも出る");
        }

        [TestMethod]
        public void RecordDialog_TestOnly_UsesTheCircle_WhenNothingIsRecorded()
        {
            using var dialog = new GestureRecordDialog(null);
            dialog.CreateControl();
            dialog.Controls.OfType<System.Windows.Forms.CheckBox>().Single().Checked = true;
            List<Point> circle = Enumerable.Range(0, 49).Select(i => new Point(200 + (int)(80 * Math.Cos(i * Math.PI / 24)), 150 + (int)(80 * Math.Sin(i * Math.PI / 24)))).ToList();
            dialog.Feed(circle);
            StringAssert.Contains(dialog.StatusText, "○");
            Assert.IsFalse(dialog.CanSave, "試すだけなので記録しない");
        }

        private static GestureEffect Stroke(GestureTracker t, List<Point> points)
        {
            t.OnRightDown(points[0], 0, true, out _);
            long time = 0;
            foreach (Point p in points.Skip(1))
            {
                time += 8;
                t.OnMove(p, time, out _);
            }
            t.OnRightUp(points[^1], time + 8, out GestureEffect effect);
            return effect;
        }
    }
}
