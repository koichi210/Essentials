using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;
using StandardTemplate;
using LightLauncher.Gesture;

namespace LightLauncher
{
    /// <summary>
    /// ジェスチャーを記録する窓。枠の中に右ボタン(左でもよい)を押しながら同じ形を描いてもらい(MaxSamples 回まで)、
    /// 「保存」でその形を出す合図にする。「試すだけ」にすると記録せずに、今の形で出るかどうかだけ見る。
    /// 結果は Result(null なら時計回りの円に戻す)。
    /// </summary>
    internal sealed class GestureRecordDialog : SmallDialog
    {
        private readonly StrokeTemplate _current;
        private readonly List<PointF[]> _samples = new List<PointF[]>();
        private readonly StrokeCanvas _canvas;
        private readonly Label _status;
        private readonly CheckBox _testOnly;
        private readonly Button _save;
        private readonly Button _clear;
        private bool _closed;

        public GestureRecordDialog(StrokeTemplate current) : base("ジェスチャーを記録")
        {
            _current = current;
            ClientSize = new Size(560, 520);

            var intro = new Label
            {
                Dock = DockStyle.Top,
                AutoSize = false,
                Height = 64,
                Text = "下の枠の中に、右ボタンを押しながら出したい形を描いてください（左ボタンでも描けます）。\n"
                    + $"同じ形を {StrokeTemplate.MaxSamples} 回描くと判定が安定します。大きさ・場所は自由、描く向きと順番は見ます。\n"
                    + "○や□のように閉じた形は、どこから描き始めても大丈夫です。",
            };
            var now = new Label
            {
                Dock = DockStyle.Top,
                AutoSize = false,
                Height = 24,
                ForeColor = Color.DimGray,
                Text = current == null
                    ? "いまのジェスチャー: 時計回りの円（最初の設定）"
                    : $"いまのジェスチャー: 記録した形（{current.Samples.Count} 回分。枠の中のうすい線。● が描き始め）",
            };
            _testOnly = new CheckBox
            {
                Dock = DockStyle.Top,
                Height = 26,
                Text = "試すだけ（記録しない。いまの形で出るかどうかを見る）",
            };
            _status = new Label
            {
                Dock = DockStyle.Bottom,
                AutoSize = false,
                Height = 44,
                Padding = new Padding(0, 6, 0, 0),
            };
            _canvas = new StrokeCanvas
            {
                Dock = DockStyle.Fill,
                Ghost = current?.Samples.FirstOrDefault(),
            };
            _canvas.StrokeFinished += OnStroke;

            _save = new Button { Text = "保存", Width = 88, Height = 28, Margin = new Padding(0, 0, 8, 0), Enabled = false };
            var cancel = new Button { Text = "キャンセル", Width = 88, Height = 28, DialogResult = DialogResult.Cancel, Margin = new Padding(0) };
            _clear = new Button { Text = "描き直す", Width = 88, Height = 28, Margin = new Padding(0, 0, 8, 0), Enabled = false };
            var circle = new Button { Text = "時計回りの円に戻す", AutoSize = true, Height = 28, Margin = new Padding(0), Enabled = current != null };
            _save.Click += (s, e) => Save();
            _clear.Click += (s, e) => ClearSamples();
            circle.Click += (s, e) =>
            {
                Result = null;
                DialogResult = DialogResult.OK;
            };
            CancelButton = cancel;

            var right = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Right, AutoSize = true, WrapContents = false };
            right.Controls.Add(cancel);
            right.Controls.Add(_save);
            var left = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, Dock = DockStyle.Fill, WrapContents = false };
            left.Controls.Add(_clear);
            left.Controls.Add(circle);
            var buttons = new Panel { Dock = DockStyle.Bottom, Height = 40, Padding = new Padding(0, 12, 0, 0) };
            buttons.Controls.Add(left);
            buttons.Controls.Add(right);

            // 上から順に並ぶよう、Dock の決まり(後に足したものほど内側)に合わせて足す
            Controls.Add(_canvas);
            Controls.Add(_status);
            Controls.Add(buttons);
            Controls.Add(_testOnly);
            Controls.Add(now);
            Controls.Add(intro);
            intro.TabIndex = 0;
            now.TabIndex = 1;
            _testOnly.TabIndex = 2;
            _canvas.TabIndex = 3;
            _status.TabIndex = 4;
            buttons.TabIndex = 5;
            _clear.TabIndex = 0;
            circle.TabIndex = 1;
            _save.TabIndex = 0;
            cancel.TabIndex = 1;
            SetStatus($"1 回目を描いてください（あと {StrokeTemplate.MaxSamples} 回）。", Color.Black);
        }

        /// <summary>保存する形。null なら時計回りの円に戻す</summary>
        public StrokeTemplate Result { get; private set; }

        // テスト用: 枠に描いたのと同じ扱いで線を渡す・今の表示を読む
        internal void Feed(List<Point> points) => OnStroke(points);

        internal string StatusText => _status.Text;

        internal bool CanSave => _save.Enabled;

        internal void ClickSave() => Save();

        private void OnStroke(List<Point> points)
        {
            if (_testOnly.Checked || _samples.Count >= StrokeTemplate.MaxSamples)
            {
                TestStroke(points);
                return;
            }

            PointF[] normalized = StrokeTemplate.Normalize(points);
            if (normalized == null)
            {
                _canvas.ShowTest(points, false);
                SetStatus("小さすぎます。もう少し大きく描いてください。", Color.Firebrick);
                return;
            }
            if (_samples.Count > 0)
            {
                double score = new StrokeTemplate(_samples, _closed).Score(points);
                if (score > StrokeTemplate.RecordThreshold)
                {
                    _canvas.ShowTest(points, false);
                    SetStatus($"前に描いた形と違うので入れませんでした（ずれ {score:0.00}。{StrokeTemplate.RecordThreshold:0.00} までなら入ります）。\n同じ形・同じ向きでもう一度描くか、「描き直す」で最初から記録してください。", Color.Firebrick);
                    return;
                }
            }
            else
            {
                _closed = StrokeTemplate.IsClosed(points);
            }
            _samples.Add(normalized);
            _canvas.AddRecorded(points);
            _save.Enabled = true;
            _clear.Enabled = true;

            int left = StrokeTemplate.MaxSamples - _samples.Count;
            string message = left > 0
                ? $"{_samples.Count} 回目を記録しました。同じ形をあと {left} 回描くと判定が安定します（このまま「保存」もできます）。"
                : $"{_samples.Count} 回分を記録しました。「保存」で決まります。ここから先に描いた線は、出るかどうかを試すだけです。";
            if (StrokeTemplate.LooksStraight(points))
            {
                message += "\n⚠ まっすぐな線は、ふつうの右ドラッグでも出てしまいやすいです。折れ曲がった形がおすすめです。";
            }
            SetStatus(message, Color.Black);
        }

        private void Save()
        {
            Result = new StrokeTemplate(_samples, _closed);
            DialogResult = DialogResult.OK;
        }

        private void TestStroke(List<Point> points)
        {
            StrokeTemplate template = _samples.Count > 0 ? new StrokeTemplate(_samples, _closed) : _current;
            bool hit;
            string detail;
            if (template == null)
            {
                hit = CircleRecognizer.IsClockwiseCircle(points, out _);
                detail = "（いまの形は時計回りの円）";
            }
            else
            {
                double score = template.Score(points);
                hit = score <= StrokeTemplate.MatchThreshold;
                detail = double.IsInfinity(score) ? "（小さすぎます）" : $"（ずれ {score:0.00}。{StrokeTemplate.MatchThreshold:0.00} までなら出ます）";
            }
            _canvas.ShowTest(points, hit);
            SetStatus((hit ? "○ この線なら出ます" : "× この線では出ません") + detail, hit ? Color.SeaGreen : Color.Firebrick);
        }

        private void ClearSamples()
        {
            _samples.Clear();
            _canvas.ClearRecorded();
            _save.Enabled = false;
            _clear.Enabled = false;
            SetStatus($"1 回目を描いてください（あと {StrokeTemplate.MaxSamples} 回）。", Color.Black);
        }

        private void SetStatus(string text, Color color)
        {
            _status.Text = text;
            _status.ForeColor = WinFormsDarkTheme.Adjust(color);
        }

        /// <summary>線を描く枠。描き終わったら StrokeFinished に点を渡す(点は物理ピクセル)</summary>
        private sealed class StrokeCanvas : Control
        {
            private readonly List<List<Point>> _recorded = new List<List<Point>>();
            private List<Point> _drawing;
            private List<Point> _test;
            private bool _testHit;

            public StrokeCanvas()
            {
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
                BackColor = Color.White;
                Cursor = Cursors.Cross;
            }

            public event Action<List<Point>> StrokeFinished;

            /// <summary>いま保存してある形(正規化済み)。うすく出す</summary>
            [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
            public PointF[] Ghost { get; set; }

            public void AddRecorded(List<Point> points)
            {
                _recorded.Add(points);
                _test = null;
                Invalidate();
            }

            public void ClearRecorded()
            {
                _recorded.Clear();
                _test = null;
                Invalidate();
            }

            public void ShowTest(List<Point> points, bool hit)
            {
                _test = points;
                _testHit = hit;
                Invalidate();
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                if (e.Button == MouseButtons.Right || e.Button == MouseButtons.Left)
                {
                    _drawing = new List<Point> { e.Location };
                    _test = null;
                    Capture = true;
                    Invalidate();
                }
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                if (_drawing == null)
                {
                    return;
                }
                Point last = _drawing[_drawing.Count - 1];
                int dx = e.X - last.X;
                int dy = e.Y - last.Y;
                if (dx * dx + dy * dy >= 9)
                {
                    _drawing.Add(e.Location);
                    Invalidate();
                }
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                base.OnMouseUp(e);
                if (_drawing == null || (e.Button != MouseButtons.Right && e.Button != MouseButtons.Left))
                {
                    return;
                }
                List<Point> points = _drawing;
                points.Add(e.Location);
                _drawing = null;
                Capture = false;
                Invalidate();
                StrokeFinished?.Invoke(points);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var border = new Pen(Color.Silver))
                {
                    g.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
                }
                float scale = DeviceDpi / 96f;
                if (Ghost != null && _recorded.Count == 0)
                {
                    // 正規化した形(重心が原点・広がり 1)を枠の真ん中に広げる
                    float size = Math.Min(Width, Height) * 0.22f;
                    Point[] pts = Ghost.Select(p => new Point((int)(Width / 2 + p.X * size), (int)(Height / 2 + p.Y * size))).ToArray();
                    DrawStroke(g, pts, Color.FromArgb(0xc8, 0xbd, 0xf0), 4 * scale);
                }
                foreach (List<Point> stroke in _recorded)
                {
                    DrawStroke(g, stroke, Color.FromArgb(0x6a, 0x4c, 0xd8), 3 * scale);
                }
                if (_test != null)
                {
                    DrawStroke(g, _test, _testHit ? Color.SeaGreen : Color.Firebrick, 3 * scale);
                }
                if (_drawing != null)
                {
                    DrawStroke(g, _drawing, Color.FromArgb(0x3f, 0x7f, 0xe0), 3 * scale);
                }
            }

            private static void DrawStroke(Graphics g, IReadOnlyList<Point> points, Color color, float width)
            {
                if (points.Count == 0)
                {
                    return;
                }
                if (points.Count > 1)
                {
                    using var pen = new Pen(color, width) { StartCap = LineCap.Round, EndCap = LineCap.ArrowAnchor, LineJoin = LineJoin.Round };
                    g.DrawLines(pen, points.ToArray());
                }
                // 描き始めの印
                float r = width * 1.8f;
                using var brush = new SolidBrush(color);
                g.FillEllipse(brush, points[0].X - r, points[0].Y - r, r * 2, r * 2);
            }
        }
    }
}
