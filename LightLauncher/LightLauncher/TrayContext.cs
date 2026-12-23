using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using LightLauncher.Gesture;

namespace LightLauncher
{
    /// <summary>
    /// タスクトレイに常駐する本体。窓(LauncherForm)・トレイのアイコン・マウスのジェスチャー・二重起動からの「出して」を束ねる。
    /// </summary>
    internal sealed class TrayContext : ApplicationContext
    {
        private readonly LocalSettings _settings;
        private readonly LauncherForm _form;
        private readonly NotifyIcon _tray;
        private readonly Icon _icon;
        private readonly SynchronizationContext _ui;
        private readonly RegisteredWaitHandle _showWait;
        private readonly RegisteredWaitHandle _exitWait;
        private MouseHook _hook;
        private bool _exited;

        public TrayContext(bool showOnStart, EventWaitHandle showRequest, EventWaitHandle exitRequest)
        {
            _settings = new LocalSettings();
            _settings.WriteDefaultsIfMissing();
            StartupRegistration.RefreshIfRegistered(StartupRegistration.CurrentExePath); // exe の場所が変わっていたら登録を書き直す

            _icon = CreateIcon(SystemInformation.SmallIconSize.Width);
            _form = new LauncherForm(_settings) { Icon = _icon };
            _ = _form.Handle; // 隠れたままでもショートカットキーを受けられるよう、窓を作っておく
            _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
            _form.ExitRequested += ExitThread;
            _form.GestureSettingChanged += ApplyGesture;
            _form.HotkeyChanged += () => _tray.Text = TrayText();

            _tray = new NotifyIcon
            {
                Icon = _icon,
                Text = TrayText(),
                ContextMenuStrip = _form.CreateAppMenu(true),
                Visible = true,
            };
            _tray.MouseClick += (s, e) =>
            {
                if (e.Button == MouseButtons.Left)
                {
                    _form.ToggleFromTray();
                }
            };

            ApplyGesture();
            var troubles = new List<string>();
            if (!_form.HotkeyRegistered && !string.IsNullOrWhiteSpace(_settings.Hotkey))
            {
                troubles.Add($"ショートカットキー {_settings.Hotkey} を使えませんでした（ほかのアプリが使っているかも）。≡ かトレイのメニューの「設定」→「ショートカットキーを変更...」で変えられます。");
            }
            if (_form.UnavailableLaunchHotkeys.Count > 0)
            {
                troubles.Add($"ホットキー {string.Join("、", _form.UnavailableLaunchHotkeys.Select(h => h.Key))} を使えませんでした。メニューの「ホットキー...」で変えられます。");
            }
            if (troubles.Count > 0)
            {
                _tray.ShowBalloonTip(5000, "LightLauncher", string.Join("\n", troubles), ToolTipIcon.Warning);
            }
            _form.LaunchHotkeyFailed += text => _tray.ShowBalloonTip(5000, "LightLauncher", text, ToolTipIcon.Warning);

            // 二重に起動されたら(秘書さん・ダブルクリック)、こちらの窓を出す
            _showWait = ThreadPool.RegisterWaitForSingleObject(showRequest, (state, timedOut) =>
                _ui.Post(_ => _form.ShowAt(Cursor.Position), null), null, Timeout.Infinite, false);
            // LightLauncher.exe --exit(更新するとき)
            _exitWait = ThreadPool.RegisterWaitForSingleObject(exitRequest, (state, timedOut) =>
                _ui.Post(_ => ExitThread(), null), null, Timeout.Infinite, true);

            if (showOnStart)
            {
                _form.ShowAt(Cursor.Position);
            }
            else
            {
                LauncherForm.TrimMemory();
            }
        }

        private string TrayText()
        {
            // NotifyIcon の文字は 127 文字まで
            string gesture = _settings.GestureStroke == null ? "時計回りに円" : "記録した形";
            string text = "LightLauncher" + (_settings.Gesture ? "\n右ボタンを押しながら" + gesture : "") + (_form.HotkeyRegistered ? "\n" + _settings.Hotkey : "");
            return text.Length > 127 ? text.Substring(0, 127) : text;
        }

        private void ApplyGesture()
        {
            if (_settings.Gesture && _hook == null)
            {
                bool acceptInjected = Environment.GetEnvironmentVariable("LIGHTLAUNCHER_ACCEPT_INJECTED") == "1";
                _hook = new MouseHook(_ui, p => _form.ShowAt(p), acceptInjected) { ExcludedProcesses = _settings.GestureExcludeProcesses };
                _hook.Start();
                if (!_hook.IsInstalled)
                {
                    _hook.Dispose();
                    _hook = null;
                    _tray?.ShowBalloonTip(5000, "LightLauncher", "マウスジェスチャーを使えませんでした。トレイのアイコンかショートカットキーで出してください。", ToolTipIcon.Warning);
                }
            }
            else if (!_settings.Gesture && _hook != null)
            {
                _hook.Dispose();
                _hook = null;
            }
            if (_hook != null)
            {
                _hook.Stroke = _settings.GestureStroke;
            }
            if (_tray != null)
            {
                _tray.Text = TrayText();
            }
        }

        protected override void ExitThreadCore()
        {
            if (_exited)
            {
                return;
            }
            _exited = true;
            _showWait.Unregister(null);
            _exitWait.Unregister(null);
            _hook?.Dispose();
            _hook = null;
            _tray.Visible = false;
            _tray.Dispose();
            _form.ExitNow();
            _form.Dispose();
            _icon.Dispose();
            base.ExitThreadCore();
        }

        /// <summary>トレイと窓のアイコン(小さな魔法陣)をその場で描く(画像ファイルを持たない)</summary>
        private static Icon CreateIcon(int size)
        {
            size = Math.Max(16, size);
            using var bmp = new Bitmap(size, size);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                float w = size;
                using var outer = new Pen(Color.FromArgb(0x6a, 0x4c, 0xd8), Math.Max(1.5f, w / 10));
                using var inner = new Pen(Color.FromArgb(0x3f, 0x7f, 0xe0), Math.Max(1f, w / 16));
                float m = w / 10;
                g.DrawEllipse(outer, m, m, w - m * 2, w - m * 2);
                // 三角を2つ重ねた星(魔法陣っぽく)
                var c = new PointF(w / 2, w / 2);
                float r = w / 2 - m * 2.2f;
                for (int t = 0; t < 2; t++)
                {
                    var pts = new PointF[3];
                    for (int i = 0; i < 3; i++)
                    {
                        double a = Math.PI / 2 * (t == 0 ? -1 : 1) + i * 2 * Math.PI / 3;
                        pts[i] = new PointF(c.X + r * (float)Math.Cos(a), c.Y + r * (float)Math.Sin(a));
                    }
                    g.DrawPolygon(inner, pts);
                }
            }
            IntPtr handle = bmp.GetHicon();
            try
            {
                return (Icon)Icon.FromHandle(handle).Clone();
            }
            finally
            {
                Native.DestroyIcon(handle);
            }
        }
    }
}
