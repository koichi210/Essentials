using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace SecretaryGadget
{
    /// <summary>
    /// 常駐の本体。見張り役(Outlook・Teams)から届いたお知らせを Notice キューで順番に秘書さんへ渡す。
    /// ふだんはタスクトレイにだけ常駐し、お知らせがあるときだけ表示、一定時間で引っ込む。
    /// </summary>
    public partial class App : Application
    {
        private const string _mutexName = @"Local\SecretaryGadget.SingleInstance";
        private const string _exitEventName = @"Local\SecretaryGadget.Exit";
        private const int _pileThreshold = 4;
        private const int _maxTeamsSenders = 200;
        private static readonly TimeSpan _waitInstanceTimeout = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan _callTimeout = TimeSpan.FromSeconds(20);
        private static readonly TimeSpan _noHideDuration = TimeSpan.FromMinutes(5);

        private readonly LinkedList<Notice> _queue = new LinkedList<Notice>();
        // ポップアップ由来の Teams の送り主(1行目)を古い順に記憶。メンション未読数が0になったら全消去
        private readonly List<string> _teamsSenders = new List<string>();
        private StartupOptions _options = new StartupOptions();
        private Settings _settings = new Settings();
        private List<SkinInfo> _skins = new List<SkinInfo>();
        private SkinInfo _skin = SkinCatalog.BuiltIn;
        private SecretaryWindow? _window;
        private OutlookWatcher? _outlook;
        private TeamsPopupWatcher? _popupWatcher;
        private TeamsMentionCounter? _mentionCounter;
        private TeamsWatcher? _toastWatcher;
        private Mutex? _mutex;
        private bool _ownsMutex;
        private EventWaitHandle? _exitEvent;
        private DispatcherTimer? _debounceTimer;
        private DispatcherTimer? _flushTimer;
        private DispatcherTimer? _suppressTimer;
        private DispatcherTimer? _memoryTimer;

        /// <summary>1時間ごとの交代で、最後に交代した(またはONにした・起動した)時刻の正時</summary>
        private DateTime _rotateHourMark = HourOf(DateTime.Now);
        private int _memoryTicks;
        private DateTime? _breakUntil;
        private int _breakMinutes;
        private volatile bool _onBreak;
        private int _breakMissed;
        private DateTime? _noHideUntil;
        private bool _exiting;

        private double EffectiveScale => _options.Scale ?? _settings.SkinScale;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            _options = StartupOptions.Parse(e.Args);
            // トレイのメニュー・ダイアログ(WinForms)のダークモード。オン・オフは設定メニューで切り替える
            StandardTemplate.WinFormsDarkTheme.Install("SecretaryGadget");
            if (_options.Exit)
            {
                SignalExit();
                Shutdown();
                return;
            }
            DispatcherUnhandledException += (_, args) =>
            {
                Log.Write("想定外のエラー: " + args.Exception.GetType().Name);
                args.Handled = true;
            };
            // 秘書さんの窓は小さな透過窓1枚で、たまにせり上がるだけなので CPU で描く。
            // GPU で描くと初めて表示したときにグラフィックドライバー一式(数十 MB)を読み込んで、常駐中ずっと抱えたままになる
            RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
            if (_options.RenderPreview != null)
            {
                RunRenderPreview(_options.RenderPreview);
                return;
            }
            if (!AcquireSingleInstance())
            {
                Log.Write("二重起動のため終了します");
                Shutdown();
                return;
            }
            System.Windows.Forms.Application.EnableVisualStyles();
            StartExitListener();
            SessionEnding += (_, __) => ExitApp();

            _settings = Settings.Load();
            LoadTimers();
            LoadSkins();
            _window = new SecretaryWindow { DisplaySeconds = _settings.DisplaySeconds };
            _window.Retracted += () => Dispatcher.BeginInvoke(new Action(() =>
            {
                ShowNext(false);
                TrimMemoryIfHidden();
            }));
            _window.BubbleOpened += OpenNotice;
            // ダイアログを開く選択肢(タイマー)もあるので、引っ込みアニメーションの完了処理の外で実行する
            _window.MenuChosen += item => Dispatcher.BeginInvoke(new Action(() => RunBubbleMenu(item)));
            ApplySkinToWindow();
            ApplyAutoHide();
            CreateTray();
            FixAutoStartPath();
            StartWatchers();
            StartTimers();
            Log.Write("起動しました");

            RunStartupDiagnostics();
            RunStartupLaunch();
            if (_options.HasDiag("call"))
            {
                Call();
            }
            else if (!_settings.Paused)
            {
                // 起動時のあいさつ(おやすみ中は出さない)
                Enqueue(NoticeTexts.Startup(DateTime.Now, _settings.UserName));
            }
            // あいさつを出さない(おやすみ中)なら、起動の後片付けが済んだところでメモリを返す。出すなら引っ込んだときに返す
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                if (_queue.Count == 0)
                {
                    TrimMemoryIfHidden();
                }
            }));
        }

        /// <summary>
        /// 秘書さんが引っ込んでいる間は使っていないメモリを Windows に返す(常駐中のワーキングセットを小さくする)。
        /// 次に出すときに要る分だけ戻ってくる。表示中・新着の表示待ち(デバウンス中)は何もしない。
        /// </summary>
        private void TrimMemoryIfHidden()
        {
            if (_exiting || _window == null || _window.IsShowing || _debounceTimer?.IsEnabled == true)
            {
                return;
            }
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            NativeMethods.SetProcessWorkingSetSize(NativeMethods.GetCurrentProcess(), new IntPtr(-1), new IntPtr(-1));
        }

        /// <summary>--exit を受けたとき・メニューの「終了」。後片付けして Shutdown。</summary>
        private void ExitApp()
        {
            if (_exiting)
            {
                return;
            }
            _exiting = true;
            Log.Write("終了します");
            _debounceTimer?.Stop();
            _flushTimer?.Stop();
            _suppressTimer?.Stop();
            _memoryTimer?.Stop();
            // 本家 Teams の小窓を透明化したまま終わると表示されなくなるため、Dispose で全て戻す
            _popupWatcher?.Dispose();
            _mentionCounter?.Dispose();
            _toastWatcher?.Dispose();
            _outlook?.Dispose();
            DisposeTray();
            _window?.Close();
            if (_ownsMutex)
            {
                _mutex?.ReleaseMutex();
                _ownsMutex = false;
            }
            _mutex?.Dispose();
            Shutdown();
        }

        /// <summary>二重起動は Mutex で拒否。--wait-instance なら最大30秒待つ。AbandonedMutex は取得扱い。</summary>
        private bool AcquireSingleInstance()
        {
            _mutex = new Mutex(false, _mutexName);
            try
            {
                _ownsMutex = _mutex.WaitOne(_options.WaitInstance ? _waitInstanceTimeout : TimeSpan.Zero);
            }
            catch (AbandonedMutexException)
            {
                _ownsMutex = true;
            }
            return _ownsMutex;
        }

        /// <summary>名前付きイベント Local\SecretaryGadget.Exit を Set して、動いている秘書さんを終了させる。</summary>
        private static void SignalExit()
        {
            if (EventWaitHandle.TryOpenExisting(_exitEventName, out EventWaitHandle? handle))
            {
                using (handle)
                {
                    handle.Set();
                }
            }
        }

        private void StartExitListener()
        {
            _exitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, _exitEventName);
            var thread = new Thread(() =>
            {
                try
                {
                    _exitEvent.WaitOne();
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
                Dispatcher.BeginInvoke(new Action(ExitApp));
            })
            {
                IsBackground = true,
                Name = "ExitListener",
            };
            thread.Start();
        }

        private void StartWatchers()
        {
            // Claude Code のフックは、この受け箱があるときだけ書く(秘書さんの無い PC に溜めない)
            try
            {
                System.IO.Directory.CreateDirectory(ClaudeInbox.Dir);
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
            {
                Log.Write("Claude Code の受け箱を作れませんでした: " + ex.GetType().Name);
            }
            if (!_options.HasDiag("no-outlook"))
            {
                _outlook = new OutlookWatcher(
                    () => _settings,
                    notice => Post(() =>
                    {
                        if (_settings.NotifyOutlookMail)
                        {
                            Enqueue(notice);
                        }
                    }),
                    notice => Post(() =>
                    {
                        if (_settings.NotifyMeetings)
                        {
                            Enqueue(notice);
                        }
                    }));
                _outlook.Start();
            }
            if (!_options.HasDiag("no-popup"))
            {
                _popupWatcher = new TeamsPopupWatcher(
                    () => _settings,
                    () => _settings.NotifyTeams && !_settings.Paused && !_onBreak,
                    item => Post(() => OnTeamsPopupItem(item)));
                _popupWatcher.Start();
            }
            if (!_options.HasDiag("no-mention-count"))
            {
                _mentionCounter = new TeamsMentionCounter(() => _settings);
                _mentionCounter.Start();
            }
            if (_settings.TeamsToastWatch && !_options.HasDiag("no-toast"))
            {
                _toastWatcher = new TeamsWatcher(() => _settings, notice => Post(() =>
                {
                    if (!string.IsNullOrEmpty(notice.Line1))
                    {
                        RememberTeamsSender(notice.Line1);
                    }
                    if (_settings.NotifyTeams)
                    {
                        Enqueue(notice);
                    }
                }));
                _ = _toastWatcher.StartAsync();
            }
        }

        private void StartTimers()
        {
            // 新着は0.3秒のデバウンス後に表示中でも差し替えて最新を出す
            _debounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            _debounceTimer.Tick += (_, __) =>
            {
                _debounceTimer.Stop();
                ShowNext(true);
            };
            // 3秒ごとの flush: 休憩の期限・「隠さない」の期限・メンション0での送り主消去・次の表示
            _flushTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            _flushTimer.Tick += (_, __) => Flush();
            _flushTimer.Start();
            // 表示中も1秒ごとにロック・プレゼン等を確認し、該当したら即 Hide してそのお知らせをキュー先頭へ戻す
            _suppressTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _suppressTimer.Tick += (_, __) =>
            {
                if (_window != null && _window.IsShowing && IsSuppressed())
                {
                    Notice? current = _window.HideNow();
                    if (current != null)
                    {
                        _queue.AddFirst(current);
                    }
                    Log.Write("ロック・プレゼン等のため表示を中断しました");
                    TrimMemoryIfHidden();
                }
            };
            _suppressTimer.Start();
            _memoryTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
            _memoryTimer.Tick += (_, __) => CheckMemory();
            _memoryTimer.Start();
        }

        private void Flush()
        {
            DateTime now = DateTime.Now;
            if (_onBreak && _breakUntil != null && now >= _breakUntil.Value)
            {
                EndBreak();
            }
            if (_noHideUntil != null && now >= _noHideUntil.Value)
            {
                SetNoHide(false);
            }
            CheckTimers(now);
            CheckSkinRotation(now);
            CheckClaudeInbox();
            if (_mentionCounter?.Count == 0 && _teamsSenders.Count > 0)
            {
                _teamsSenders.Clear();
            }
            if (_window != null && !_window.IsShowing)
            {
                ShowNext(false);
            }
            UpdateTrayText();
        }

        /// <summary>
        /// Claude Code のフックが claude-inbox に置いた知らせを読んで出す。知らせない設定でもファイルは消す(溜めない)。
        /// 同じ会話の知らせがまだキューに残っていたら、新しいほうだけにする。
        /// </summary>
        private void CheckClaudeInbox()
        {
            IReadOnlyList<ClaudeHookEvent> events;
            try
            {
                events = ClaudeInbox.Drain();
            }
            catch (Exception ex)
            {
                Log.Write("Claude Code の知らせを読めませんでした: " + ex.GetType().Name);
                return;
            }
            if (!_settings.NotifyClaude)
            {
                return;
            }
            foreach (ClaudeHookEvent e in events)
            {
                Notice? notice = NoticeTexts.Claude(e, ClaudeSessions.TitleFor(e.SessionId, e.Cwd));
                if (notice == null)
                {
                    continue;
                }
                LinkedListNode<Notice>? node = _queue.First;
                while (node != null)
                {
                    LinkedListNode<Notice>? next = node.Next;
                    if (node.Value.Key == notice.Key)
                    {
                        _queue.Remove(node);
                    }
                    node = next;
                }
                Log.Write($"Claude Code の知らせ: {e.Event} {e.NotificationType}".TrimEnd());
                Enqueue(notice);
            }
        }

        /// <summary>見張り役のスレッドから UI スレッドへ渡す。</summary>
        private void Post(Action action)
        {
            if (!_exiting)
            {
                Dispatcher.BeginInvoke(action);
            }
        }

        /// <summary>
        /// 新着はキューの先頭に入れ、残っている古い Greeting/Schedule は捨てる。
        /// Greeting/Schedule 以外は、おやすみ中は捨て、休憩中は件数だけ数える。呼ぶ系は即時、それ以外は0.3秒のデバウンス。
        /// </summary>
        private void Enqueue(Notice notice)
        {
            if (_exiting)
            {
                return;
            }
            if (!notice.IsCalled)
            {
                if (_settings.Paused)
                {
                    return;
                }
                if (_onBreak)
                {
                    _breakMissed++;
                    return;
                }
            }
            LinkedListNode<Notice>? node = _queue.First;
            while (node != null)
            {
                LinkedListNode<Notice>? next = node.Next;
                // タイマーは取りこぼさないよう、古いものも残す
                if (node.Value.IsCalled && node.Value.Kind != NoticeKind.Timer)
                {
                    _queue.Remove(node);
                }
                node = next;
            }
            _queue.AddFirst(notice);
            _debounceTimer?.Stop();
            if (notice.IsCalled)
            {
                ShowNext(true);
            }
            else
            {
                _debounceTimer?.Start();
            }
        }

        /// <summary>
        /// 次のお知らせを出す。出す直前に Refresh を持つ Notice(会議)を現在時刻で作り直し、null は捨てる。
        /// キューが4件以上なら1件に集約。残りがあればフッターに「ほか N 件」。
        /// </summary>
        private void ShowNext(bool replace)
        {
            if (_window == null || _exiting)
            {
                return;
            }
            if (_window.IsShowing && !replace)
            {
                return;
            }
            // 出しっぱなしのタイマーは、新着で差し替えず、クリックで閉じられたあとに順番に出す
            if (_window.IsShowing && _window.CurrentNotice?.IsSticky == true)
            {
                return;
            }
            if (_queue.Count == 0 || IsSuppressed())
            {
                return;
            }
            DateTime now = DateTime.Now;
            LinkedListNode<Notice>? node = _queue.First;
            while (node != null)
            {
                LinkedListNode<Notice>? next = node.Next;
                if (node.Value.Refresh != null)
                {
                    Notice? rebuilt = node.Value.Refresh(now);
                    if (rebuilt == null)
                    {
                        _queue.Remove(node);
                        Log.Write("終了済みの会議通知を捨てました");
                    }
                    else
                    {
                        node.Value = rebuilt;
                    }
                }
                node = next;
            }
            if (_queue.Count == 0)
            {
                return;
            }
            // タイマーは他の新着より先に出す
            LinkedListNode<Notice>? timerNode = _queue.First;
            while (timerNode != null && timerNode.Value.Kind != NoticeKind.Timer)
            {
                timerNode = timerNode.Next;
            }
            if (timerNode != null && timerNode != _queue.First)
            {
                _queue.Remove(timerNode);
                _queue.AddFirst(timerNode);
            }
            // 本人が呼んだもの(先頭の Greeting/Schedule)は集約に飲み込ませず先に出す
            if (_queue.Count >= _pileThreshold && !_queue.First!.Value.IsCalled)
            {
                int mail = _queue.Count(n => n.Kind == NoticeKind.Mail);
                int teams = _queue.Count(n => n.Kind == NoticeKind.Teams);
                int meeting = _queue.Count(n => n.Kind == NoticeKind.Meeting);
                int claude = _queue.Count(n => n.Kind == NoticeKind.Claude);
                _queue.Clear();
                Log.Write($"お知らせを集約: メール {mail} 件・Teams {teams} 件・会議 {meeting} 件・Claude Code {claude} 件");
                _window.ShowNotice(NoticeTexts.Pile(mail, teams, meeting, claude), null);
                return;
            }
            Notice notice = _queue.First!.Value;
            _queue.RemoveFirst();
            Log.Write($"お知らせを表示: {notice.Kind}");
            _window.ShowNotice(notice, BuildFooter(_queue.Count, notice.Open != null));
        }

        internal static string? BuildFooter(int remaining, bool clickable)
        {
            var parts = new List<string>();
            if (remaining > 0)
            {
                parts.Add($"ほか {remaining} 件");
            }
            if (clickable)
            {
                parts.Add("クリックで開きます");
            }
            return parts.Count > 0 ? string.Join("　", parts) : null;
        }

        private void OpenNotice(Notice notice)
        {
            try
            {
                notice.Open?.Invoke();
            }
            catch (Exception ex)
            {
                Log.Write("お知らせを開けませんでした: " + ex.GetType().Name);
            }
        }

        /// <summary>SHQueryUserNotificationState が NotPresent(ロック)/Busy/RunningD3DFullScreen/PresentationMode なら出さない。</summary>
        private static bool IsSuppressed()
        {
            if (NativeMethods.SHQueryUserNotificationState(out NativeMethods.UserNotificationState state) != 0)
            {
                return false;
            }
            return state == NativeMethods.UserNotificationState.NotPresent
                || state == NativeMethods.UserNotificationState.Busy
                || state == NativeMethods.UserNotificationState.RunningD3DFullScreen
                || state == NativeMethods.UserNotificationState.PresentationMode;
        }

        private void OnTeamsPopupItem(TeamsPopupItem item)
        {
            if (!item.IsMention && _settings.TeamsMentionOnly)
            {
                return;
            }
            if (item.Lines.Count > 0)
            {
                // 通知 OFF でも記憶する
                RememberTeamsSender(item.Lines[0]);
            }
            if (!_settings.NotifyTeams)
            {
                return;
            }
            Notice notice = NoticeTexts.Teams(item.Lines, item.IsMention);
            Enqueue(new Notice(notice.Kind, notice.Headline, notice.Line1, notice.Line2) { Open = WindowFocus.FocusTeamsMain });
        }

        private void RememberTeamsSender(string line)
        {
            _teamsSenders.Add(line);
            if (_teamsSenders.Count > _maxTeamsSenders)
            {
                _teamsSenders.RemoveAt(0);
            }
        }

        /// <summary>
        /// 秘書さんを呼ぶ: Peek → 並行して Teams メンション数を即時計測、Outlook スレッドで「今日のこのあとの会議」→「未読差出人」を読む
        /// → 全部そろったら即表示 → 表示後に裏で検索フォルダー MarkReadSearchFolder を既読化。
        /// </summary>
        private async void Call()
        {
            if (_window == null)
            {
                return;
            }
            _window.Peek();
            _settings.CallMenu = Settings.ReadCallMenu(_settings.FilePath) ?? _settings.CallMenu;
            bool showMail = _settings.NotifyOutlookMail;
            bool showTeams = _settings.NotifyTeams;
            bool showMeetings = _settings.NotifyMeetings;
            // 知らせない項目のためには読みに行かない(待ち時間を増やさない)
            Task mentionTask = showTeams ? _mentionCounter?.CountNowAsync() ?? Task.CompletedTask : Task.CompletedTask;
            var outlookResult = new TaskCompletionSource<OutlookCallResult>();
            if (_outlook != null && (showMail || showMeetings))
            {
                _outlook.RequestCall(r => outlookResult.TrySetResult(r));
            }
            else
            {
                outlookResult.TrySetResult(new OutlookCallResult(false, null, Array.Empty<string>(), null));
            }
            await Task.WhenAny(Task.WhenAll(mentionTask, outlookResult.Task), Task.Delay(_callTimeout));
            OutlookCallResult result = outlookResult.Task.IsCompleted ? outlookResult.Task.Result : new OutlookCallResult(false, null, Array.Empty<string>(), null);
            Notice notice = WithCallMenu(NoticeTexts.Call(
                DateTime.Now,
                _settings.UserName,
                result.Unread,
                result.UnreadSendersNewestFirst,
                _mentionCounter?.Count,
                _mentionCounter?.CountedAt,
                Enumerable.Reverse(_teamsSenders).ToList(),
                result.Connected ? result.Upcoming : null,
                showMail,
                showTeams,
                showMeetings,
                _skin.AskRequest));
            Log.Write($"秘書さんを呼ぶ: Outlook {(result.Connected ? "接続" : showMail || showMeetings ? "不在" : "使わない")}");
            Enqueue(notice);
            if (result.Connected && _outlook != null && !string.IsNullOrWhiteSpace(_settings.MarkReadSearchFolder))
            {
                _outlook.RequestMarkSearchFolderRead(_settings.MarkReadSearchFolder);
            }
        }

        /// <summary>「秘書さんを呼ぶ」の吹き出しに、settings.json の CallMenu の選択肢と、その下に Claude Code の会話の状態(実行中／処理完了)の一覧を付ける。</summary>
        private Notice WithCallMenu(Notice notice, IReadOnlyList<ClaudeSession>? sessions = null)
        {
            var menu = _settings.CallMenu.Select(e => new BubbleMenuItem(e.Label, () => RunCallMenuEntry(e))).ToList();
            menu.AddRange(NoticeTexts.SessionStatusMenu(sessions ?? ReadClaudeSessions()));
            return new Notice(notice.Kind, notice.Headline, notice.Line1, notice.Line2, notice.Line3)
            {
                Menu = menu,
            };
        }

        private static IReadOnlyList<ClaudeSession> ReadClaudeSessions()
        {
            try
            {
                return ClaudeSessions.ReadSessions();
            }
            catch (Exception ex)
            {
                Log.Write("Claude Code の会話を読めませんでした: " + ex.GetType().Name);
                return Array.Empty<ClaudeSession>();
            }
        }

        /// <summary>
        /// CallMenu の1行を実行する。「@」で始まる Path は秘書さん自身の機能(本日の予定・タイマー)、
        /// それ以外は書かれたファイルを起動する(外のツールの場所は秘書さんに持たせない)。
        /// </summary>
        private async void RunCallMenuEntry(CallMenuEntry entry)
        {
            string? error;
            if (entry.IsBuiltin)
            {
                Action? builtin = entry.BuiltinName switch
                {
                    "schedule" => ShowSchedule,
                    "timer" => ShowTimerMenu,
                    "stopall" => StopAllTools,
                    _ => null,
                };
                if (builtin != null)
                {
                    builtin();
                    return;
                }
                error = $"「{entry.Path}」という機能はありません。settings.json の CallMenu を確認してください。";
            }
            else
            {
                try
                {
                    error = await entry.LaunchAsync();
                }
                catch (Exception ex)
                {
                    Log.Write($"メニュー「{entry.Label}」を起動できませんでした: " + ex.GetType().Name);
                    error = $"「{entry.Label}」を起動できませんでした。";
                }
            }
            if (error != null)
            {
                Enqueue(new Notice(NoticeKind.Greeting, $"{entry.Label}を開けませんでした", error));
            }
        }

        private void RunBubbleMenu(BubbleMenuItem item)
        {
            Log.Write($"吹き出しのメニュー: {item.Label}");
            try
            {
                item.Run?.Invoke();
            }
            catch (Exception ex)
            {
                Log.Write($"吹き出しのメニュー操作に失敗しました({item.Label}): " + ex.GetType().Name);
            }
        }

        /// <summary>本日の予定: 今日の会議(終了済み含む)。</summary>
        private async void ShowSchedule()
        {
            var meetings = new TaskCompletionSource<IReadOnlyList<MeetingInfo>?>();
            if (_outlook != null)
            {
                _outlook.RequestTodayMeetings(m => meetings.TrySetResult(m));
            }
            else
            {
                meetings.TrySetResult(null);
            }
            await Task.WhenAny(meetings.Task, Task.Delay(_callTimeout));
            Enqueue(NoticeTexts.Schedule(DateTime.Now, meetings.Task.IsCompleted ? meetings.Task.Result : null));
        }

        private void StartBreak(TimeSpan duration)
        {
            _breakUntil = DateTime.Now.Add(duration);
            _breakMinutes = (int)duration.TotalMinutes;
            _breakMissed = 0;
            _onBreak = true;
            Log.Write($"休憩: {_breakMinutes} 分");
            Enqueue(NoticeTexts.BreakStarted(_breakUntil.Value));
            UpdateTrayText();
        }

        /// <summary>休憩終わり。明けたら「おかえりなさいませ／休憩中に N 件のお知らせがありました。」</summary>
        private void EndBreak()
        {
            if (!_onBreak)
            {
                return;
            }
            _onBreak = false;
            _breakUntil = null;
            int missed = _breakMissed;
            _breakMissed = 0;
            Enqueue(NoticeTexts.BreakEnded(missed));
            UpdateTrayText();
        }

        /// <summary>「一時的に隠さない」。チェック中はスクショに映し、吹き出しも出しっぱなしにする(5分で自動的に戻す)。</summary>
        private void SetNoHide(bool on)
        {
            if (_window == null)
            {
                return;
            }
            _noHideUntil = on ? DateTime.Now.Add(_noHideDuration) : null;
            ApplyAutoHide();
            UpdateTrayText();
        }

        /// <summary>
        /// 隠し方を窓へ反映する。
        /// ・画面キャプチャ(画面共有・スクショ)から外すのは、設定「画面キャプチャ時に自動的に隠す」(AutoHide)がONで、「一時的に隠さない」中でないときだけ。
        /// ・吹き出しを「隠れるまでの時間」で引っ込めるのは、この設定とは関係なく、「一時的に隠さない」中以外いつも。
        /// </summary>
        private void ApplyAutoHide()
        {
            if (_window == null)
            {
                return;
            }
            _window.SetAutoHide(_noHideUntil == null);
            _window.SetCaptureExcluded(_settings.AutoHide && _noHideUntil == null && !_options.HasDiag("capture-on"));
        }

        private void LoadSkins()
        {
            _skins = SkinCatalog.Scan();
            _skin = SkinCatalog.Pick(_skins, _options.Skin ?? _settings.Skin);
        }

        private void ApplySkinToWindow()
        {
            if (_window == null)
            {
                return;
            }
            _window.ApplySkin(_skin, SkinCatalog.LoadImage(_skin), EffectiveScale, _settings.DisplayHeight);
            UpdateTrayIcon();
        }

        /// <summary>1分ごとに Private メモリが RestartMemoryMB を超えていれば(表示中でないとき)自分を --wait-instance 付きで起動して終了。10分ごとにメモリ内訳をログ。</summary>
        private void CheckMemory()
        {
            using Process self = Process.GetCurrentProcess();
            long privateMb = self.PrivateMemorySize64 / (1024 * 1024);
            _memoryTicks++;
            if (_memoryTicks % 10 == 0)
            {
                Log.Write($"メモリ: Private {privateMb} MB / WorkingSet {self.WorkingSet64 / (1024 * 1024)} MB / Managed {GC.GetTotalMemory(false) / (1024 * 1024)} MB / Handle {self.HandleCount}");
            }
            int limit = _options.RestartMb ?? _settings.RestartMemoryMB;
            if (limit > 0 && privateMb > limit && _window != null && !_window.IsShowing)
            {
                Log.Write($"メモリが {privateMb} MB になったため再起動します");
                RestartSelf();
            }
        }

        private void RestartSelf()
        {
            string? exe = Environment.ProcessPath;
            if (exe == null)
            {
                return;
            }
            var args = new List<string> { "--wait-instance" };
            if (_options.Skin != null)
            {
                args.Add("--skin");
                args.Add(_options.Skin);
            }
            if (_options.Scale != null)
            {
                args.Add("--scale");
                args.Add(_options.Scale.Value.ToString(CultureInfo.InvariantCulture));
            }
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false };
            foreach (string a in args)
            {
                psi.ArgumentList.Add(a);
            }
            Process.Start(psi);
            ExitApp();
        }

        /// <summary>--render-preview: 吹き出し付きの見た目を PNG にして終了(Outlook・Teams には触らない)。</summary>
        private void RunRenderPreview(string path)
        {
            _settings = Settings.Load();
            LoadSkins();
            DateTime now = DateTime.Now;
            Notice notice;
            if (_options.PreviewCall)
            {
                notice = WithCallMenu(NoticeTexts.Call(
                    now,
                    _settings.UserName,
                    12,
                    new[] { "山田 太郎 (営業部)", "佐藤さんからのメッセージ", "山田 太郎 (営業部)", "鈴木 花子" },
                    2,
                    now.AddMinutes(-5),
                    new[] { "高橋さんがあなたをメンションしました", "伊藤 次郎" },
                    new[]
                    {
                        new MeetingInfo("週次定例", now.AddMinutes(-10), now.AddMinutes(20), "会議室A"),
                        new MeetingInfo("設計レビュー", now.AddHours(2), now.AddHours(3), "Microsoft Teams 会議"),
                    },
                    _settings.NotifyOutlookMail,
                    _settings.NotifyTeams,
                    _settings.NotifyMeetings,
                    _skin.AskRequest));
            }
            else if (_options.PreviewSchedule)
            {
                var meetings = Enumerable.Range(0, 10)
                    .Select(i => new MeetingInfo($"サンプル会議 {i + 1}", now.Date.AddHours(9 + i), now.Date.AddHours(9.5 + i), string.Empty))
                    .ToList();
                notice = NoticeTexts.Schedule(now, meetings);
            }
            else if (_options.PreviewRotate)
            {
                notice = NoticeTexts.SkinRotated(HourOf(now), _skin.Name);
            }
            else if (_options.PreviewClaude)
            {
                notice = NoticeTexts.Claude(
                    new ClaudeHookEvent("Stop", Guid.Empty.ToString(), @"D:\Sample", "吹き出しの位置を直しました。上端は頭のてっぺんにそろえ、収まらないときは下端をタスクバーにつけて上へ伸ばします。テストは全部合格です。", null),
                    "サンプルの会話")!;
            }
            else
            {
                notice = NoticeTexts.Startup(now, _settings.UserName);
            }
            var window = new SecretaryWindow();
            window.ApplySkin(_skin, SkinCatalog.LoadImage(_skin), EffectiveScale, _settings.DisplayHeight);
            try
            {
                window.RenderPreview(notice, _options.PreviewCall ? BuildFooter(2, true) : null, path);
            }
            catch (Exception ex)
            {
                Log.Write("プレビューを書き出せませんでした: " + ex.GetType().Name);
            }
            window.Close();
            Shutdown();
        }

        /// <summary>settings.json の StartupLaunch を、起動時に順に1回ずつ裏で実行する。失敗はログと吹き出しで知らせる(止まらない)。</summary>
        private async void RunStartupLaunch()
        {
            foreach (CallMenuEntry entry in _settings.StartupLaunch.ToList())
            {
                string? error;
                try
                {
                    error = await entry.LaunchAsync();
                }
                catch (Exception ex)
                {
                    Log.Write($"起動時の「{entry.Label}」を実行できませんでした: " + ex.GetType().Name);
                    error = $"「{entry.Label}」を起動できませんでした。";
                }
                if (error != null)
                {
                    Log.Write($"起動時の「{entry.Label}」に失敗しました");
                    Enqueue(new Notice(NoticeKind.Greeting, $"{entry.Label}を起動できませんでした", error));
                }
            }
        }

        /// <summary>
        /// settings.json の StopLaunch を順に実行して、秘書さんから起動したツールをまとめて止める(PC の負荷を軽くしたいとき用)。
        /// bat は窓を出さずに実行して終わるまで待つ。終わったら、何件実行したか(失敗があればその名前)を吹き出しで知らせる。
        /// </summary>
        private async void StopAllTools()
        {
            var entries = _settings.StopLaunch.ToList();
            if (entries.Count == 0)
            {
                Enqueue(new Notice(NoticeKind.Greeting, "止めるツールが登録されていません", "settings.json の StopLaunch に、各ツールの stop.bat を書いてください。"));
                return;
            }
            var failed = new List<string>();
            foreach (CallMenuEntry entry in entries)
            {
                try
                {
                    if (await entry.LaunchHiddenAsync() != null)
                    {
                        failed.Add(entry.Label);
                    }
                }
                catch (Exception ex)
                {
                    Log.Write($"「{entry.Label}」の停止に失敗しました: " + ex.GetType().Name);
                    failed.Add(entry.Label);
                }
            }
            Log.Write($"ツールを一括停止しました({entries.Count - failed.Count}/{entries.Count})");
            string names = string.Join("・", entries.Select(e => e.Label));
            Enqueue(failed.Count == 0
                ? new Notice(NoticeKind.Greeting, "ツールを止めました", names)
                : new Notice(NoticeKind.Greeting, "止められなかったツールがあります", string.Join("・", failed)));
        }

        /// <summary>--diag-* の確認用の動作。</summary>
        private void RunStartupDiagnostics()
        {
            if (_options.HasDiag("snooze-1min"))
            {
                StartBreak(TimeSpan.FromMinutes(1));
            }
            if (_options.HasDiag("summary"))
            {
                for (int i = 1; i <= 3; i++)
                {
                    Enqueue(NoticeTexts.Mail($"テスト送信者{i}", $"集約の確認 {i}"));
                }
                Enqueue(NoticeTexts.Teams(new[] { "テスト送信者", "集約の確認" }, true));
                Enqueue(new Notice(NoticeKind.Meeting, "まもなく会議が始まります", "00:00～ 集約の確認", "あと 1 分です"));
            }
            if (_options.HasDiag("meeting-expiry"))
            {
                // 5秒後にキューへ入れる。1件目は3秒後に終わる会議なので、表示直前の Refresh で捨てられるのが正しい
                DateTime now = DateTime.Now;
                var expired = new MeetingInfo("期限切れの確認", now.AddMinutes(-10), now.AddSeconds(3), string.Empty);
                var upcoming = new MeetingInfo("開始前の確認", now.AddMinutes(2), now.AddMinutes(32), "会議室B");
                var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
                timer.Tick += (_, __) =>
                {
                    timer.Stop();
                    foreach (MeetingInfo m in new[] { upcoming, expired })
                    {
                        MeetingInfo captured = m;
                        Func<DateTime, Notice?> refresh = t => NoticeTexts.Meeting(t, captured);
                        _queue.AddFirst(new Notice(NoticeKind.Meeting, "まもなく会議が始まります", captured.Subject) { Refresh = refresh });
                    }
                    ShowNext(true);
                };
                timer.Start();
            }
        }
    }

    /// <summary>起動引数。</summary>
    internal sealed class StartupOptions
    {
        private readonly HashSet<string> _diag = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>--exit: 名前付きイベントを Set して即終了</summary>
        public bool Exit { get; private set; }

        /// <summary>--wait-instance: Mutex を最大30秒待つ(自己再起動・アップデート用)</summary>
        public bool WaitInstance { get; private set; }

        /// <summary>--skin &lt;ID&gt;: 設定を変えずにスキンを指定</summary>
        public string? Skin { get; private set; }

        /// <summary>--scale &lt;倍率&gt;</summary>
        public double? Scale { get; private set; }

        /// <summary>--render-preview &lt;png&gt;</summary>
        public string? RenderPreview { get; private set; }

        public bool PreviewCall { get; private set; }

        public bool PreviewSchedule { get; private set; }

        /// <summary>--preview-rotate: 1時間ごとの交代のあいさつ</summary>
        public bool PreviewRotate { get; private set; }

        /// <summary>--preview-claude: Claude Code の返事が届いたお知らせ</summary>
        public bool PreviewClaude { get; private set; }

        /// <summary>--diag-restart-mb N</summary>
        public int? RestartMb { get; private set; }

        public bool HasDiag(string name)
        {
            return _diag.Contains(name);
        }

        /// <summary>メニューで大きさを選んだら、起動引数の指定より設定を優先する。</summary>
        public void ClearScale()
        {
            Scale = null;
        }

        /// <summary>メニューでスキンを選んだら、起動引数の指定より設定を優先する。</summary>
        public void ClearSkin()
        {
            Skin = null;
        }

        public static StartupOptions Parse(IReadOnlyList<string> args)
        {
            var o = new StartupOptions();
            for (int i = 0; i < args.Count; i++)
            {
                string a = args[i];
                string? next = i + 1 < args.Count ? args[i + 1] : null;
                switch (a.ToLowerInvariant())
                {
                    case "--exit":
                        o.Exit = true;
                        break;
                    case "--wait-instance":
                        o.WaitInstance = true;
                        break;
                    case "--skin":
                        o.Skin = next;
                        i++;
                        break;
                    case "--scale":
                        if (double.TryParse(next, NumberStyles.Float, CultureInfo.InvariantCulture, out double scale) && scale > 0)
                        {
                            o.Scale = scale;
                        }
                        i++;
                        break;
                    case "--render-preview":
                        o.RenderPreview = next;
                        i++;
                        break;
                    case "--preview-call":
                        o.PreviewCall = true;
                        break;
                    case "--preview-schedule":
                        o.PreviewSchedule = true;
                        break;
                    case "--preview-rotate":
                        o.PreviewRotate = true;
                        break;
                    case "--preview-claude":
                        o.PreviewClaude = true;
                        break;
                    case "--diag-restart-mb":
                        o._diag.Add("restart-mb");
                        if (int.TryParse(next, NumberStyles.Integer, CultureInfo.InvariantCulture, out int mb))
                        {
                            o.RestartMb = mb;
                        }
                        i++;
                        break;
                    default:
                        if (a.StartsWith("--diag-", StringComparison.OrdinalIgnoreCase))
                        {
                            o._diag.Add(a.Substring("--diag-".Length));
                        }
                        break;
                }
            }
            return o;
        }
    }
}
