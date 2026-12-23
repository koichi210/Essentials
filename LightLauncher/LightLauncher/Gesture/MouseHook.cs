using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace LightLauncher.Gesture
{
    /// <summary>
    /// 画面全体のマウスを見張るフック(WH_MOUSE_LL)。判定は GestureTracker に任せ、ここは Windows とのやり取りだけ。
    ///
    /// ・フックは専用のスレッドで動かす。画面のスレッドが設定ファイルの読み書き(Google ドライブ等)で止まっても、
    ///   PC 全体のマウスがカクついたり、Windows にフックを外されたりしないように
    /// ・止めた右クリックの送り直し(SendInput)はフックの外(このスレッドのメッセージ)で行う
    /// ・送り直した入力には印(ReplayMarker)を付け、ここでは見ない。ほかのアプリ(マクロ等)が送った入力もそのまま通す
    /// ・このアプリ自身の窓の上・全画面のアプリ(ゲーム・動画)の上・除外したアプリの上では止めない
    /// ・管理者として動いているアプリの上の入力は、Windows の決まりでそもそもここに届かない(ショートカットキーで呼ぶ)
    /// </summary>
    internal sealed class MouseHook : IDisposable
    {
        private const uint WmEffect = Native.WM_APP + 1;
        private const uint TickMs = 50;

        /// <summary>送り直した入力の印("LLnc")</summary>
        private static readonly IntPtr _replayMarker = (IntPtr)0x4C4C6E63;

        private readonly SynchronizationContext _ui;
        private readonly Action<Point> _onTriggered;
        private readonly bool _acceptForeignInjected;
        private readonly GestureTracker _tracker = new GestureTracker();
        private readonly Queue<GestureEffect> _effects = new Queue<GestureEffect>();
        private readonly Dictionary<uint, string> _processNames = new Dictionary<uint, string>();
        private readonly ManualResetEventSlim _started = new ManualResetEventSlim();
        private readonly uint _ownProcessId = (uint)Environment.ProcessId;

        private Native.LowLevelMouseProc _proc;
        private Thread _thread;
        private uint _threadId;
        private IntPtr _hook;
        private UIntPtr _timer;
        private volatile string[] _excludedProcesses = Array.Empty<string>();

        /// <param name="onTriggered">ジェスチャーを描いたとき(画面のスレッドで呼ぶ)。引数は描いた線の真ん中(物理ピクセル)</param>
        /// <param name="acceptForeignInjected">ほかのアプリが送った入力もジェスチャーとして見る(動作確認用。ふだんは false)</param>
        public MouseHook(SynchronizationContext ui, Action<Point> onTriggered, bool acceptForeignInjected)
        {
            _ui = ui;
            _onTriggered = onTriggered;
            _acceptForeignInjected = acceptForeignInjected;
        }

        /// <summary>フックを付けられたか</summary>
        public bool IsInstalled => _hook != IntPtr.Zero;

        /// <summary>記録したジェスチャー。null なら時計回りの円</summary>
        public StrokeTemplate Stroke
        {
            set => _tracker.Stroke = value;
        }

        /// <summary>この exe 名(例: game.exe)の窓の上ではジェスチャーを見ない</summary>
        public IEnumerable<string> ExcludedProcesses
        {
            set
            {
                var list = new List<string>();
                foreach (string name in value ?? Array.Empty<string>())
                {
                    string n = (name ?? "").Trim();
                    if (n.Length > 0)
                    {
                        list.Add(n);
                    }
                }
                _excludedProcesses = list.ToArray();
            }
        }

        public void Start()
        {
            _thread = new Thread(Run) { IsBackground = true, Name = "LightLauncher mouse hook" };
            _thread.Start();
            _started.Wait(5000);
        }

        public void Dispose()
        {
            if (_thread == null)
            {
                return;
            }
            Native.PostThreadMessage(_threadId, Native.WM_QUIT, UIntPtr.Zero, IntPtr.Zero);
            _thread.Join(2000);
            _thread = null;
            _started.Dispose();
        }

        private void Run()
        {
            _threadId = Native.GetCurrentThreadId();
            // このスレッドのメッセージの受け口を作っておく(PostThreadMessage が届くように)
            Native.PeekMessage(out _, IntPtr.Zero, 0, 0, 0);
            _proc = HookProc;
            _hook = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, _proc, Native.GetModuleHandle(null), 0);
            _started.Set();
            if (_hook == IntPtr.Zero)
            {
                return;
            }
            try
            {
                while (Native.GetMessage(out Native.MSG msg, IntPtr.Zero, 0, 0) > 0)
                {
                    if (msg.Message == Native.WM_TIMER && msg.Hwnd == IntPtr.Zero && msg.WParam == _timer)
                    {
                        GestureEffect effect = _tracker.OnTick(Environment.TickCount64);
                        UpdateTimer();
                        if (effect != null)
                        {
                            Execute(effect);
                        }
                    }
                    else if (msg.Message == WmEffect)
                    {
                        while (_effects.Count > 0)
                        {
                            Execute(_effects.Dequeue());
                        }
                    }
                    else
                    {
                        Native.TranslateMessage(ref msg);
                        Native.DispatchMessage(ref msg);
                    }
                }
            }
            finally
            {
                if (_timer != UIntPtr.Zero)
                {
                    Native.KillTimer(IntPtr.Zero, _timer);
                    _timer = UIntPtr.Zero;
                }
                Native.UnhookWindowsHookEx(_hook);
                _hook = IntPtr.Zero;
            }
        }

        // ここは PC 全体のマウスの通り道なので、重いことはしない(判定と、あとでする事の積み込みだけ)
        private IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode < 0)
            {
                return Native.CallNextHookEx(_hook, nCode, wParam, lParam);
            }
            var info = Marshal.PtrToStructure<Native.MSLLHOOKSTRUCT>(lParam);
            bool injected = (info.Flags & Native.LLMHF_INJECTED) != 0;
            if (injected && (info.ExtraInfo == _replayMarker || !_acceptForeignInjected))
            {
                return Native.CallNextHookEx(_hook, nCode, wParam, lParam);
            }

            var at = new Point(info.Pt.X, info.Pt.Y);
            long now = Environment.TickCount64;
            HookVerdict verdict;
            GestureEffect effect;
            switch ((int)wParam)
            {
                case Native.WM_RBUTTONDOWN:
                    verdict = _tracker.OnRightDown(at, now, IsAllowed(info.Pt), out effect);
                    break;
                case Native.WM_MOUSEMOVE:
                    verdict = _tracker.OnMove(at, now, out effect);
                    break;
                case Native.WM_RBUTTONUP:
                    verdict = _tracker.OnRightUp(at, now, out effect);
                    break;
                default:
                    return Native.CallNextHookEx(_hook, nCode, wParam, lParam);
            }
            UpdateTimer();
            if (effect != null)
            {
                _effects.Enqueue(effect);
                Native.PostThreadMessage(_threadId, WmEffect, UIntPtr.Zero, IntPtr.Zero);
            }
            return verdict == HookVerdict.Swallow ? (IntPtr)1 : Native.CallNextHookEx(_hook, nCode, wParam, lParam);
        }

        // 長押しの判定は押している間だけ時計を回す(何もしていないときは CPU を起こさない)
        private void UpdateTimer()
        {
            if (_tracker.NeedsTick && _timer == UIntPtr.Zero)
            {
                _timer = Native.SetTimer(IntPtr.Zero, UIntPtr.Zero, TickMs, IntPtr.Zero);
            }
            else if (!_tracker.NeedsTick && _timer != UIntPtr.Zero)
            {
                Native.KillTimer(IntPtr.Zero, _timer);
                _timer = UIntPtr.Zero;
            }
        }

        private void Execute(GestureEffect effect)
        {
            switch (effect)
            {
                case Triggered t:
                    _ui.Post(_ => _onTriggered(t.Center), null);
                    break;
                case ReplayClick:
                    Send(Button(Native.MOUSEEVENTF_RIGHTDOWN), Button(Native.MOUSEEVENTF_RIGHTUP));
                    break;
                case ReplayDown:
                    Send(Button(Native.MOUSEEVENTF_RIGHTDOWN));
                    break;
                case ReplayDrag d:
                    // 押した所へ戻って押し、離した所まで動かして離す(エクスプローラーの右ドラッグ等が動くように)
                    Send(MoveTo(d.From), Button(Native.MOUSEEVENTF_RIGHTDOWN), MoveTo(d.To), Button(Native.MOUSEEVENTF_RIGHTUP));
                    break;
            }
        }

        private static void Send(params Native.INPUT[] inputs)
        {
            Native.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Native.INPUT>());
        }

        private static Native.INPUT Button(uint flags)
        {
            return new Native.INPUT { Type = Native.INPUT_MOUSE, Mouse = new Native.MOUSEINPUT { Flags = flags, ExtraInfo = _replayMarker } };
        }

        private static Native.INPUT MoveTo(Point p)
        {
            int left = Native.GetSystemMetrics(Native.SM_XVIRTUALSCREEN);
            int top = Native.GetSystemMetrics(Native.SM_YVIRTUALSCREEN);
            int width = Math.Max(2, Native.GetSystemMetrics(Native.SM_CXVIRTUALSCREEN));
            int height = Math.Max(2, Native.GetSystemMetrics(Native.SM_CYVIRTUALSCREEN));
            return new Native.INPUT
            {
                Type = Native.INPUT_MOUSE,
                Mouse = new Native.MOUSEINPUT
                {
                    Dx = (int)((p.X - left) * 65535L / (width - 1)),
                    Dy = (int)((p.Y - top) * 65535L / (height - 1)),
                    Flags = Native.MOUSEEVENTF_MOVE | Native.MOUSEEVENTF_ABSOLUTE | Native.MOUSEEVENTF_VIRTUALDESK,
                    ExtraInfo = _replayMarker,
                },
            };
        }

        // ---------------------------------------------------------------- 見張らない場所

        private bool IsAllowed(Native.POINT pt)
        {
            IntPtr root = Native.GetAncestor(Native.WindowFromPoint(pt), Native.GA_ROOT);
            Native.GetWindowThreadProcessId(root, out uint pid);
            if (pid == _ownProcessId)
            {
                return false; // 自分の窓(ランチャーの右クリックメニュー・何もない所の右クリックで隠す)
            }
            if (IsForegroundFullScreen())
            {
                return false; // ゲーム・動画など(右ボタンを押しっぱなしで使うものを邪魔しない)
            }
            string[] excluded = _excludedProcesses;
            if (excluded.Length > 0)
            {
                string name = ProcessName(pid);
                foreach (string e in excluded)
                {
                    if (string.Equals(e, name, StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }
                }
            }
            return true;
        }

        // 前面の窓がモニター全体を覆っていて、ふつうの「最大化」(タイトルバーあり)でなければ全画面
        private static bool IsForegroundFullScreen()
        {
            IntPtr fg = Native.GetForegroundWindow();
            if (fg == IntPtr.Zero || fg == Native.GetShellWindow() || fg == Native.GetDesktopWindow())
            {
                return false;
            }
            var cls = new StringBuilder(32);
            Native.GetClassName(fg, cls, cls.Capacity);
            string className = cls.ToString();
            if (className == "WorkerW" || className == "Progman")
            {
                return false; // デスクトップ
            }
            if (!Native.GetWindowRect(fg, out Native.RECT r))
            {
                return false;
            }
            var mi = new Native.MONITORINFO { Size = Marshal.SizeOf<Native.MONITORINFO>() };
            if (!Native.GetMonitorInfo(Native.MonitorFromWindow(fg, Native.MONITOR_DEFAULTTONEAREST), ref mi))
            {
                return false;
            }
            bool covers = r.Left <= mi.Monitor.Left && r.Top <= mi.Monitor.Top && r.Right >= mi.Monitor.Right && r.Bottom >= mi.Monitor.Bottom;
            if (!covers)
            {
                return false;
            }
            bool hasCaption = ((ulong)Native.GetWindowLongPtr(fg, Native.GWL_STYLE) & Native.WS_CAPTION) == Native.WS_CAPTION;
            return !(Native.IsZoomed(fg) && hasCaption);
        }

        private string ProcessName(uint pid)
        {
            if (_processNames.TryGetValue(pid, out string cached))
            {
                return cached;
            }
            string name = "";
            IntPtr h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h != IntPtr.Zero)
            {
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                if (Native.QueryFullProcessImageName(h, 0, sb, ref size))
                {
                    name = Path.GetFileName(sb.ToString());
                }
                Native.CloseHandle(h);
            }
            if (_processNames.Count > 256)
            {
                _processNames.Clear();
            }
            _processNames[pid] = name;
            return name;
        }
    }
}
