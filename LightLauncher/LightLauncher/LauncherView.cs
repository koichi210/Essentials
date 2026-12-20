using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;
using StandardTemplate;

namespace LightLauncher
{
    /// <summary>画面に描くものの種類</summary>
    internal enum ElementKind
    {
        MenuButton,
        AddButton,
        Error,
        Circle,
        Section,
        Item,
        EmptyNote,
    }

    /// <summary>画面に描くもの1つ(位置は全体を縦に並べたときの座標)</summary>
    internal sealed class Element
    {
        public ElementKind Kind { get; init; }

        public Rectangle Bounds { get; init; }

        public CircleView Circle { get; init; }

        public SectionView Section { get; init; }

        public ItemView Item { get; init; }

        public string Text { get; init; }

        /// <summary>クリック・右クリック・ドラッグの相手になるか(それ以外の所は「何もない所」)</summary>
        public bool IsHittable => Kind == ElementKind.MenuButton || Kind == ElementKind.AddButton || Kind == ElementKind.Circle || Kind == ElementKind.Section || Kind == ElementKind.Item;
    }

    /// <summary>ドラッグで落としたときの操作(MagicLauncher のドラッグと同じ4種類)</summary>
    internal enum DropKind
    {
        None,

        /// <summary>魔法陣どうしを入れ替える</summary>
        SwapCircles,

        /// <summary>セクションどうしを入れ替える(別の魔法陣どうしなら置き場所も入れ替わる)</summary>
        SwapSections,

        /// <summary>セクションを別の魔法陣へ移す</summary>
        MoveSection,

        /// <summary>同じセクションの項目どうしを入れ替える</summary>
        SwapItems,
    }

    /// <summary>
    /// ランチャーの中身を1枚に描くコントロール(ボタンを何十個も作らないので軽い)。
    /// 魔法陣の見出し → セクションの見出し → 項目のチップ(横に並べて折り返す)。
    /// ・チップをクリック → 起動。セクションの見出しをクリック → 開閉
    /// ・魔法陣・セクション・チップを右クリック → それぞれのメニュー。何もない所を右クリック → 隠す
    /// ・ドラッグ → 魔法陣どうし・セクションどうし・同じセクションの項目どうしの入れ替え、セクションを別の魔法陣の見出しへ落とすと移動
    /// </summary>
    internal sealed class LauncherView : ScrollableControl, IWinFormsDarkThemeAware
    {
        // 色はライト用。ダークモードのときは ApplyDarkTheme で暗い配色に入れ替える
        private Color _textColor = Color.Black;
        private Color _circleColor = Color.FromArgb(0x3a, 0x3a, 0x6a);
        private Color _grayText = Color.FromArgb(0x77, 0x77, 0x77);
        private Color _hoverBack = Color.FromArgb(0xec, 0xef, 0xf6);
        private Color _chipBack = Color.FromArgb(0xf3, 0xf5, 0xfa);
        private Color _chipBorder = Color.FromArgb(0xda, 0xdf, 0xea);
        private Color _chipHoverBack = Color.FromArgb(0xe3, 0xec, 0xff);
        private Color _chipHoverBorder = Color.FromArgb(0x8f, 0xb0, 0xff);
        private Color _dropColor = Color.FromArgb(0x3f, 0x7f, 0xe0);
        private Color _dragSourceBack = Color.FromArgb(0xff, 0xf4, 0xd6);
        private Color _errorBack = Color.FromArgb(0xfd, 0xec, 0xec);
        private Color _errorBorder = Color.FromArgb(0xe5, 0x73, 0x73);
        private Color _errorText = Color.FromArgb(0xb7, 0x1c, 0x1c);

        private const TextFormatFlags MeasureFlags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
        private const TextFormatFlags DrawFlags = MeasureFlags | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;

        private readonly ToolTip _toolTip = new ToolTip { InitialDelay = 600, ReshowDelay = 200, AutoPopDelay = 15000 };

        private List<CircleView> _circles = new List<CircleView>();
        private string _configLabel = "";
        private string _configToolTip = "";
        private string _error;
        private List<Element> _elements = new List<Element>();
        private int _layoutWidth = -1;
        private bool _layingOut;

        private Font _boldFont;
        private Font _circleFont;
        private Font _smallFont;

        private readonly TextBox _search = new TextBox { BorderStyle = BorderStyle.FixedSingle, PlaceholderText = "🔍 ツール名で検索（Ctrl+F）" };
        private Rectangle _searchBounds;
        private string _filter = "";

        // 検索欄の下に出す候補のプルダウン(MagicLauncher の検索と同じ。↑↓で選んで Enter で起動)
        private const int MaxSuggestRows = 8;
        private const int MaxSuggestions = 100;
        private readonly SuggestList _drop = new SuggestList { BorderStyle = BorderStyle.FixedSingle, DrawMode = DrawMode.OwnerDrawFixed, IntegralHeight = false, Visible = false };

        private Element _hover;
        private Element _press;
        private Point _pressPoint;
        private bool _dragging;
        private Element _dropTarget;
        private DropKind _dropKind;

        public LauncherView()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            AutoScroll = true;
            BackColor = Color.White;
            CreateFonts();
            _search.TextChanged += (s, e) => ApplyFilter();
            _search.KeyDown += OnSearchKeyDown;
            Controls.Add(_search);
            _drop.DrawItem += DrawSuggestion;
            _drop.MouseMove += OnSuggestMouseMove;
            _drop.MouseUp += OnSuggestMouseUp;
            Controls.Add(_drop);
        }

        /// <summary>ダークモードの切り替え(WinFormsDarkTheme から呼ばれる。検索欄・候補の一覧は後で WinFormsDarkTheme が塗る)</summary>
        public void ApplyDarkTheme(bool dark)
        {
            BackColor = dark ? WinFormsDarkTheme.WindowColor : Color.White;
            _textColor = dark ? WinFormsDarkTheme.TextColor : Color.Black;
            _circleColor = dark ? Color.FromArgb(0xb4, 0xb4, 0xf0) : Color.FromArgb(0x3a, 0x3a, 0x6a);
            _grayText = dark ? Color.FromArgb(0x9a, 0x9a, 0x9a) : Color.FromArgb(0x77, 0x77, 0x77);
            _hoverBack = dark ? Color.FromArgb(0x33, 0x36, 0x3e) : Color.FromArgb(0xec, 0xef, 0xf6);
            _chipBack = dark ? Color.FromArgb(0x2c, 0x2e, 0x33) : Color.FromArgb(0xf3, 0xf5, 0xfa);
            _chipBorder = dark ? Color.FromArgb(0x4a, 0x4e, 0x58) : Color.FromArgb(0xda, 0xdf, 0xea);
            _chipHoverBack = dark ? Color.FromArgb(0x2f, 0x3e, 0x5c) : Color.FromArgb(0xe3, 0xec, 0xff);
            _chipHoverBorder = dark ? Color.FromArgb(0x6f, 0x93, 0xe8) : Color.FromArgb(0x8f, 0xb0, 0xff);
            _dropColor = dark ? Color.FromArgb(0x6f, 0xa3, 0xf0) : Color.FromArgb(0x3f, 0x7f, 0xe0);
            _dragSourceBack = dark ? Color.FromArgb(0x4d, 0x45, 0x1e) : Color.FromArgb(0xff, 0xf4, 0xd6);
            _errorBack = dark ? Color.FromArgb(0x4a, 0x26, 0x26) : Color.FromArgb(0xfd, 0xec, 0xec);
            _errorBorder = Color.FromArgb(0xe5, 0x73, 0x73);
            _errorText = dark ? Color.FromArgb(0xff, 0x9e, 0x9e) : Color.FromArgb(0xb7, 0x1c, 0x1c);
            WinFormsDarkTheme.ApplyScrollBars(this, dark);
            Invalidate();
            _drop.Invalidate();
        }

        /// <summary>候補を出すだけで、フォーカスは取らない(クリックしても検索欄に打ち続けられる)</summary>
        private sealed class SuggestList : ListBox
        {
            public SuggestList()
            {
                SetStyle(ControlStyles.Selectable, false);
                DoubleBuffered = true;
            }
        }

        /// <summary>チップをクリックした(2つ目は Ctrl を押していたか=起動しても隠さない)</summary>
        public event Action<ItemView, bool> ItemActivated;

        public event Action<SectionView> SectionToggled;

        /// <summary>魔法陣・セクション・チップを右クリックした(位置は画面の座標)</summary>
        public event Action<Element, Point> ElementMenuRequested;

        /// <summary>何もない所を右クリックした</summary>
        public event Action EmptyRightClicked;

        /// <summary>右上の ≡ を押した(位置は画面の座標。メニューを出す所)</summary>
        public event Action<Point> MenuButtonClicked;

        /// <summary>＋(新規登録)を押した。引数は出す場所(画面の座標)</summary>
        public event Action<Point> AddButtonClicked;

        /// <summary>ドラッグして落とした(元・先・操作)</summary>
        public event Action<Element, Element, DropKind> DropRequested;

        public bool IsDragging => _dragging;

        public IReadOnlyList<CircleView> Circles => _circles;

        public void SetContent(List<CircleView> circles, string configLabel, string configToolTip, string error)
        {
            CancelDrag();
            _circles = circles ?? new List<CircleView>();
            _configLabel = configLabel ?? "";
            _error = error;
            _hover = null;
            _press = null;
            _configToolTip = configToolTip ?? "";
            _toolTip.SetToolTip(this, null);
            _toolTip.SetToolTip(_search, (_configLabel + "\n設定ファイル: " + _configToolTip).Trim());
            Relayout();
        }

        // ---------------------------------------------------------------- 検索

        /// <summary>検索欄に今入っている言葉(空なら絞り込みなし)</summary>
        public string SearchText => _search.Text;

        /// <summary>検索欄へカーソルを移す(上までスクロールして全部選ぶ)</summary>
        public void FocusSearch()
        {
            AutoScrollPosition = Point.Empty;
            PlaceSearch();
            _search.Focus();
            _search.SelectAll();
        }

        /// <summary>検索欄に言葉が入っていれば消す。消したら true(Esc は先にこちらを使う)</summary>
        public bool ClearSearch()
        {
            if (_search.Text.Length == 0)
            {
                return false;
            }
            _search.Clear();
            return true;
        }

        private void ApplyFilter()
        {
            _filter = _search.Text.Trim();
            CancelDrag();
            _hover = null;
            AutoScrollPosition = Point.Empty;
            Relayout();
        }

        private void OnSearchKeyDown(object sender, KeyEventArgs e)
        {
            switch (e.KeyCode)
            {
                case Keys.Down:
                    e.SuppressKeyPress = true;
                    MoveSuggestion(1);
                    break;
                case Keys.Up:
                    e.SuppressKeyPress = true;
                    MoveSuggestion(-1);
                    break;
                case Keys.PageDown:
                    e.SuppressKeyPress = true;
                    MoveSuggestion(MaxSuggestRows);
                    break;
                case Keys.PageUp:
                    e.SuppressKeyPress = true;
                    MoveSuggestion(-MaxSuggestRows);
                    break;
                case Keys.Enter:
                    e.SuppressKeyPress = true;
                    ActivateSuggestion(e.Control);
                    break;
            }
        }

        /// <summary>プルダウンに出ている候補(検索欄が空なら無い)</summary>
        public IReadOnlyList<ItemView> Suggestions => _drop.Items.Cast<ItemView>().ToList();

        /// <summary>プルダウンで選ばれている候補(無ければ null)</summary>
        public ItemView SelectedSuggestion => _drop.SelectedItem as ItemView;

        /// <summary>検索欄の言葉を入れる(テスト・ツール用)</summary>
        public void SetSearchText(string text) => _search.Text = text;

        /// <summary>候補の選択を delta 個ぶん動かす(端で止まる)</summary>
        public void MoveSuggestion(int delta)
        {
            int count = _drop.Items.Count;
            if (count == 0)
            {
                return;
            }
            _drop.SelectedIndex = Math.Max(0, Math.Min(count - 1, Math.Max(0, _drop.SelectedIndex) + delta));
        }

        /// <summary>選ばれている候補を起動する(keepOpen=Ctrl を押していた)。候補が無ければ false</summary>
        public bool ActivateSuggestion(bool keepOpen)
        {
            ItemView item = SelectedSuggestion;
            if (item == null)
            {
                return false;
            }
            ItemActivated?.Invoke(item, keepOpen);
            return true;
        }

        // 絞り込みに合う項目を、画面の並び(魔法陣 → セクション → 項目)のままプルダウンへ入れ直す。選んでいた項目はできるだけ残す
        private void RefreshSuggestions()
        {
            string keepId = SelectedSuggestion?.Id;
            var found = new List<ItemView>();
            if (_filter.Length > 0)
            {
                foreach (ItemView item in _circles.SelectMany(c => c.Sections).SelectMany(s => s.Items))
                {
                    if (Matches(item, _filter))
                    {
                        found.Add(item);
                        if (found.Count >= MaxSuggestions)
                        {
                            break;
                        }
                    }
                }
            }

            bool same = found.Count == _drop.Items.Count && found.Select((x, i) => ReferenceEquals(x, _drop.Items[i])).All(b => b);
            if (!same)
            {
                _drop.BeginUpdate();
                _drop.Items.Clear();
                foreach (ItemView item in found)
                {
                    _drop.Items.Add(item);
                }
                int index = keepId == null ? -1 : found.FindIndex(i => i.Id == keepId);
                _drop.SelectedIndex = found.Count == 0 ? -1 : Math.Max(0, index);
                _drop.EndUpdate();
            }

            _drop.ItemHeight = S(4) + Font.Height + S(2) + _smallFont.Height + S(5);
            _drop.Visible = found.Count > 0;
        }

        private void OnSuggestMouseMove(object sender, MouseEventArgs e)
        {
            int index = _drop.IndexFromPoint(e.Location);
            if (index >= 0 && index != _drop.SelectedIndex)
            {
                _drop.SelectedIndex = index;
            }
        }

        private void OnSuggestMouseUp(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left)
            {
                return;
            }
            int index = _drop.IndexFromPoint(e.Location);
            if (index >= 0)
            {
                _drop.SelectedIndex = index;
                ActivateSuggestion((ModifierKeys & Keys.Control) != 0);
            }
        }

        private void DrawSuggestion(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= _drop.Items.Count)
            {
                return;
            }
            var item = (ItemView)_drop.Items[e.Index];
            Graphics g = e.Graphics;
            Rectangle r = e.Bounds;
            bool selected = (e.State & DrawItemState.Selected) != 0;
            using (var back = new SolidBrush(selected ? _chipHoverBack : BackColor))
            {
                g.FillRectangle(back, r);
            }
            using (var bar = new SolidBrush(item.Section.Color))
            {
                g.FillRectangle(bar, r.X + S(5), r.Y + S(6), S(3), r.Height - S(12));
            }

            int x = r.X + S(14);
            int right = r.Right - S(8);
            string title = ChipText(item);
            var line1 = new Rectangle(x, r.Y + S(4), Math.Max(0, right - x), Font.Height);
            int titleWidth = Math.Min(Measure(title, _boldFont).Width + 1, line1.Width);
            TextRenderer.DrawText(g, title, _boldFont, new Rectangle(line1.X, line1.Y, titleWidth, line1.Height), _textColor, DrawFlags);
            int tagX = line1.X + titleWidth + S(8);
            if (tagX < right)
            {
                TextRenderer.DrawText(g, "#" + item.Section.Name, _smallFont, new Rectangle(tagX, line1.Y, right - tagX, line1.Height), item.Section.IsUntagged ? _grayText : _circleColor, DrawFlags);
            }
            var line2 = new Rectangle(x, line1.Bottom + S(2), Math.Max(0, right - x), _smallFont.Height);
            TextRenderer.DrawText(g, item.Path, _smallFont, line2, _grayText, DrawFlags);
        }

        // プルダウンを検索欄の真下へ(検索欄と一緒にスクロールする)。残りの高さに収まる行数だけ出す
        private void PlaceSuggestions(int offsetY)
        {
            if (!_drop.Visible || _drop.Items.Count == 0)
            {
                return;
            }
            int rowHeight = Math.Max(1, _drop.ItemHeight);
            int top = _searchBounds.Bottom + S(2) + offsetY;
            int rows = Math.Min(Math.Min(_drop.Items.Count, MaxSuggestRows), Math.Max(1, (ClientSize.Height - top - S(6)) / rowHeight));
            int width = Math.Max(S(120), ClientSize.Width - S(16));
            var bounds = new Rectangle(S(8), top, width, rows * rowHeight + 2);
            if (_drop.Bounds != bounds)
            {
                _drop.Bounds = bounds;
            }
            _drop.BringToFront();
        }

        /// <summary>空白で区切った言葉が、すべて 名前・メモ・セクション名 のどこかに入っていれば合う(大文字小文字は区別しない)</summary>
        public static bool Matches(ItemView item, string filter)
        {
            if (string.IsNullOrWhiteSpace(filter))
            {
                return true;
            }
            string hay = item.Title + " " + item.Name + " " + item.Note + " " + item.Section?.Name;
            return filter.Split(new[] { ' ', '\u3000' }, StringSplitOptions.RemoveEmptyEntries)
                .All(t => hay.IndexOf(t, StringComparison.CurrentCultureIgnoreCase) >= 0);
        }

        // 検索欄は中身と一緒にスクロールする子コントロール。並べ直したあと・スクロール後に位置を合わせる
        private void PlaceSearch()
        {
            if (_searchBounds.Width <= 0)
            {
                return;
            }
            Rectangle r = _searchBounds;
            r.Offset(0, AutoScrollPosition.Y);
            if (_search.Bounds != r)
            {
                _search.Bounds = r;
            }
            PlaceSuggestions(AutoScrollPosition.Y);
        }

        public void CancelDrag()
        {
            if (!_dragging && _press == null)
            {
                return;
            }
            _dragging = false;
            _press = null;
            _dropTarget = null;
            _dropKind = DropKind.None;
            Capture = false;
            Cursor = Cursors.Default;
            Invalidate();
        }

        // ---------------------------------------------------------------- 並べ方

        private int S(int logical) => LogicalToDeviceUnits(logical);

        protected override void OnFontChanged(EventArgs e)
        {
            CreateFonts();
            base.OnFontChanged(e);
            Relayout();
        }

        private void CreateFonts()
        {
            _boldFont?.Dispose();
            _circleFont?.Dispose();
            _smallFont?.Dispose();
            _boldFont = new Font(Font, FontStyle.Bold);
            _circleFont = new Font(Font.FontFamily, Font.Size * 1.12f, FontStyle.Bold, Font.Unit);
            _smallFont = new Font(Font.FontFamily, Font.Size * 0.88f, FontStyle.Regular, Font.Unit);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _toolTip.Dispose();
                _search.Dispose();
                _drop.Dispose();
                _boldFont?.Dispose();
                _circleFont?.Dispose();
                _smallFont?.Dispose();
            }
            base.Dispose(disposing);
        }

        protected override void OnClientSizeChanged(EventArgs e)
        {
            base.OnClientSizeChanged(e);
            if (ClientSize.Width != _layoutWidth)
            {
                Relayout();
            }
        }

        protected override void OnScroll(ScrollEventArgs se)
        {
            base.OnScroll(se);
            PlaceSearch();
            Invalidate();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            PlaceSearch();
            Invalidate();
        }

        private static Size Measure(string text, Font font) => TextRenderer.MeasureText(text, font, Size.Empty, MeasureFlags);

        private static string ChipText(ItemView item) => string.IsNullOrEmpty(item.Emoji) ? item.Title : item.Emoji + " " + item.Title;

        private static string CircleText(CircleView circle) => "🔮 " + circle.Name;

        private void Relayout()
        {
            if (_layingOut)
            {
                return;
            }
            _layingOut = true;
            try
            {
                int width = Math.Max(S(120), ClientSize.Width);
                _layoutWidth = ClientSize.Width;
                _elements = BuildElements(width, out int height);
                AutoScrollMinSize = new Size(0, height);
                RefreshSuggestions();
                PlaceSearch();
            }
            finally
            {
                _layingOut = false;
            }
            Invalidate();
        }

        private List<Element> BuildElements(int width, out int height)
        {
            var list = new List<Element>();
            int pad = S(8);
            int fh = Font.Height;
            int y = S(4);

            // 一番上: 検索欄と ≡(メニュー)
            int rowHeight = Math.Max(fh + S(6), _search.PreferredHeight);
            var menuSize = new Size(fh + S(14), rowHeight);
            list.Add(new Element { Kind = ElementKind.MenuButton, Bounds = new Rectangle(width - pad - menuSize.Width, y, menuSize.Width, menuSize.Height), Text = "≡" });
            var addBounds = new Rectangle(width - pad - menuSize.Width * 2 - S(2), y, menuSize.Width, menuSize.Height);
            list.Add(new Element { Kind = ElementKind.AddButton, Bounds = addBounds, Text = "＋" });
            _searchBounds = new Rectangle(pad, y, Math.Max(S(40), addBounds.Left - pad - S(4)), rowHeight);
            y += menuSize.Height + S(4);

            if (!string.IsNullOrEmpty(_error))
            {
                int textWidth = Math.Max(S(40), width - pad * 2 - S(12));
                int h = TextRenderer.MeasureText(_error, Font, new Size(textWidth, int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
                list.Add(new Element { Kind = ElementKind.Error, Bounds = new Rectangle(pad, y, width - pad * 2, h + S(10)), Text = _error });
                y += h + S(16);
            }

            int circleHeight = _circleFont.Height + S(6);
            int sectionHeight = fh + S(8);
            int chipHeight = fh + S(8);
            int gap = S(6);
            bool filtering = _filter.Length > 0;
            bool anyMatch = false;
            foreach (CircleView circle in _circles)
            {
                if (filtering && !circle.Sections.Any(sec => sec.Items.Any(i => Matches(i, _filter))))
                {
                    continue;
                }
                anyMatch = true;
                y += S(4);
                int circleWidth = Measure(CircleText(circle), _circleFont).Width + S(12);
                list.Add(new Element { Kind = ElementKind.Circle, Bounds = new Rectangle(pad, y, Math.Min(circleWidth, width - pad * 2), circleHeight), Circle = circle });
                y += circleHeight + S(2);

                foreach (SectionView section in circle.Sections)
                {
                    List<ItemView> shown = filtering ? section.Items.Where(i => Matches(i, _filter)).ToList() : section.Items;
                    if (filtering && shown.Count == 0)
                    {
                        continue;
                    }
                    int x0 = pad + S(6);
                    int headerWidth = fh + S(4) + S(10) + S(6) + Measure(section.Name, _boldFont).Width + S(8) + Measure(section.Items.Count.ToString(), _smallFont).Width + S(10);
                    list.Add(new Element { Kind = ElementKind.Section, Bounds = new Rectangle(x0, y, Math.Min(headerWidth, width - x0 - pad), sectionHeight), Circle = circle, Section = section });
                    y += sectionHeight;
                    if (!filtering && !section.IsExpanded)
                    {
                        continue;
                    }

                    int xStart = x0 + S(18);
                    if (shown.Count == 0)
                    {
                        list.Add(new Element { Kind = ElementKind.EmptyNote, Bounds = new Rectangle(xStart, y, Math.Max(0, width - xStart - pad), fh + S(4)), Text = "（項目なし。＋ か見出しの右クリックから「項目を追加」）" });
                        y += fh + S(4) + gap;
                        continue;
                    }
                    int maxWidth = Math.Max(S(40), width - pad - xStart);
                    int x = xStart;
                    foreach (ItemView item in shown)
                    {
                        int chipWidth = Math.Min(maxWidth, Math.Max(S(48), Measure(ChipText(item), Font).Width + S(22)));
                        if (x > xStart && x + chipWidth > width - pad)
                        {
                            x = xStart;
                            y += chipHeight + gap;
                        }
                        list.Add(new Element { Kind = ElementKind.Item, Bounds = new Rectangle(x, y, chipWidth, chipHeight), Circle = circle, Section = section, Item = item });
                        x += chipWidth + gap;
                    }
                    y += chipHeight + gap + S(2);
                }
                y += S(6);
            }
            if (filtering && !anyMatch)
            {
                list.Add(new Element { Kind = ElementKind.EmptyNote, Bounds = new Rectangle(pad + S(6), y + S(8), Math.Max(0, width - pad * 2), fh + S(4)), Text = "「" + _filter + "」に合う項目はありません" });
                y += fh + S(16);
            }
            // 下にも余白を残す(何もない所を右クリックして隠せるように)
            height = y + fh * 2;
            return list;
        }

        // ---------------------------------------------------------------- 描く

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int oy = AutoScrollPosition.Y;
            foreach (Element el in _elements)
            {
                Rectangle r = el.Bounds;
                r.Offset(0, oy);
                if (!r.IntersectsWith(e.ClipRectangle))
                {
                    continue;
                }
                bool hover = !_dragging && ReferenceEquals(el, _hover);
                if (_dragging && ReferenceEquals(el, _press))
                {
                    FillRound(g, r, _dragSourceBack, S(6));
                }
                switch (el.Kind)
                {
                    case ElementKind.AddButton:
                    case ElementKind.MenuButton:
                        if (hover)
                        {
                            FillRound(g, r, _hoverBack, S(4));
                        }
                        TextRenderer.DrawText(g, el.Text, _boldFont, r, _circleColor, MeasureFlags | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                        break;
                    case ElementKind.Error:
                        FillRound(g, r, _errorBack, S(4));
                        using (var pen = new Pen(_errorBorder))
                        {
                            DrawRound(g, r, pen, S(4));
                        }
                        var textRect = Rectangle.Inflate(r, -S(6), -S(5));
                        TextRenderer.DrawText(g, el.Text, Font, textRect, _errorText, TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
                        break;
                    case ElementKind.Circle:
                        if (hover)
                        {
                            FillRound(g, r, _hoverBack, S(6));
                        }
                        TextRenderer.DrawText(g, CircleText(el.Circle), _circleFont, new Rectangle(r.X + S(4), r.Y, r.Width - S(4), r.Height), _circleColor, DrawFlags);
                        break;
                    case ElementKind.Section:
                        PaintSection(g, el, r, hover);
                        break;
                    case ElementKind.Item:
                        PaintChip(g, el, r, hover);
                        break;
                    case ElementKind.EmptyNote:
                        TextRenderer.DrawText(g, el.Text, _smallFont, r, _grayText, DrawFlags);
                        break;
                }
                if (_dragging && ReferenceEquals(el, _dropTarget) && _dropKind != DropKind.None)
                {
                    using var pen = new Pen(_dropColor, S(2));
                    DrawRound(g, Rectangle.Inflate(r, -1, -1), pen, S(6));
                }
            }
        }

        private void PaintSection(Graphics g, Element el, Rectangle r, bool hover)
        {
            SectionView section = el.Section;
            if (hover)
            {
                FillRound(g, r, _hoverBack, S(4));
            }
            int fh = Font.Height;
            int x = r.X + S(2);
            TextRenderer.DrawText(g, section.IsExpanded ? "▾" : "▸", Font, new Rectangle(x, r.Y, fh, r.Height), _grayText, MeasureFlags | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            x += fh + S(4);
            int dot = S(10);
            using (var brush = new SolidBrush(section.Color))
            {
                g.FillEllipse(brush, x, r.Y + (r.Height - dot) / 2, dot, dot);
            }
            x += dot + S(6);
            int nameWidth = Measure(section.Name, _boldFont).Width;
            TextRenderer.DrawText(g, section.Name, _boldFont, new Rectangle(x, r.Y, Math.Max(0, Math.Min(nameWidth + 1, r.Right - x)), r.Height), _textColor, DrawFlags);
            x += nameWidth + S(8);
            if (x < r.Right)
            {
                TextRenderer.DrawText(g, section.Items.Count.ToString(), _smallFont, new Rectangle(x, r.Y, r.Right - x, r.Height), _grayText, DrawFlags);
            }
        }

        private void PaintChip(Graphics g, Element el, Rectangle r, bool hover)
        {
            FillRound(g, r, hover ? _chipHoverBack : _chipBack, S(6));
            using (var pen = new Pen(hover ? _chipHoverBorder : _chipBorder))
            {
                DrawRound(g, r, pen, S(6));
            }
            using (var brush = new SolidBrush(el.Section.Color))
            {
                g.FillRectangle(brush, r.X + S(5), r.Y + S(6), S(3), r.Height - S(12));
            }
            var textRect = new Rectangle(r.X + S(12), r.Y, r.Width - S(18), r.Height);
            TextRenderer.DrawText(g, ChipText(el.Item), Font, textRect, _textColor, DrawFlags);
        }

        private static GraphicsPath RoundPath(Rectangle r, int radius)
        {
            var path = new GraphicsPath();
            int d = Math.Max(1, Math.Min(radius * 2, Math.Min(r.Width, r.Height)));
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d - 1, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d - 1, r.Bottom - d - 1, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d - 1, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        private static void FillRound(Graphics g, Rectangle r, Color color, int radius)
        {
            using var path = RoundPath(r, radius);
            using var brush = new SolidBrush(color);
            g.FillPath(brush, path);
        }

        private static void DrawRound(Graphics g, Rectangle r, Pen pen, int radius)
        {
            using var path = RoundPath(r, radius);
            g.DrawPath(pen, path);
        }

        // ---------------------------------------------------------------- マウス

        /// <summary>この位置(コントロールの座標)にある、クリックできるもの。無ければ null(=何もない所)</summary>
        public Element HitTest(Point client)
        {
            var p = new Point(client.X, client.Y - AutoScrollPosition.Y);
            for (int i = _elements.Count - 1; i >= 0; i--)
            {
                Element el = _elements[i];
                if (el.IsHittable && el.Bounds.Contains(p))
                {
                    return el;
                }
            }
            return null;
        }

        /// <summary>元を先へ落としたら何をするか(MagicLauncher のドラッグと同じ組み合わせだけ)</summary>
        public static DropKind DropKindFor(Element source, Element target)
        {
            if (source == null || target == null || ReferenceEquals(source, target))
            {
                return DropKind.None;
            }
            switch (source.Kind)
            {
                case ElementKind.Circle when target.Kind == ElementKind.Circle && target.Circle != source.Circle:
                    return DropKind.SwapCircles;
                case ElementKind.Section when !source.Section.IsUntagged && target.Kind == ElementKind.Section && !target.Section.IsUntagged && target.Section != source.Section:
                    return DropKind.SwapSections;
                case ElementKind.Section when !source.Section.IsUntagged && target.Kind == ElementKind.Circle && target.Circle != source.Section.Circle:
                    return DropKind.MoveSection;
                case ElementKind.Item when target.Kind == ElementKind.Item && target.Item.Section == source.Item.Section && target.Item != source.Item:
                    return DropKind.SwapItems;
                default:
                    return DropKind.None;
            }
        }

        private static bool IsDraggable(Element el)
        {
            return el != null && (el.Kind == ElementKind.Circle || el.Kind == ElementKind.Item || (el.Kind == ElementKind.Section && !el.Section.IsUntagged));
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            if (e.Button == MouseButtons.Left)
            {
                _press = HitTest(e.Location);
                _pressPoint = e.Location;
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_press != null && (e.Button & MouseButtons.Left) != 0)
            {
                Size drag = SystemInformation.DragSize;
                if (!_dragging && IsDraggable(_press) && (Math.Abs(e.X - _pressPoint.X) > drag.Width || Math.Abs(e.Y - _pressPoint.Y) > drag.Height))
                {
                    _dragging = true;
                    Capture = true;
                    _toolTip.Hide(this);
                }
                if (_dragging)
                {
                    AutoScrollWhileDragging(e.Location);
                    Element target = HitTest(e.Location);
                    DropKind kind = DropKindFor(_press, target);
                    if (!ReferenceEquals(target, _dropTarget) || kind != _dropKind)
                    {
                        _dropTarget = target;
                        _dropKind = kind;
                        Invalidate();
                    }
                    Cursor = kind == DropKind.None ? Cursors.No : Cursors.SizeAll;
                    return;
                }
            }
            UpdateHover(HitTest(e.Location));
        }

        // 端まで持っていったら少しずつ送る(見えていない所へも落とせるように)
        private void AutoScrollWhileDragging(Point p)
        {
            int edge = S(24);
            int step = 0;
            if (p.Y < edge)
            {
                step = -S(12);
            }
            else if (p.Y > ClientSize.Height - edge)
            {
                step = S(12);
            }
            if (step != 0)
            {
                int current = -AutoScrollPosition.Y;
                AutoScrollPosition = new Point(0, Math.Max(0, current + step));
                Invalidate();
            }
        }

        private void UpdateHover(Element hit)
        {
            if (ReferenceEquals(hit, _hover))
            {
                return;
            }
            _hover = hit;
            Cursor = hit != null ? Cursors.Hand : Cursors.Default;
            string tip = hit?.Kind switch
            {
                ElementKind.Item => hit.Item.ToolTipText,
                ElementKind.MenuButton => "メニュー\n設定ファイル: " + _configToolTip,
                ElementKind.AddButton => "項目を登録",
                _ => null,
            };
            _toolTip.SetToolTip(this, tip);
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left)
            {
                if (_dragging)
                {
                    Element source = _press;
                    Element target = _dropTarget;
                    DropKind kind = _dropKind;
                    CancelDrag();
                    if (kind != DropKind.None)
                    {
                        DropRequested?.Invoke(source, target, kind);
                    }
                    return;
                }
                Element pressed = _press;
                _press = null;
                Element hit = HitTest(e.Location);
                if (pressed == null || !ReferenceEquals(pressed, hit))
                {
                    return;
                }
                switch (hit.Kind)
                {
                    case ElementKind.Item:
                        ItemActivated?.Invoke(hit.Item, (ModifierKeys & Keys.Control) != 0);
                        break;
                    case ElementKind.Section:
                        SectionToggled?.Invoke(hit.Section);
                        break;
                    case ElementKind.AddButton:
                        Rectangle ar = hit.Bounds;
                        AddButtonClicked?.Invoke(PointToScreen(new Point(ar.Left, ar.Bottom + AutoScrollPosition.Y)));
                        break;
                    case ElementKind.MenuButton:
                        Rectangle r = hit.Bounds;
                        MenuButtonClicked?.Invoke(PointToScreen(new Point(r.Left, r.Bottom + AutoScrollPosition.Y)));
                        break;
                }
            }
            else if (e.Button == MouseButtons.Right && !_dragging)
            {
                Element hit = HitTest(e.Location);
                if (hit != null && hit.Kind != ElementKind.MenuButton && hit.Kind != ElementKind.AddButton)
                {
                    ElementMenuRequested?.Invoke(hit, PointToScreen(e.Location));
                }
                else if (hit == null)
                {
                    EmptyRightClicked?.Invoke();
                }
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (!_dragging)
            {
                UpdateHover(null);
            }
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (_dragging && !Capture)
            {
                CancelDrag();
            }
        }
    }
}
