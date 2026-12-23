using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Launcher.Services;
using StandardTemplate;

namespace LightLauncher
{
    /// <summary>
    /// ランチャーの窓。ふだんは隠れていて(タスクトレイに常駐)、ジェスチャー・ショートカットキー・トレイから呼ばれたら出る。
    /// 設定ファイルは MagicLauncher(魔法陣ランチャー)・WPF 版 Launcher と共通。画面は「読む → 組み立てる」だけで、
    /// 変更は毎回 ConfigService がディスクの内容を読み直して差分だけ当てる(魔法陣側の変更を消さない)。
    ///
    /// 隠れるとき: 何もない所を右クリック・Esc・×・ほかの窓をクリック(設定で切れる)・項目を起動(Ctrl+クリックなら隠れない)。
    /// 隠れたら読み直しの時計を止め、使っていないメモリを Windows に返す。
    /// </summary>
    internal sealed class LauncherForm : Form
    {
        private const int HotkeyId = 1;

        // 魔法陣ランチャーや手での編集を取り込む間隔(出ている間だけ。MagicLauncher の画面と同じ 10 秒)
        private static readonly TimeSpan _pollInterval = TimeSpan.FromSeconds(10);

        private readonly ConfigService _config = new ConfigService(null, Path.Combine(LocalSettings.DataDir, "launcher.json"));
        private readonly LocalSettings _settings;
        private readonly LauncherView _view;
        private readonly Timer _pollTimer;
        private readonly LaunchHotkeys _launchHotkeys = new LaunchHotkeys();

        private string _loadedVersion;
        private int _modal;
        private bool _menuOpen;
        private bool _exiting;
        private long _autoHiddenAt;

        public LauncherForm(LocalSettings settings)
        {
            _settings = settings;
            Text = "LightLauncher";
            FormBorderStyle = FormBorderStyle.SizableToolWindow;
            ShowInTaskbar = false;
            TopMost = true;
            KeyPreview = true;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96F, 96F);
            Font = new Font("Yu Gothic UI", 9.75F);
            MinimumSize = new Size(240, 200);
            Size = new Size(_settings.Width > 0 ? _settings.Width : 420, _settings.Height > 0 ? _settings.Height : 520);

            _view = new LauncherView { Dock = DockStyle.Fill };
            _view.ItemActivated += LaunchItem;
            _view.SectionToggled += ToggleSection;
            _view.ElementMenuRequested += ShowElementMenu;
            _view.EmptyRightClicked += () => HideToTray();
            _view.MenuButtonClicked += p => ShowMenu(CreateAppMenu(false), p);
            _view.AddButtonClicked += p => RegisterItem("");
            _view.DropRequested += Drop;
            Controls.Add(_view);
            WinFormsDarkTheme.Attach(this);

            _pollTimer = new Timer { Interval = (int)_pollInterval.TotalMilliseconds };
            _pollTimer.Tick += (s, e) => ReloadIfChanged();

            LoadConfig();
        }

        /// <summary>トレイ・≡ の「終了」</summary>
        public event Action ExitRequested;

        /// <summary>ジェスチャーの使う・使わないを切り替えた</summary>
        public event Action GestureSettingChanged;

        /// <summary>ショートカットキーを変えた(トレイの説明を書き直す)</summary>
        public event Action HotkeyChanged;

        /// <summary>ショートカットキーを登録できたか(使っていない・ほかのアプリが使っているときは false)</summary>
        public bool HotkeyRegistered { get; private set; }

        /// <summary>ホットキーのうち、登録できなかったもの</summary>
        public IReadOnlyList<LaunchHotkey> UnavailableLaunchHotkeys => _launchHotkeys.Unavailable;

        /// <summary>ホットキーで起動できなかった(窓は隠れているので、トレイから知らせる)</summary>
        public event Action<string> LaunchHotkeyFailed;

        // ---------------------------------------------------------------- 出す・隠す

        /// <summary>anchor(物理ピクセル)を真ん中にして出す。はみ出すならモニターの作業領域の中へ寄せる</summary>
        public void ShowAt(Point anchor)
        {
            ReloadIfChanged();
            Rectangle area = Screen.FromPoint(anchor).WorkingArea;
            int x = Math.Max(area.Left, Math.Min(anchor.X - Width / 2, area.Right - Width));
            int y = Math.Max(area.Top, Math.Min(anchor.Y - Height / 2, area.Bottom - Height));
            Location = new Point(x, y);
            if (!Visible)
            {
                Show();
            }
            BringToForeground();
            // 出したらすぐ打てるように検索欄へ(前回の言葉は消して全部見せる)
            _view.ClearSearch();
            _view.FocusSearch();
            _pollTimer.Start();
        }

        /// <summary>トレイのアイコンを押したとき(出ていれば隠す)</summary>
        public void ToggleFromTray()
        {
            // トレイを押した瞬間に「ほかをクリックした」で隠れた直後なら、出し直さない
            if (Visible || Environment.TickCount64 - _autoHiddenAt < 400)
            {
                HideToTray();
                return;
            }
            ShowAt(Cursor.Position);
        }

        public void HideToTray()
        {
            _view.CancelDrag();
            _pollTimer.Stop();
            if (Visible)
            {
                Hide();
            }
            TrimMemory();
        }

        /// <summary>使っていないメモリを Windows に返す(常駐中は窓を描かないので、出すときに戻ってくる分だけでよい)</summary>
        public static void TrimMemory()
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Native.SetProcessWorkingSetSize(Native.GetCurrentProcess(), (IntPtr)(-1), (IntPtr)(-1));
        }

        // ほかのアプリが前にいても確実に手前へ(Windows は裏のアプリが勝手に前に出るのを止めるので、入力を一時的につなぐ)
        private void BringToForeground()
        {
            IntPtr fg = Native.GetForegroundWindow();
            uint fgThread = Native.GetWindowThreadProcessId(fg, out _);
            uint me = Native.GetCurrentThreadId();
            if (fg != IntPtr.Zero && fgThread != me)
            {
                Native.AttachThreadInput(me, fgThread, true);
                Native.SetForegroundWindow(Handle);
                Native.BringWindowToTop(Handle);
                Native.AttachThreadInput(me, fgThread, false);
            }
            else
            {
                Native.SetForegroundWindow(Handle);
            }
            Activate();
        }

        public void ExitNow()
        {
            _exiting = true;
            Close();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            RegisterHotkey();
            RegisterLaunchHotkeys();
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            UnregisterHotkey();
            _launchHotkeys.Unregister(Handle);
            base.OnHandleDestroyed(e);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_HOTKEY && (int)m.WParam == HotkeyId)
            {
                if (Visible && ContainsFocus)
                {
                    HideToTray();
                }
                else
                {
                    ShowAt(Cursor.Position);
                }
                return;
            }
            if (m.Msg == Native.WM_HOTKEY && _launchHotkeys.Find((int)m.WParam) is LaunchHotkey hotkey)
            {
                RunLaunchHotkey(hotkey);
                return;
            }
            base.WndProc(ref m);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_exiting && e.CloseReason == CloseReason.UserClosing)
            {
                // × は終了ではなく隠すだけ(終了はトレイか ≡ の「終了」)
                e.Cancel = true;
                HideToTray();
                return;
            }
            base.OnFormClosing(e);
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if (_settings.HideOnDeactivate && Visible && _modal == 0 && !_menuOpen && !_view.IsDragging)
            {
                // メニューやダイアログへ移った直後かもしれないので、落ち着いてから確かめる
                BeginInvoke(new Action(() =>
                {
                    if (Visible && !ContainsFocus && Form.ActiveForm == null && _modal == 0 && !_menuOpen)
                    {
                        _autoHiddenAt = Environment.TickCount64;
                        HideToTray();
                    }
                }));
            }
        }

        protected override void OnResizeEnd(EventArgs e)
        {
            base.OnResizeEnd(e);
            // 大きさは 96dpi のときの値で覚える(モニターの拡大率が変わっても同じ見た目に)
            _settings.Width = Width * 96 / DeviceDpi;
            _settings.Height = Height * 96 / DeviceDpi;
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.F))
            {
                _view.FocusSearch();
                return true;
            }
            if (keyData == Keys.Escape)
            {
                if (_view.IsDragging)
                {
                    _view.CancelDrag();
                }
                else if (_view.ClearSearch())
                {
                    // 検索の言葉を消しただけ(もう一度 Esc で隠れる)
                }
                else
                {
                    HideToTray();
                }
                return true;
            }
            if (keyData == Keys.F5)
            {
                LoadConfig();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void RegisterHotkey()
        {
            UnregisterHotkey();
            if (!TryParseHotkey(_settings.Hotkey, out uint modifiers, out uint key))
            {
                return;
            }
            HotkeyRegistered = Native.RegisterHotKey(Handle, HotkeyId, modifiers | Native.MOD_NOREPEAT, key);
        }

        private void UnregisterHotkey()
        {
            if (HotkeyRegistered)
            {
                Native.UnregisterHotKey(Handle, HotkeyId);
                HotkeyRegistered = false;
            }
        }

        // ショートカットキーを変える(≡・トレイの「ショートカットキーを変更...」)。入れる間は今のキーを外しておく(押したキーが欄に届くように)
        private void ChangeHotkey()
        {
            string before = _settings.Hotkey;
            UnregisterHotkey();
            _launchHotkeys.Unregister(Handle); // 欄で押したときに起動してしまわないように
            bool changed = false;
            try
            {
                using var dialog = new HotkeyDialog(before, text =>
                {
                    if (text.Length == 0)
                    {
                        return null;
                    }
                    if (!TryParseHotkey(text, out uint modifiers, out uint key))
                    {
                        return $"「{text}」はショートカットキーにできません。";
                    }
                    LaunchHotkey same = _settings.LaunchHotkeys.FirstOrDefault(h => LaunchHotkeys.SameKey(h.Key, text));
                    if (same != null)
                    {
                        return $"{text} は、ホットキーで「{LaunchHotkeys.DisplayName(same.Path)}」に使っています。別のキーにしてください。";
                    }
                    if (!Native.RegisterHotKey(Handle, HotkeyId, modifiers | Native.MOD_NOREPEAT, key))
                    {
                        return $"{text} は、ほかのアプリか Windows がもう使っています。別のキーにしてください。";
                    }
                    HotkeyRegistered = true;
                    return null;
                });
                changed = WithModal(() => dialog.ShowDialog(this)) == DialogResult.OK;
                if (changed)
                {
                    _settings.Hotkey = dialog.Result;
                }
            }
            finally
            {
                if (!changed)
                {
                    RegisterHotkey();
                }
                RegisterLaunchHotkeys();
            }
            HotkeyChanged?.Invoke();
        }

        // ---------------------------------------------------------------- ホットキー(exe・bat の起動)

        private void RegisterLaunchHotkeys() => _launchHotkeys.Register(Handle, _settings.LaunchHotkeys);

        private void RunLaunchHotkey(LaunchHotkey hotkey)
        {
            try
            {
                LaunchHotkeys.Launch(hotkey.Path);
            }
            catch (Exception ex)
            {
                LaunchHotkeyFailed?.Invoke($"{hotkey.Key} で起動できませんでした。\n{hotkey.Path}\n{ex.Message}");
            }
        }

        // ホットキーの一覧を開く。開いている間は自分のキーを全部外しておく(押したキーが欄に届き、起動もしないように)
        private void EditLaunchHotkeys()
        {
            List<LaunchHotkey> unavailable = _launchHotkeys.Unavailable.ToList();
            UnregisterHotkey();
            _launchHotkeys.Unregister(Handle);
            try
            {
                using var dialog = new LaunchHotkeysDialog(_settings.LaunchHotkeys, unavailable,
                    (key, others) => LaunchHotkeys.Check(Handle, key, others, _settings.Hotkey));
                if (WithModal(() => dialog.ShowDialog(this)) == DialogResult.OK)
                {
                    _settings.LaunchHotkeys = dialog.Result;
                }
            }
            finally
            {
                RegisterHotkey();
                RegisterLaunchHotkeys();
            }
        }

        private string HotkeyMenuText()
        {
            string current = _settings.Hotkey;
            return "ショートカットキーを変更...（いま: " + (current.Length == 0 ? "使わない" : current + (HotkeyRegistered ? "" : "。使えていません")) + "）";
        }

        /// <summary>「Ctrl+Alt+Space」のような書き方をショートカットキーにする。空・読めないなら false</summary>
        public static bool TryParseHotkey(string text, out uint modifiers, out uint key)
        {
            modifiers = 0;
            key = 0;
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }
            foreach (string raw in text.Split('+'))
            {
                string part = raw.Trim();
                switch (part.ToLowerInvariant())
                {
                    case "ctrl":
                    case "control":
                        modifiers |= Native.MOD_CONTROL;
                        continue;
                    case "alt":
                        modifiers |= Native.MOD_ALT;
                        continue;
                    case "shift":
                        modifiers |= Native.MOD_SHIFT;
                        continue;
                    case "win":
                        modifiers |= Native.MOD_WIN;
                        continue;
                }
                // 数字はキーの名前(D1)でなく「1」と書く。そのまま Enum に渡すと番号とみなされて別のキーになる
                if (part.Length > 0 && part.All(char.IsAsciiDigit))
                {
                    part = part.Length == 1 ? "D" + part : "";
                }
                if (key != 0 || !Enum.TryParse(part, true, out Keys k) || k == Keys.None || (k & Keys.Modifiers) != 0)
                {
                    return false;
                }
                key = (uint)k;
            }
            return key != 0 && modifiers != 0;
        }

        // ---------------------------------------------------------------- 読み込み

        private void ReloadIfChanged()
        {
            if (_config.GetVersionToken() != _loadedVersion)
            {
                LoadConfig();
            }
        }

        /// <summary>
        /// 設定を読み込み直して画面に反映する。読めなかった(手で編集している途中の書き間違い等)ときは警告を出し、
        /// 読めるまで書き込みは ConfigService が拒否する。画面は最後に読めた内容のまま。
        /// </summary>
        private void LoadConfig()
        {
            _loadedVersion = _config.GetVersionToken();
            ConfigSnapshot snapshot = _config.Load();
            ConfigLocation location = snapshot.Location;
            string label = "📄 " + Path.GetFileName(location.FullPath) + (location.IsDefault ? "（既定の場所。魔法陣ランチャーとはまだ共有していません）" : "");
            if (snapshot.Error == null)
            {
                _view.SetContent(ViewData.Build(snapshot.Data, _settings.IsExpanded), label, location.FullPath, null);
            }
            else
            {
                _view.SetContent(_view.Circles.ToList(), label, location.FullPath,
                    $"⚠ 設定ファイルを読めません（直してから ≡ →「設定ファイル」→「再読み込み」してください。読めるまで変更は保存しません）\n{snapshot.Error}");
            }
        }

        /// <summary>変更を設定ファイルに書き、読み直して画面に反映する</summary>
        private void RunChange(Action change)
        {
            try
            {
                change();
            }
            catch (ConfigException ex)
            {
                WithModal(() => MessageBox.Show(this, ex.Message, "保存できませんでした", MessageBoxButtons.OK, MessageBoxIcon.Warning));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // 保存先(ネットワークドライブ・クラウド同期フォルダ等)に書けないときも、アプリごと落ちないようにする
                WithModal(() => MessageBox.Show(this, $"設定を保存できませんでした。\n\n{_config.GetLocation().FullPath}\n\n{ex.Message}", "保存エラー", MessageBoxButtons.OK, MessageBoxIcon.Error));
            }
            LoadConfig();
        }

        // ダイアログ・確認の間は「ほかをクリックしたら隠す」を止める
        private T WithModal<T>(Func<T> show)
        {
            _modal++;
            try
            {
                return show();
            }
            finally
            {
                _modal--;
            }
        }

        // ---------------------------------------------------------------- 起動・開閉

        private void LaunchItem(ItemView item, bool keepOpen)
        {
            try
            {
                LaunchService.Launch(item.Path);
            }
            catch (Exception ex)
            {
                WithModal(() => MessageBox.Show(this, $"起動に失敗しました。\n\nリンク先: {item.Path}\n\n{ex.Message}", "起動エラー", MessageBoxButtons.OK, MessageBoxIcon.Error));
                return;
            }
            if (_settings.HideAfterLaunch && !keepOpen)
            {
                HideToTray();
            }
        }

        // セクションの開閉はこの PC の画面の状態として覚える(共有の設定ファイルには書かない)
        private void ToggleSection(SectionView section)
        {
            section.IsExpanded = !section.IsExpanded;
            _settings.SetExpanded(section.Key, section.IsExpanded);
            LoadConfig();
        }

        // ---------------------------------------------------------------- 並べ替え(ドラッグ)

        private void Drop(Element source, Element target, DropKind kind)
        {
            switch (kind)
            {
                case DropKind.SwapCircles:
                    RunChange(() => _config.SetCircleOrder(SwappedCircleOrder(source.Circle, target.Circle)));
                    break;
                case DropKind.SwapSections:
                    RunChange(() => _config.SwapTags(source.Section.Name, target.Section.Name));
                    break;
                case DropKind.MoveSection:
                    RunChange(() => _config.MoveTagToCircle(source.Section.Name, target.Circle.Name));
                    break;
                case DropKind.SwapItems:
                    RunChange(() => _config.SwapItems(source.Item.Id, target.Item.Id));
                    break;
            }
        }

        // 画面に出ている魔法陣の並びのうち2つを入れ替えた並び(MagicLauncher のドラッグと同じ)
        private List<string> SwappedCircleOrder(CircleView a, CircleView b)
        {
            List<string> order = _view.Circles.Select(c => c.Name).ToList();
            int ia = order.IndexOf(a.Name);
            int ib = order.IndexOf(b.Name);
            (order[ia], order[ib]) = (order[ib], order[ia]);
            return order;
        }

        // ---------------------------------------------------------------- メニュー

        private void ShowMenu(ContextMenuStrip menu, Point screen)
        {
            WinFormsDarkTheme.ApplyMenu(menu);
            _menuOpen = true;
            menu.Closed += (s, e) =>
            {
                _menuOpen = false;
                BeginInvoke(new Action(menu.Dispose));
            };
            menu.Show(screen);
        }

        private static ToolStripMenuItem Item(string text, Action onClick, bool enabled = true)
        {
            var item = new ToolStripMenuItem(text) { Enabled = enabled };
            item.Click += (s, e) => onClick();
            return item;
        }

        private void ShowElementMenu(Element el, Point screen)
        {
            var menu = new ContextMenuStrip();
            switch (el.Kind)
            {
                case ElementKind.Circle:
                    BuildCircleMenu(menu, el.Circle);
                    break;
                case ElementKind.Section:
                    BuildSectionMenu(menu, el.Section);
                    break;
                case ElementKind.Item:
                    BuildItemMenu(menu, el.Item);
                    break;
                default:
                    menu.Dispose();
                    return;
            }
            ShowMenu(menu, screen);
        }

        private void BuildCircleMenu(ContextMenuStrip menu, CircleView circle)
        {
            List<CircleView> circles = _view.Circles.ToList();
            int index = circles.IndexOf(circle);
            menu.Items.Add(Item("セクションを追加...", () => AddSection(circle)));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(Item("上へ", () => RunChange(() => _config.SetCircleOrder(SwappedCircleOrder(circle, circles[index - 1]))), index > 0));
            menu.Items.Add(Item("下へ", () => RunChange(() => _config.SetCircleOrder(SwappedCircleOrder(circle, circles[index + 1]))), index >= 0 && index < circles.Count - 1));
            menu.Items.Add(new ToolStripMenuItem("（見出しのドラッグでも入れ替えられます）") { Enabled = false });
        }

        private void BuildSectionMenu(ContextMenuStrip menu, SectionView section)
        {
            menu.Items.Add(Item("項目を追加...", () => AddItem(section)));
            if (section.IsUntagged)
            {
                return;
            }
            menu.Items.Add(Item("名前を変更...", () => RenameSection(section)));
            menu.Items.Add(Item("削除...", () => DeleteSection(section)));
            menu.Items.Add(new ToolStripSeparator());

            List<SectionView> siblings = section.Circle.Sections.Where(s => !s.IsUntagged).ToList();
            int index = siblings.IndexOf(section);
            menu.Items.Add(Item("上へ", () => RunChange(() => _config.SwapTags(section.Name, siblings[index - 1].Name)), index > 0));
            menu.Items.Add(Item("下へ", () => RunChange(() => _config.SwapTags(section.Name, siblings[index + 1].Name)), index >= 0 && index < siblings.Count - 1));

            var move = new ToolStripMenuItem("魔法陣へ移動");
            foreach (CircleView circle in _view.Circles)
            {
                if (circle != section.Circle)
                {
                    move.DropDownItems.Add(Item("🔮 " + circle.Name, () => RunChange(() => _config.MoveTagToCircle(section.Name, circle.Name))));
                }
            }
            if (move.DropDownItems.Count > 0)
            {
                move.DropDownItems.Add(new ToolStripSeparator());
            }
            move.DropDownItems.Add(Item("新しい魔法陣...", () => MoveSectionToNewCircle(section)));
            menu.Items.Add(move);
            menu.Items.Add(new ToolStripMenuItem("（見出しのドラッグでも入れ替え・移動できます）") { Enabled = false });
        }

        private void BuildItemMenu(ContextMenuStrip menu, ItemView item)
        {
            var open = Item("開く", () => LaunchItem(item, false));
            open.Font = new Font(open.Font, FontStyle.Bold);
            menu.Items.Add(open);
            if (!ConfigService.IsUrl(item.Path))
            {
                menu.Items.Add(Item("ファイルの場所を開く", () => OpenLocation(item)));
            }
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(Item("編集...", () => EditItem(item)));
            menu.Items.Add(Item("削除...", () => DeleteItem(item)));
            menu.Items.Add(new ToolStripSeparator());
            List<ItemView> siblings = item.Section.Items;
            int index = siblings.IndexOf(item);
            menu.Items.Add(Item("前へ", () => RunChange(() => _config.SwapItems(item.Id, siblings[index - 1].Id)), index > 0));
            menu.Items.Add(Item("後ろへ", () => RunChange(() => _config.SwapItems(item.Id, siblings[index + 1].Id)), index >= 0 && index < siblings.Count - 1));
        }

        /// <summary>トレイと ≡ のメニュー(withShow はトレイ用に「表示」を付ける)</summary>
        public ContextMenuStrip CreateAppMenu(bool withShow)
        {
            var menu = new ContextMenuStrip();
            if (withShow)
            {
                var show = Item("表示", () => ShowAt(Cursor.Position));
                show.Font = new Font(show.Font, FontStyle.Bold);
                menu.Items.Add(show);
                menu.Items.Add(new ToolStripSeparator());
            }
            var gesture = new ToolStripMenuItem(GestureMenuText());
            var recordGesture = Item("ジェスチャーを記録...（出すときの形を変える）", RecordGesture);
            var hideOnDeactivate = new ToolStripMenuItem("ほかの窓をクリックしたら隠す");
            var hideAfterLaunch = new ToolStripMenuItem("起動したら隠す（Ctrl+クリックなら隠さない）");
            var hotkey = Item(HotkeyMenuText(), ChangeHotkey);
            var startup = new ToolStripMenuItem("PC 起動時に自動で起動する");
            var darkMode = new ToolStripMenuItem("ダークモード");
            darkMode.Click += (s, e) => WinFormsDarkTheme.SetDark(!WinFormsDarkTheme.IsDark);
            startup.Click += (s, e) => ToggleStartup();
            gesture.Click += (s, e) =>
            {
                _settings.Gesture = !_settings.Gesture;
                GestureSettingChanged?.Invoke();
            };
            hideOnDeactivate.Click += (s, e) => _settings.HideOnDeactivate = !_settings.HideOnDeactivate;
            hideAfterLaunch.Click += (s, e) => _settings.HideAfterLaunch = !_settings.HideAfterLaunch;
            menu.Opening += (s, e) =>
            {
                gesture.Checked = _settings.Gesture;
                gesture.Text = GestureMenuText();
                hideOnDeactivate.Checked = _settings.HideOnDeactivate;
                hideAfterLaunch.Checked = _settings.HideAfterLaunch;
                hotkey.Text = HotkeyMenuText();
                startup.Checked = StartupRegistration.IsRegistered();
                darkMode.Checked = WinFormsDarkTheme.IsDark;
            };
            menu.Items.Add(Item("＋ 項目を登録...", () => RegisterItem("")));
            menu.Items.Add(Item("スタートのピン留めを一括登録...", RegisterStartPins));
            var addMore = new ToolStripMenuItem("セクション・魔法陣を追加");
            addMore.DropDownOpening += (s, e) =>
            {
                addMore.DropDownItems.Clear();
                FillAddMenu(addMore.DropDownItems);
            };
            addMore.DropDownItems.Add(new ToolStripMenuItem("…"));
            menu.Items.Add(addMore);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(Item("ホットキー...（キーで exe・bat を起動する）", EditLaunchHotkeys));
            var options = new ToolStripMenuItem("設定");
            options.DropDownItems.Add(gesture);
            options.DropDownItems.Add(recordGesture);
            options.DropDownItems.Add(hideOnDeactivate);
            options.DropDownItems.Add(hideAfterLaunch);
            options.DropDownItems.Add(hotkey);
            options.DropDownItems.Add(startup);
            options.DropDownItems.Add(darkMode);
            menu.Items.Add(options);
            var configFile = new ToolStripMenuItem("設定ファイル");
            configFile.DropDownItems.Add(Item("再読み込み", LoadConfig));
            configFile.DropDownItems.Add(Item("設定ファイルを開く", OpenConfigFile));
            configFile.DropDownItems.Add(Item("設定ファイルの場所を変更...", ChangeConfigPath));
            configFile.DropDownItems.Add(Item("この PC の設定を開く（除外するアプリなど。変えたら再起動）", OpenLocalSettings));
            menu.Items.Add(configFile);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(Item("終了", () => ExitRequested?.Invoke()));
            WinFormsDarkTheme.AttachMenu(menu);
            return menu;
        }

        // PC 起動時の自動起動(Windows のスタートアップ)を入れる・外す
        private void ToggleStartup()
        {
            bool enable = !StartupRegistration.IsRegistered();
            bool ok = enable ? StartupRegistration.Register(StartupRegistration.CurrentExePath) : StartupRegistration.Unregister();
            if (!ok)
            {
                WithModal(() => MessageBox.Show(this, "スタートアップへの登録を変えられませんでした。", "LightLauncher", MessageBoxButtons.OK, MessageBoxIcon.Warning));
            }
        }

        private string GestureMenuText()
        {
            return "マウスジェスチャー（右ボタンを押しながら" + (_settings.GestureStroke == null ? "時計回りに円）" : "記録した形）");
        }

        // ジェスチャーの形を記録し直す(保存したらすぐフックに反映する)
        private void RecordGesture()
        {
            using var dialog = new GestureRecordDialog(_settings.GestureStroke);
            if (WithModal(() => dialog.ShowDialog(this)) != DialogResult.OK)
            {
                return;
            }
            _settings.GestureStroke = dialog.Result;
            if (dialog.Result != null && !_settings.Gesture)
            {
                _settings.Gesture = true;
            }
            GestureSettingChanged?.Invoke();
        }

        // ---------------------------------------------------------------- 新規登録

        /// <summary>セクション・魔法陣の追加メニューの中身(項目は ＋ の1画面で登録する)</summary>
        private void FillAddMenu(ToolStripItemCollection items)
        {
            List<CircleView> circles = _view.Circles.ToList();

            // セクション: どの魔法陣に置くかを選ぶ
            var addSection = new ToolStripMenuItem("セクションを追加");
            foreach (CircleView circle in circles)
            {
                CircleView target = circle;
                addSection.DropDownItems.Add(Item("🔮 " + circle.Name, () => AddSection(target)));
            }
            if (circles.Count > 0)
            {
                addSection.DropDownItems.Add(new ToolStripSeparator());
            }
            addSection.DropDownItems.Add(Item("新しい魔法陣に...", AddCircle));
            items.Add(addSection);

            items.Add(Item("魔法陣を追加...", AddCircle));
        }

        // 新しい魔法陣を作る(魔法陣は最初のセクションと一緒に作られる。設定ファイルの上で魔法陣は「セクションの置き場」のため)
        private void AddCircle()
        {
            using var circleDialog = new TextInputDialog("魔法陣を追加", "新しい魔法陣の名前");
            if (WithModal(() => circleDialog.ShowDialog(this)) != DialogResult.OK)
            {
                return;
            }
            string circle = circleDialog.InputText;
            if (_view.Circles.Any(c => string.Equals(c.Name, circle, StringComparison.OrdinalIgnoreCase)))
            {
                WithModal(() => MessageBox.Show(this, $"「{circle}」という魔法陣はもうあります。", "確認", MessageBoxButtons.OK, MessageBoxIcon.Warning));
                return;
            }
            using var sectionDialog = new TextInputDialog("魔法陣を追加", $"「{circle}」の最初のセクションの名前（魔法陣はセクションと一緒に作られます）", circle);
            if (WithModal(() => sectionDialog.ShowDialog(this)) != DialogResult.OK)
            {
                return;
            }
            RunChange(() => _config.AddTag(sectionDialog.InputText, circle));
        }

        // ---------------------------------------------------------------- 編集

        private void AddSection(CircleView circle)
        {
            using var dialog = new TextInputDialog("セクションを追加", $"「{circle.Name}」に追加するセクション名");
            if (WithModal(() => dialog.ShowDialog(this)) != DialogResult.OK)
            {
                return;
            }
            RunChange(() => _config.AddTag(dialog.InputText, circle.Name));
        }

        private void RenameSection(SectionView section)
        {
            using var dialog = new TextInputDialog("セクション名の変更", "新しいセクション名", section.Name);
            if (WithModal(() => dialog.ShowDialog(this)) != DialogResult.OK)
            {
                return;
            }
            string newName = dialog.InputText;
            RunChange(() =>
            {
                _config.RenameTag(section.Name, newName);
                _settings.Rename(section.Key, newName);
            });
        }

        private void DeleteSection(SectionView section)
        {
            int moving = section.Items.Count(i => i.Tags.Count > 1);
            int deleting = section.Items.Count - moving;
            string detail = section.Items.Count == 0
                ? "（中に項目はありません）"
                : $"（中の項目 {section.Items.Count} 件のうち、{deleting} 件は削除されます" + (moving > 0 ? $"。ほかのタグも付いている {moving} 件は、そのタグのセクションへ移ります）" : "）");
            DialogResult result = WithModal(() => MessageBox.Show(this,
                $"セクション「{section.Name}」を削除します。\n{detail}\n魔法陣ランチャーからも消えます。よろしいですか？",
                "確認", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2));
            if (result == DialogResult.Yes)
            {
                RunChange(() => _config.DeleteTag(section.Name));
            }
        }

        private void MoveSectionToNewCircle(SectionView section)
        {
            using var dialog = new TextInputDialog("新しい魔法陣へ移動", $"「{section.Name}」を置く新しい魔法陣の名前");
            if (WithModal(() => dialog.ShowDialog(this)) != DialogResult.OK)
            {
                return;
            }
            RunChange(() => _config.MoveTagToCircle(section.Name, dialog.InputText));
        }

        private void AddItem(SectionView section)
        {
            RegisterItem(section.IsUntagged ? "" : section.Name);
        }

        /// <summary>項目の新規登録(1画面)。initialTag は最初から入れておくタグ</summary>
        private void RegisterItem(string initialTag)
        {
            var known = _view.Circles.SelectMany(c => c.Sections).Where(s => !s.IsUntagged)
                .Select(s => new KeyValuePair<string, Color>(s.Name, s.Color)).ToList();
            using var dialog = new ItemRegisterDialog(known, initialTag);
            if (WithModal(() => dialog.ShowDialog(this)) != DialogResult.OK)
            {
                return;
            }
            RunChange(() => _config.AddItem(dialog.ItemTags, dialog.ItemName, dialog.ItemPath, dialog.ItemEmoji, dialog.ItemNote));
        }

        /// <summary>スタートメニューのピン留めを、選んでまとめて登録する</summary>
        private void RegisterStartPins()
        {
            LoadConfig(); // 隠れている間は読み直していないので、登録済みの判定の前に最新にする
            List<SectionView> sections = _view.Circles.SelectMany(c => c.Sections).ToList();
            using var dialog = new StartPinsDialog(StartPins.Load,
                sections.SelectMany(s => s.Items).Select(i => i.Path), sections.Where(s => !s.IsUntagged).Select(s => s.Name));
            if (WithModal(() => dialog.ShowDialog(this)) != DialogResult.OK)
            {
                return;
            }
            RunChange(() => _config.AddItems(dialog.SectionName, dialog.SelectedPins.Select(p => new KeyValuePair<string, string>(p.Name, p.Path))));
        }

        private void EditItem(ItemView item)
        {
            using var dialog = new ItemEditDialog("項目の編集", item.Name, item.Path);
            if (WithModal(() => dialog.ShowDialog(this)) != DialogResult.OK)
            {
                return;
            }
            RunChange(() => _config.UpdateItem(item.Id, dialog.ItemTitle, dialog.ItemPath));
        }

        private void DeleteItem(ItemView item)
        {
            DialogResult result = WithModal(() => MessageBox.Show(this, $"項目「{item.Title}」を削除してよろしいですか？\n（魔法陣ランチャーからも消えます）",
                "確認", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2));
            if (result == DialogResult.Yes)
            {
                RunChange(() => _config.DeleteItem(item.Id));
            }
        }

        private void OpenLocation(ItemView item)
        {
            string path = ConfigService.ExpandEnv(ConfigService.StripQuotes(item.Path));
            try
            {
                if (Directory.Exists(path))
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
                }
                else
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
                }
                HideToTray();
            }
            catch (Exception ex)
            {
                WithModal(() => MessageBox.Show(this, $"ファイルの場所を開けませんでした。\n\n{path}\n\n{ex.Message}", "エラー", MessageBoxButtons.OK, MessageBoxIcon.Error));
            }
        }

        // ---------------------------------------------------------------- 設定ファイル

        // 設定ファイルをテキストエディタで開く(手で編集したいとき用)
        private void OpenConfigFile()
        {
            string path = _config.GetLocation().FullPath;
            try
            {
                if (!File.Exists(path))
                {
                    // まだ無ければ空の設定ファイルを作ってから開く
                    _config.Mutate(data => 0);
                    LoadConfig();
                }
                LaunchService.Launch(path);
            }
            catch (Exception ex)
            {
                WithModal(() => MessageBox.Show(this, $"設定ファイルを開けませんでした。\n\n{path}\n\n{ex.Message}", "エラー", MessageBoxButtons.OK, MessageBoxIcon.Error));
            }
        }

        private void OpenLocalSettings()
        {
            try
            {
                _settings.WriteDefaultsIfMissing();
                LaunchService.Launch(_settings.FilePath);
            }
            catch (Exception ex)
            {
                WithModal(() => MessageBox.Show(this, $"開けませんでした。\n\n{_settings.FilePath}\n\n{ex.Message}", "エラー", MessageBoxButtons.OK, MessageBoxIcon.Error));
            }
        }

        // 使う設定ファイルを選び直す(MagicLauncher の「設定ファイルの場所」も同じ値になる)
        private void ChangeConfigPath()
        {
            string current = _config.GetLocation().FullPath;
            string currentDir = Path.GetDirectoryName(current);
            using var dialog = new SaveFileDialog
            {
                Title = "共通の設定ファイル(launcher.json)を選んでください",
                Filter = "JSON ファイル (*.json)|*.json|すべてのファイル (*.*)|*.*",
                FileName = Path.GetFileName(current),
                InitialDirectory = Directory.Exists(currentDir) ? currentDir : "",
                OverwritePrompt = false,
                CheckPathExists = true,
            };
            if (WithModal(() => dialog.ShowDialog(this)) != DialogResult.OK)
            {
                return;
            }
            string selected = Path.GetFullPath(dialog.FileName);
            if (string.Equals(selected, current, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            try
            {
                _config.SetConfigPath(selected);
            }
            catch (Exception ex) when (ex is ConfigException || ex is IOException || ex is UnauthorizedAccessException)
            {
                WithModal(() => MessageBox.Show(this, $"設定ファイルの場所を変更できませんでした。\n\n{ex.Message}", "エラー", MessageBoxButtons.OK, MessageBoxIcon.Error));
                return;
            }
            LoadConfig();
            string note = File.Exists(selected) ? "" : "\n（まだファイルが無いので、最初に登録したときに作られます）";
            WithModal(() => MessageBox.Show(this, $"設定ファイルの場所を変更しました。魔法陣ランチャーも同じファイルを使います。\n\n{selected}{note}",
                "設定ファイルの場所の変更", MessageBoxButtons.OK, MessageBoxIcon.Information));
        }
    }
}
