using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenCvSharp;
using Point = System.Windows.Point;
using Rect = System.Windows.Rect;
using StandardTemplate;
using StandardTemplate.Wpf;

namespace MoviePlayer
{
    public partial class MainWindow : System.Windows.Window
    {
        private const string _appName = "MoviePlayer";
        private static readonly double[] _speedChoices = { 0.1, 0.25, 0.5, 1, 1.5, 2, 4 };
        private const double _minSpeed = 0.1;
        private const double _maxSpeed = 4.0;
        private const double _volumeStep = 5;

        // 設定(settings.json)の置き場。システムメニューの「データ保存先を変更」で差し替わる
        private string _userDataFolder = UserDataLocation.GetUserDataFolder(_appName);
        private string SettingsPath => Path.Combine(_userDataFolder, AppSettings.FileName);

        private VideoSource _source;
        // 順方向の再生はMediaElementに任せる(使えない動画は _audio+OpenCV の従来方式に戻す)
        // MediaElementの音は100%までしか出せないので、100%を超える間は音だけ _audio で鳴らす(映像はMediaElementのまま)
        private AudioPlayer _audio;
        private bool _audioTried;
        private double _nextSyncCheck;
        private int _outOfSync;
        private bool _mediaReady;
        private bool _mediaPlaying;
        private double _mediaStartSeconds;
        private double _mediaStartClock;
        // 再生位置を変えた直後は、VideoMedia.Position がまだ前の位置を返すことがある。続けて押しても正しく足せるよう、行き先を覚えておく
        private double _seekTarget = -1;
        private double _seekClock;
        // ドロップしたときなど、MediaElementの準備ができしだい再生を始める
        private bool _playWhenOpened;
        private string _openInfo = "";
        private WriteableBitmap _bitmap;
        private AppSettings _settings = new AppSettings();

        // 再生: 開始した時刻と開始フレームから「いま出すべきフレーム」を計算する(重い動画はコマを飛ばして時間に合わせる)
        private bool _playing;
        private int _direction = 1;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private double _anchorTime;
        private int _anchorFrame;
        private double _speed = 1.0;
        private HotkeyMap _hotkeys = new HotkeyMap();
        private int _wheelDelta;

        private bool _updatingUi;
        private bool _fullscreen;
        private WindowStyle _savedStyle;
        private WindowState _savedState;
        private ResizeMode _savedResize;
        private readonly DispatcherTimer _hidePanelTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        private readonly DispatcherTimer _noticeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };

        public MainWindow()
        {
            InitializeComponent();

            SpeedCombo.ItemsSource = _speedChoices.Select(s => s + "x").ToList();
            ApplySettings(AppSettings.Load(SettingsPath));

            WpfDataFolderMenu.Attach(this, ChangeDataFolder);
            WpfDarkTheme.AttachSystemMenu(this);

            CompositionTarget.Rendering += OnRendering;
            _noticeTimer.Tick += (s, e) =>
            {
                _noticeTimer.Stop();
                NoticePanel.Visibility = Visibility.Collapsed;
            };
            _hidePanelTimer.Tick += (s, e) =>
            {
                _hidePanelTimer.Stop();
                if (_fullscreen)
                {
                    ControlPanel.Visibility = Visibility.Collapsed;
                    Mouse.OverrideCursor = Cursors.None;
                }
            };
            Loaded += (s, e) =>
            {
                // 「■ 停止」に変わったときにボタンの幅が変わると、段の折り返しが変わって映像の大きさまで動く
                PlayButton.MinWidth = PlayButton.ActualWidth;
                ReverseButton.MinWidth = ReverseButton.ActualWidth;
                string[] args = Environment.GetCommandLineArgs();
                if (args.Length > 1 && File.Exists(args[1]))
                {
                    OpenFile(args[1], true);
                }
            };
            UpdateControlState();
        }

        private void ApplySettings(AppSettings settings)
        {
            _settings = settings;
            LoopCheck.IsChecked = settings.Loop;
            VolumeSlider.Value = settings.Volume;
            SetSpeed(settings.Speed);
            ApplyHotkeys();
        }

        private void ApplyHotkeys()
        {
            _hotkeys = HotkeyMap.FromSettings(_settings.Hotkeys);
            SetTip(OpenButton, "動画を開く。ドラッグ＆ドロップでも開けて、そのまま再生が始まります", PlayerAction.OpenFile);
            SetTip(ReverseButton, "逆再生/一時停止", PlayerAction.Reverse);
            SetTip(PrevButton, "1コマ戻る", PlayerAction.StepBack);
            SetTip(PlayButton, "再生/一時停止", PlayerAction.PlayPause);
            SetTip(NextButton, "1コマ進む", PlayerAction.StepForward);
            SetTip(LoopCheck, "最後まで行ったら最初から繰り返す。逆再生では最初まで行ったら最後から繰り返す", PlayerAction.Loop);
            SetTip(SpeedCombo, "再生速度", PlayerAction.SpeedDown, PlayerAction.SpeedUp, PlayerAction.SpeedReset);
            SetTip(VolumeSlider, "音量。100%を超えると、元の音より大きくする", PlayerAction.VolumeUp, PlayerAction.VolumeDown);
            SetTip(MuteCheck, "音を消す", PlayerAction.Mute);
            SetTip(Scale50Button, "ウィンドウを動画の0.5倍の大きさにする", PlayerAction.Scale50);
            SetTip(Scale100Button, "ウィンドウを動画の等倍にする", PlayerAction.Scale100);
            SetTip(Scale200Button, "ウィンドウを動画の2倍にする", PlayerAction.Scale200);
            SetTip(FullscreenButton, "全画面表示。映像のダブルクリックでもOK", PlayerAction.Fullscreen);
            SetTip(CaptureButton, "いま映っているフレームを、元の画角(表示の大きさではなく動画そのままの大きさ)のPNGで保存する", PlayerAction.SaveSnapshot);
            SetTip(SettingsButton, "送り・戻しの秒数、スナップショットの保存先、ホットキーを変える", PlayerAction.OpenSettings);
            StatusText.Text = string.Join("  ", new[]
            {
                Hint(PlayerAction.SeekBackShort, PlayerAction.SeekForwardShort, ActionText.Duration(_settings.SeekShortSeconds) + "戻し/送り"),
                Hint(PlayerAction.StepBack, PlayerAction.StepForward, "コマ送り"),
                Hint(PlayerAction.PlayPause, null, "再生/一時停止"),
                Hint(PlayerAction.SpeedDown, PlayerAction.SpeedUp, "速度"),
                Hint(PlayerAction.VolumeUp, PlayerAction.VolumeDown, "音量"),
                Hint(PlayerAction.SaveSnapshot, null, "スナップショット"),
                Hint(PlayerAction.Fullscreen, null, "全画面"),
            }.Where(x => x != null));
        }

        private void SetTip(FrameworkElement target, string text, params PlayerAction[] actions)
        {
            string keys = string.Join("、", actions.Select(_hotkeys.Describe).Where(k => k.Length > 0));
            target.ToolTip = keys.Length > 0 ? text + "(" + keys + ")" : text;
        }

        private string Hint(PlayerAction first, PlayerAction? second, string text)
        {
            string key = _hotkeys.Get(first, 0)?.ToString();
            string key2 = second.HasValue ? _hotkeys.Get(second.Value, 0)?.ToString() : null;
            return key == null ? null : key + (key2 != null ? "・" + key2 : "") + ":" + text;
        }

        private void SettingsButton_Click(object sender, RoutedEventArgs e) { OpenSettings(); }

        private void OpenSettings()
        {
            Mouse.OverrideCursor = null;
            _hidePanelTimer.Stop();
            var window = new SettingsWindow(_settings) { Owner = this };
            if (window.ShowDialog() == true)
            {
                ApplyHotkeys();
                SaveSettings();
            }
            if (_fullscreen)
            {
                _hidePanelTimer.Start();
            }
        }

        private void SaveSettings()
        {
            try
            {
                _settings.Loop = LoopCheck.IsChecked == true;
                _settings.Save(SettingsPath);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                SetStatus("設定を保存できませんでした: " + ex.Message);
            }
        }

        private void ChangeDataFolder()
        {
            DataFolderMenu.ChangeDataFolder(_appName, _userDataFolder, MoveSettingFile, newFolder =>
            {
                _userDataFolder = newFolder;
                ApplySettings(AppSettings.Load(SettingsPath));
            });
        }

        // 設定ファイルは1つだけなので、この1ファイルだけを移す
        private void MoveSettingFile(string oldFolder, string newFolder)
        {
            string oldPath = Path.Combine(oldFolder, AppSettings.FileName);
            string newPath = Path.Combine(newFolder, AppSettings.FileName);
            if (!File.Exists(oldPath) || File.Exists(newPath))
            {
                return;
            }
            MessageBoxResult answer = MessageBox.Show(this,
                "既存の設定ファイルを新しい保存先に移動しますか？" + Environment.NewLine + Environment.NewLine
                    + "移動元: " + oldPath + Environment.NewLine + "移動先: " + newPath,
                _appName + " - 設定ファイルの引っ越し", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes)
            {
                return;
            }
            try
            {
                File.Move(oldPath, newPath);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                MessageBox.Show(this, "移動に失敗したよ: " + ex.Message, _appName, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        // *******************************************************************************
        // 開く

        private void OpenButton_Click(object sender, RoutedEventArgs e)
        {
            OpenWithDialog();
        }

        private void OpenWithDialog()
        {
            string filter = "動画ファイル|" + string.Join(";", VideoSource.Extensions.Select(x => "*" + x))
                + "|すべてのファイル|*.*";
            var dialog = new Microsoft.Win32.OpenFileDialog { Filter = filter, Title = "動画を開く" };
            if (!string.IsNullOrEmpty(_settings.LastFolder) && Directory.Exists(_settings.LastFolder))
            {
                dialog.InitialDirectory = _settings.LastFolder;
            }
            if (dialog.ShowDialog(this) == true)
            {
                OpenFile(dialog.FileName, false);
            }
        }

        private void OpenFile(string path, bool play)
        {
            VideoSource opened;
            try
            {
                opened = VideoSource.Open(path);
            }
            catch (Exception ex) when (ex is InvalidDataException || ex is OpenCVException || ex is IOException)
            {
                MessageBox.Show(this, ex.Message, _appName, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            // 開けると分かってから、いまの動画を止める(開けなかったときは、いまの再生をそのまま続ける)
            Pause();
            _source?.Dispose();
            CloseAudio();
            _source = opened;
            _mediaReady = false;
            _playWhenOpened = play;
            _bitmap = null;
            // MediaElementで開けるか試す(結果は MediaOpened / MediaFailed で届く)
            VideoMedia.Source = new Uri(path);
            VideoMedia.Pause();
            _settings.LastFolder = Path.GetDirectoryName(path);
            HintText.Visibility = Visibility.Collapsed;
            Title = _appName + " - " + Path.GetFileName(path);

            _updatingUi = true;
            SeekSlider.Maximum = Math.Max(1, _source.FrameCount - 1);
            SeekSlider.Value = 0;
            _updatingUi = false;

            ReserveInfoWidth();
            ShowIndex(0);
            UpdateControlState();
            if (!_fullscreen && WindowState == WindowState.Normal)
            {
                FitWindow(1.0, true);
            }
            _openInfo = "開いたよ: " + path + "  (" + _source.Width + "x" + _source.Height + ", "
                + _source.Fps.ToString("0.##") + "fps, " + _source.FrameCount + "フレーム"
                + (_source.HardwareDecoding ? ", GPUデコード" : "") + ")";
            SetStatus(_openInfo);
        }

        private void Window_PreviewDragOver(object sender, DragEventArgs e)
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        private void Window_PreviewDrop(object sender, DragEventArgs e)
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] paths && paths.Length > 0 && File.Exists(paths[0]))
            {
                OpenFile(paths[0], true);
            }
            e.Handled = true;
        }

        // *******************************************************************************
        // 表示

        private void ShowIndex(int index)
        {
            if (_source == null)
            {
                return;
            }
            if (!_source.UseFrame(index, DrawFrame))
            {
                SetStatus("このフレームは読めませんでした。");
                return;
            }
            UpdateInfo();
        }

        /// <summary>フレームを画面のビットマップに書き込む(VideoSourceがフレームを守っている間に呼ばれる)</summary>
        private void DrawFrame(Mat frame)
        {
            if (_bitmap == null || _bitmap.PixelWidth != frame.Width || _bitmap.PixelHeight != frame.Height)
            {
                _bitmap = new WriteableBitmap(frame.Width, frame.Height, 96, 96, PixelFormats.Bgr24, null);
                VideoImage.Source = _bitmap;
            }
            int stride = (int)frame.Step();
            _bitmap.WritePixels(new Int32Rect(0, 0, frame.Width, frame.Height), frame.Data, stride * frame.Height, stride);
        }

        private void UpdateInfo()
        {
            if (_source == null)
            {
                InfoText.Text = "--";
                return;
            }
            // MediaElementは「いま映しているコマ」を教えてくれず、再生位置からの計算は映像と数コマずれることがある。止めれば正確になる
            InfoText.Text = FormatInfo(_source.Current, _mediaPlaying, _playing ? (_direction > 0 ? "  ▶" : "  ◀") : "");
            _updatingUi = true;
            SeekSlider.Maximum = Math.Max(1, _source.FrameCount - 1);
            SeekSlider.Value = _source.Current;
            _updatingUi = false;
        }

        private string FormatInfo(int index, bool approximate, string mark)
        {
            return FormatTime(index / _source.Fps) + " / " + FormatTime(_source.FrameCount / _source.Fps)
                + "  フレーム " + (approximate ? "約" : "") + (index + 1) + " / " + _source.FrameCount + mark;
        }

        /// <summary>時間とコマ番号の欄を、いちばん長い表示に合わせた幅にしておく(再生のたびに幅が変わってボタンの段が折り返すのを防ぐ)</summary>
        private void ReserveInfoWidth()
        {
            InfoText.MinWidth = 0;
            InfoText.Text = FormatInfo(_source.FrameCount - 1, true, "  ▶");
            InfoText.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
            InfoText.MinWidth = InfoText.DesiredSize.Width - InfoText.Margin.Left;
        }

        private static string FormatTime(double seconds)
        {
            var span = TimeSpan.FromSeconds(Math.Max(0, seconds));
            return (span.Hours > 0 ? span.Hours + ":" : "") + span.Minutes.ToString("00") + ":"
                + span.Seconds.ToString("00") + "." + span.Milliseconds.ToString("000");
        }

        private void SetStatus(string text)
        {
            StatusText.Text = text;
        }

        private void UpdateControlState()
        {
            bool has = _source != null;
            SeekSlider.IsEnabled = has;
            PlayButton.Content = _playing && _direction > 0 ? "■ 停止" : "▶ 再生";
            ReverseButton.Content = _playing && _direction < 0 ? "■ 停止" : "◀ 逆再生";
        }

        // *******************************************************************************
        // 再生・コマ送り

        private void SetAnchor(int frame)
        {
            _anchorFrame = frame;
            _anchorTime = _clock.Elapsed.TotalSeconds;
            ResyncAudio();
        }

        // 従来方式(映像もOpenCV)の音。順方向の再生中だけ鳴らす
        private void ResyncAudio()
        {
            if (_audio == null)
            {
                return;
            }
            if (_playing && !_mediaPlaying && _direction > 0 && _source != null)
            {
                _audio.Start(_anchorFrame / _source.Fps, _speed, false);
            }
            else if (!_mediaPlaying)
            {
                _audio.Stop();
            }
        }

        private void CloseAudio()
        {
            _audio?.Dispose();
            _audio = null;
            _audioTried = false;
        }

        private void VideoMedia_MediaOpened(object sender, RoutedEventArgs e)
        {
            // スマホの縦撮り動画などは、MediaElementが回転を反映せず向きが食い違うことがある。その動画は従来方式で再生する
            bool sameShape = _source != null && VideoMedia.NaturalVideoWidth == _source.Width && VideoMedia.NaturalVideoHeight == _source.Height;
            if (sameShape)
            {
                _mediaReady = true;
                SetStatus(_openInfo + "  [再生: Windows標準" + (VideoMedia.HasAudio ? "・音つき" : "・音声なし") + "]");
                ApplyVolume();
                PlayIfRequested();
            }
            else
            {
                EnableFallbackAudio("向きや大きさが食い違うため");
            }
        }

        private void PlayIfRequested()
        {
            if (_playWhenOpened)
            {
                Play(1);
            }
        }

        private void VideoMedia_MediaFailed(object sender, ExceptionRoutedEventArgs e)
        {
            if (_mediaPlaying)
            {
                // 再生の途中で失敗した。止めて従来方式に戻す
                Pause();
            }
            EnableFallbackAudio("Windows標準のプレーヤーでは開けないため");
        }

        // MediaElementが使えない動画: 映像はOpenCV、音はNAudioで鳴らす従来方式
        private void EnableFallbackAudio(string reason)
        {
            _mediaReady = false;
            if (_source == null)
            {
                return;
            }
            CloseAudio();
            _audio = AudioPlayer.TryOpen(_source.Path);
            _audioTried = true;
            ApplyVolume();
            SetStatus(_openInfo + "  [" + reason + "OpenCVで再生" + (_audio != null ? "(音は順方向のみ)" : "。この動画の音は出せません") + "]");
            PlayIfRequested();
        }

        private void VideoMedia_MediaEnded(object sender, RoutedEventArgs e)
        {
            if (!_mediaPlaying || _source == null)
            {
                return;
            }
            if (LoopCheck.IsChecked == true)
            {
                VideoMedia.Position = TimeSpan.Zero;
                VideoMedia.Play();
                RememberSeek(0);
                SyncBoostAudio(0);
            }
            else
            {
                // 終わったままの状態だと、次に再生位置を指定しても先頭から始まってしまう。Stop で巻き戻しておく
                PauseMedia(_source.FrameCount - 1);
                VideoMedia.Stop();
            }
        }

        /// <summary>MediaElementの再生位置(秒)。位置を変えた直後で、まだ反映されていない間は行き先のほうを返す</summary>
        private double MediaSeconds()
        {
            double position = VideoMedia.Position.TotalSeconds;
            if (_seekTarget >= 0)
            {
                double passed = _clock.Elapsed.TotalSeconds - _seekClock;
                if (passed < 1.0 && Math.Abs(position - _seekTarget) > passed * _speed + 0.3)
                {
                    return _seekTarget;
                }
                _seekTarget = -1;
            }
            return position;
        }

        private void RememberSeek(double seconds)
        {
            _seekTarget = seconds;
            _seekClock = _clock.Elapsed.TotalSeconds;
        }

        /// <summary>MediaElementの再生位置から、いまのフレーム番号を出す</summary>
        private int MediaFrameIndex()
        {
            // 次のコマの時刻になるまでは前のコマが映っているので、切り捨てる(0.01は、時刻の端数で1コマ手前になるのを防ぐ分)
            int index = (int)Math.Floor(MediaSeconds() * _source.Fps + 0.01);
            return Math.Max(0, Math.Min(index, _source.FrameCount - 1));
        }

        /// <summary>MediaElementでの再生を終え、止めた位置のフレームをOpenCVで正確に出し直す(コマ送りの起点になる)</summary>
        private void PauseMedia(int stopped)
        {
            _mediaPlaying = false;
            _playing = false;
            _audio?.Stop();
            ShowIndex(stopped);
            VideoMedia.Visibility = Visibility.Collapsed;
            UpdateControlState();
        }

        private void PlayMedia()
        {
            if (_source.Current >= _source.FrameCount - 1)
            {
                ShowIndex(0);
            }
            _direction = 1;
            _playing = true;
            _mediaPlaying = true;
            _mediaStartSeconds = _source.Current / _source.Fps;
            _mediaStartClock = _clock.Elapsed.TotalSeconds;
            // 指定の位置から動き出すまでは透明にして、前に止めた場所の絵が一瞬出るのを防ぐ(OnRendering で見せる)
            VideoMedia.Opacity = 0;
            VideoMedia.Visibility = Visibility.Visible;
            // Play のあとに位置を指定する(止まっている間の指定は、効かずに先頭から始まることがある)
            VideoMedia.Play();
            VideoMedia.SpeedRatio = _speed;
            VideoMedia.Position = TimeSpan.FromSeconds(_mediaStartSeconds);
            _seekTarget = -1;
            // 100%を超える音は、映像が動き出してから合わせて鳴らし始める(OnRendering)
            ApplyVolume();
            UpdateControlState();
        }

        // 100%を超える音量で、MediaElementの再生中か(音だけ _audio で増幅して鳴らす)
        private bool WantsBoost => _mediaPlaying && VolumeSlider.Value > 100 && MuteCheck.IsChecked != true && VideoMedia.HasAudio;

        private void ApplyVolume()
        {
            double volume = MuteCheck.IsChecked == true ? 0.0 : VolumeSlider.Value / 100.0;
            if (WantsBoost && !_audioTried)
            {
                _audioTried = true;
                _audio = AudioPlayer.TryOpen(_source.Path);
                if (_audio == null)
                {
                    SetStatus("この動画の音は、100%より大きくできませんでした(100%で鳴らすね)。");
                }
            }
            bool boost = WantsBoost && _audio != null;
            VideoMedia.Volume = boost ? 0.0 : Math.Min(1.0, volume);
            if (_audio == null)
            {
                return;
            }
            _audio.Volume = (float)volume;
            if (_mediaPlaying)
            {
                if (!boost)
                {
                    _audio.Stop();
                }
                else if (!_audio.IsPlaying && VideoMedia.Opacity > 0)
                {
                    SyncBoostAudio(MediaSeconds());
                }
            }
        }

        /// <summary>増幅して鳴らしている音を、映像の seconds の位置に合わせ直す</summary>
        private void SyncBoostAudio(double seconds)
        {
            if (WantsBoost && _audio != null)
            {
                _audio.Start(seconds, _speed, true);
                _outOfSync = 0;
                _nextSyncCheck = _clock.Elapsed.TotalSeconds + 0.3;
            }
        }

        // 映像と、増幅して鳴らしている音のずれを調べ、続けて大きくずれていたら合わせ直す
        private void CheckBoostSync()
        {
            double now = _clock.Elapsed.TotalSeconds;
            if (_audio == null || !WantsBoost || !_audio.IsPlaying || now < _nextSyncCheck || _seekTarget >= 0)
            {
                return;
            }
            _nextSyncCheck = now + 0.1;
            double position = VideoMedia.Position.TotalSeconds;
            double gap = position - _audio.PlayedSeconds;
            _outOfSync = Math.Abs(gap) > 0.05 * Math.Max(1.0, _speed) ? _outOfSync + 1 : 0;
            if (_outOfSync < 2)
            {
                return;
            }
            if (Math.Abs(gap) > 2.0)
            {
                SyncBoostAudio(position);
                return;
            }
            _audio.Shift(gap);
            _outOfSync = 0;
            _nextSyncCheck = now + 0.4;
        }

        private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (VolumeText != null && MuteCheck != null)
            {
                VolumeText.Text = VolumeSlider.Value.ToString("0") + "%";
                _settings.Volume = VolumeSlider.Value;
                ApplyVolume();
            }
        }

        private void ChangeVolume(double delta)
        {
            // 半端な値からでも、5%きざみの値にそろえる
            double next = Math.Round((VolumeSlider.Value + delta) / _volumeStep) * _volumeStep;
            VolumeSlider.Value = Math.Max(0, Math.Min(AppSettings.MaxVolume, next));
            if (delta > 0)
            {
                MuteCheck.IsChecked = false;
            }
            Notice("音量 " + VolumeSlider.Value.ToString("0") + "%" + (MuteCheck.IsChecked == true ? "(ミュート中)" : ""));
        }

        /// <summary>映像の左上に、少しの間だけ文字を出す</summary>
        private void Notice(string text)
        {
            NoticeText.Text = text;
            NoticePanel.Visibility = Visibility.Visible;
            _noticeTimer.Stop();
            _noticeTimer.Start();
        }

        private void MuteCheck_Changed(object sender, RoutedEventArgs e) { ApplyVolume(); }

        private void Play(int direction)
        {
            if (_source == null)
            {
                return;
            }
            _playWhenOpened = false;
            if (_mediaPlaying)
            {
                Pause();
            }
            if (direction > 0 && _mediaReady)
            {
                PlayMedia();
                return;
            }
            // 端にいるときは、反対側の端から始める
            if (direction > 0 && _source.Current >= _source.FrameCount - 1)
            {
                ShowIndex(0);
            }
            else if (direction < 0 && _source.Current <= 0)
            {
                ShowIndex(_source.FrameCount - 1);
            }
            _direction = direction;
            _playing = true;
            SetAnchor(_source.Current);
            _source.SetPrefetch(direction, _source.Current);
            UpdateControlState();
        }

        private void Pause()
        {
            _playWhenOpened = false;
            if (_mediaPlaying)
            {
                VideoMedia.Pause();
                // まだ動き出していなければ、始める前のフレームのまま
                PauseMedia(VideoMedia.Opacity > 0 ? MediaFrameIndex() : _source.Current);
            }
            else if (_playing)
            {
                _playing = false;
                _source?.SetPrefetch(0, 0);
                _audio?.Stop();
                UpdateControlState();
                UpdateInfo();
            }
        }

        private void TogglePlay(int direction)
        {
            if (_playing && _direction == direction)
            {
                Pause();
            }
            else
            {
                Play(direction);
            }
        }

        private void Step(int delta)
        {
            if (_source != null)
            {
                MoveTo((long)CurrentIndex() + delta);
            }
        }

        private void SeekSeconds(int seconds)
        {
            if (_source != null)
            {
                MoveTo((long)(CurrentIndex() + seconds * _source.Fps));
                Notice((seconds > 0 ? "▶▶ +" : "◀◀ -") + ActionText.Duration(Math.Abs(seconds)));
            }
        }

        private int CurrentIndex()
        {
            return _mediaPlaying && VideoMedia.Opacity > 0 ? MediaFrameIndex() : _source.Current;
        }

        /// <summary>表示する位置を変える。再生中なら止めずに、その位置から再生を続ける</summary>
        private void MoveTo(long frame)
        {
            int index = (int)Math.Max(0, Math.Min(frame, _source.FrameCount - 1));
            if (!_mediaPlaying)
            {
                ShowIndex(index);
                if (_playing)
                {
                    SetAnchor(_source.Current);
                    _source.SetPrefetch(_direction, _source.Current);
                }
                return;
            }
            double seconds = index / _source.Fps;
            VideoMedia.Position = TimeSpan.FromSeconds(seconds);
            RememberSeek(seconds);
            _source.MarkCurrent(index);
            UpdateInfo();
            if (VideoMedia.Opacity == 0)
            {
                // まだ動き出していないので、「動き出した」と見なす位置もずらす
                _mediaStartSeconds = seconds;
            }
            else
            {
                SyncBoostAudio(seconds);
            }
        }

        private void OnRendering(object sender, EventArgs e)
        {
            if (_mediaPlaying && _source != null)
            {
                if (VideoMedia.Opacity == 0)
                {
                    bool started = VideoMedia.Position.TotalSeconds > _mediaStartSeconds;
                    // PCが混んでいると動き出すまで数秒かかる。早く見せすぎると真っ黒になるので、それまでは止まった絵のままにしておく
                    if (!started && _clock.Elapsed.TotalSeconds - _mediaStartClock < 10.0)
                    {
                        return;
                    }
                    VideoMedia.Opacity = 1;
                    SyncBoostAudio(MediaSeconds());
                }
                CheckBoostSync();
                _source.MarkCurrent(MediaFrameIndex());
                UpdateInfo();
                return;
            }
            if (!_playing || _source == null)
            {
                return;
            }

            // 音が鳴っているときは音の再生位置を時計にして、音ズレを防ぐ。鳴っていなければ経過時間で進める
            double elapsed = _audio != null && _audio.IsPlaying
                ? Math.Max(0, _audio.PlayedSeconds - _anchorFrame / _source.Fps)
                : (_clock.Elapsed.TotalSeconds - _anchorTime) * _speed;
            long target = _anchorFrame + _direction * (long)(elapsed * _source.Fps);
            bool loop = LoopCheck.IsChecked == true;

            if (target >= _source.FrameCount || target < 0)
            {
                if (loop)
                {
                    int restart = _direction > 0 ? 0 : _source.FrameCount - 1;
                    SetAnchor(restart);
                    ShowIndex(restart);
                    _source.SetPrefetch(_direction, restart);
                    return;
                }
                else
                {
                    ShowIndex(_direction > 0 ? _source.FrameCount - 1 : 0);
                    Pause();
                    return;
                }
            }

            if (target != _source.Current)
            {
                // 先読みスレッドに目標を伝え、読めているところまでを待たずに表示する(間に合わなければ次の描画で)
                _source.SetPrefetch(_direction, (int)target);
                if (_source.TryUseLatest((int)target, _direction, DrawFrame))
                {
                    UpdateInfo();
                }
            }
        }

        private void SeekSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_updatingUi || _source == null)
            {
                return;
            }
            MoveTo((long)Math.Round(SeekSlider.Value));
        }

        private void PlayButton_Click(object sender, RoutedEventArgs e) { TogglePlay(1); }
        private void ReverseButton_Click(object sender, RoutedEventArgs e) { TogglePlay(-1); }
        private void PrevButton_Click(object sender, RoutedEventArgs e) { Step(-1); }
        private void NextButton_Click(object sender, RoutedEventArgs e) { Step(1); }

        private void SpeedCombo_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (!_updatingUi && SpeedCombo.SelectedIndex >= 0)
            {
                SetSpeed(_speedChoices[SpeedCombo.SelectedIndex]);
            }
        }

        /// <summary>再生速度を変える(再生中なら止めずに、そのまま速さだけ変わる)</summary>
        private void SetSpeed(double speed)
        {
            // 0.1ずつ足し引きすると端数がたまるので丸める(一覧の0.25があるため、小数第2位まで残す)
            _speed = Math.Max(_minSpeed, Math.Min(_maxSpeed, Math.Round(speed, 2)));
            _settings.Speed = _speed;
            _updatingUi = true;
            SpeedCombo.SelectedIndex = Array.IndexOf(_speedChoices, _speed);
            SpeedCombo.Text = SpeedText(_speed);
            _updatingUi = false;
            if (_mediaPlaying)
            {
                VideoMedia.SpeedRatio = _speed;
                if (VideoMedia.Opacity > 0)
                {
                    SyncBoostAudio(MediaSeconds());
                }
            }
            else if (_playing && _source != null)
            {
                SetAnchor(_source.Current);
            }
        }

        private static string SpeedText(double speed) { return speed.ToString("0.0#") + "x"; }

        private void ChangeSpeed(double speed)
        {
            SetSpeed(speed);
            Notice("速度 " + SpeedText(_speed));
        }

        // *******************************************************************************
        // キー・ホイール(どのキーがどの操作かは HotkeyMap が持つ)

        private static ModifierKeys CurrentModifiers => Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift);

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            Key key = Hotkey.RealKey(e);
            if (Hotkey.IsUsable(key) && _hotkeys.TryFind(new Hotkey(CurrentModifiers, key), out PlayerAction action))
            {
                // 押しっぱなしで何度も切り替わると困る操作は、最初の1回だけ動かす
                e.Handled = (e.IsRepeat && !CanRepeat(action)) || Run(action);
            }
        }

        private void Window_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            // 細かく刻んで届くホイールやタッチパッドもあるので、1目盛り(120)たまるごとに1回動かす
            if (Math.Sign(e.Delta) != Math.Sign(_wheelDelta))
            {
                _wheelDelta = 0;
            }
            _wheelDelta += e.Delta;
            while (Math.Abs(_wheelDelta) >= Mouse.MouseWheelDeltaForOneLine)
            {
                bool up = _wheelDelta > 0;
                _wheelDelta -= up ? Mouse.MouseWheelDeltaForOneLine : -Mouse.MouseWheelDeltaForOneLine;
                if (_hotkeys.TryFind(Hotkey.FromWheel(CurrentModifiers, up), out PlayerAction action))
                {
                    Run(action);
                }
            }
            e.Handled = true;
        }

        private static bool CanRepeat(PlayerAction action)
        {
            switch (action)
            {
                case PlayerAction.PlayPause:
                case PlayerAction.Reverse:
                case PlayerAction.Mute:
                case PlayerAction.Loop:
                case PlayerAction.SaveSnapshot:
                case PlayerAction.CopyImage:
                case PlayerAction.Fullscreen:
                case PlayerAction.OpenFile:
                case PlayerAction.OpenSettings:
                    return false;
                default:
                    return true;
            }
        }

        /// <summary>操作を実行する。いまはすることがない操作(全画面でないときの「全画面をやめる」)なら false</summary>
        private bool Run(PlayerAction action)
        {
            switch (action)
            {
                case PlayerAction.PlayPause: TogglePlay(1); break;
                case PlayerAction.Reverse: TogglePlay(-1); break;
                case PlayerAction.SeekForwardShort: SeekSeconds(_settings.SeekShortSeconds); break;
                case PlayerAction.SeekBackShort: SeekSeconds(-_settings.SeekShortSeconds); break;
                case PlayerAction.SeekForwardMiddle: SeekSeconds(_settings.SeekMiddleSeconds); break;
                case PlayerAction.SeekBackMiddle: SeekSeconds(-_settings.SeekMiddleSeconds); break;
                case PlayerAction.SeekForwardLong: SeekSeconds(_settings.SeekLongSeconds); break;
                case PlayerAction.SeekBackLong: SeekSeconds(-_settings.SeekLongSeconds); break;
                case PlayerAction.StepForward: Step(1); break;
                case PlayerAction.StepBack: Step(-1); break;
                case PlayerAction.StepForward10: Step(10); break;
                case PlayerAction.StepBack10: Step(-10); break;
                case PlayerAction.GoToStart: Step(int.MinValue / 2); break;
                case PlayerAction.GoToEnd: Step(int.MaxValue / 2); break;
                case PlayerAction.SpeedReset: ChangeSpeed(1.0); break;
                case PlayerAction.SpeedDown: ChangeSpeed(_speed - 0.1); break;
                case PlayerAction.SpeedUp: ChangeSpeed(_speed + 0.1); break;
                case PlayerAction.SpeedPresetUp: ChangeSpeed(_speedChoices.Concat(new[] { _maxSpeed }).First(x => x > _speed || x == _maxSpeed)); break;
                case PlayerAction.SpeedPresetDown: ChangeSpeed(_speedChoices.Reverse().Concat(new[] { _minSpeed }).First(x => x < _speed || x == _minSpeed)); break;
                case PlayerAction.VolumeUp: ChangeVolume(_volumeStep); break;
                case PlayerAction.VolumeDown: ChangeVolume(-_volumeStep); break;
                case PlayerAction.Mute:
                    MuteCheck.IsChecked = MuteCheck.IsChecked != true;
                    Notice(MuteCheck.IsChecked == true ? "ミュート" : "音量 " + VolumeSlider.Value.ToString("0") + "%");
                    break;
                case PlayerAction.Loop:
                    LoopCheck.IsChecked = LoopCheck.IsChecked != true;
                    Notice(LoopCheck.IsChecked == true ? "ループする" : "ループしない");
                    break;
                case PlayerAction.SaveSnapshot: CaptureToFile(); break;
                case PlayerAction.CopyImage: CopyToClipboard(); break;
                case PlayerAction.Fullscreen: ToggleFullscreen(); break;
                case PlayerAction.ExitFullscreen:
                    if (!_fullscreen)
                    {
                        return false;
                    }
                    ToggleFullscreen();
                    break;
                case PlayerAction.Scale50: FitWindow(0.5, false); break;
                case PlayerAction.Scale100: FitWindow(1.0, false); break;
                case PlayerAction.Scale200: FitWindow(2.0, false); break;
                case PlayerAction.ZoomIn: ZoomWindow(1.1); break;
                case PlayerAction.ZoomOut: ZoomWindow(1 / 1.1); break;
                case PlayerAction.OpenFile: OpenWithDialog(); break;
                case PlayerAction.OpenSettings: OpenSettings(); break;
            }
            return true;
        }

        private void ZoomWindow(double ratio)
        {
            if (_source != null)
            {
                FitWindow(CurrentScale() * ratio, false);
            }
        }

        // *******************************************************************************
        // ウィンドウの拡大縮小・全画面

        /// <summary>動画1ピクセルが画面の何ピクセルで映っているか(等倍=1.0)</summary>
        private double CurrentScale()
        {
            DpiScale dpi = VisualTreeHelper.GetDpi(this);
            double hostW = VideoHost.ActualWidth * dpi.DpiScaleX;
            double hostH = VideoHost.ActualHeight * dpi.DpiScaleY;
            return Math.Min(hostW / _source.Width, hostH / _source.Height);
        }

        /// <summary>動画の表示部分が「動画の大きさ × scale」になるよう、ウィンドウの大きさを変える(画面に収まらなければ縮める)</summary>
        private void FitWindow(double scale, bool onlyShrinkToScreen)
        {
            if (_source == null || _fullscreen || WindowState != WindowState.Normal)
            {
                return;
            }
            UpdateLayout();
            DpiScale dpi = VisualTreeHelper.GetDpi(this);
            double videoW = _source.Width * scale / dpi.DpiScaleX;
            double videoH = _source.Height * scale / dpi.DpiScaleY;
            double chromeW = ActualWidth - VideoHost.ActualWidth;
            double frameH = ActualHeight - VideoHost.ActualHeight - ControlPanel.ActualHeight;

            Rect work = SystemParameters.WorkArea;
            double fit = 1.0;
            double width = 0;
            double chromeH = 0;
            // 操作パネルは幅が狭いほどボタンの段が増えて高くなる。変えたあとの幅での高さを使わないと、映像の上下左右に黒い帯が残る
            for (int i = 0; i < 4; i++)
            {
                width = Math.Max(MinWidth, videoW * fit + chromeW);
                ControlPanel.Measure(new System.Windows.Size(width - chromeW, double.PositiveInfinity));
                chromeH = frameH + ControlPanel.DesiredSize.Height;
                double next = Math.Min(1.0, Math.Min((work.Width - chromeW) / videoW, (work.Height - chromeH) / videoH));
                if (onlyShrinkToScreen)
                {
                    // 最初に開いたとき: 大きすぎる動画は画面の8割までに収める
                    next = Math.Min(next, Math.Min(work.Width * 0.8 / (videoW + chromeW), work.Height * 0.8 / (videoH + chromeH)));
                }
                if (Math.Abs(next - fit) < 0.0001)
                {
                    break;
                }
                fit = next;
            }
            ControlPanel.InvalidateMeasure();
            Width = width;
            Height = Math.Max(MinHeight, videoH * fit + chromeH);
            Left = Math.Max(work.Left, Math.Min(Left, work.Right - Width));
            Top = Math.Max(work.Top, Math.Min(Top, work.Bottom - Height));
        }

        private void ScaleButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is System.Windows.Controls.Button button
                && double.TryParse((string)button.Tag, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out double scale))
            {
                FitWindow(scale, false);
            }
        }

        private void FullscreenButton_Click(object sender, RoutedEventArgs e) { ToggleFullscreen(); }

        private void VideoHost_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2)
            {
                ToggleFullscreen();
            }
        }

        private void ToggleFullscreen()
        {
            if (!_fullscreen)
            {
                _savedStyle = WindowStyle;
                _savedState = WindowState;
                _savedResize = ResizeMode;
                _fullscreen = true;
                // 一度通常状態に戻してから枠なし+最大化にすると、タスクバーまで覆う全画面になる
                WindowState = WindowState.Normal;
                WindowStyle = WindowStyle.None;
                ResizeMode = ResizeMode.NoResize;
                WindowState = WindowState.Maximized;
                // 操作パネルは動画に重ねて、マウスを動かしたときだけ出す
                System.Windows.Controls.Grid.SetRowSpan(VideoHost, 2);
                _hidePanelTimer.Stop();
                _hidePanelTimer.Start();
            }
            else
            {
                _fullscreen = false;
                _hidePanelTimer.Stop();
                Mouse.OverrideCursor = null;
                ControlPanel.Visibility = Visibility.Visible;
                System.Windows.Controls.Grid.SetRowSpan(VideoHost, 1);
                WindowStyle = _savedStyle;
                ResizeMode = _savedResize;
                WindowState = _savedState;
            }
        }

        private Point _lastMouse;

        private void Window_MouseMove(object sender, MouseEventArgs e)
        {
            if (!_fullscreen)
            {
                return;
            }
            Point now = e.GetPosition(this);
            if (Math.Abs(now.X - _lastMouse.X) < 2 && Math.Abs(now.Y - _lastMouse.Y) < 2)
            {
                return;
            }
            _lastMouse = now;
            ControlPanel.Visibility = Visibility.Visible;
            Mouse.OverrideCursor = null;
            _hidePanelTimer.Stop();
            _hidePanelTimer.Start();
        }

        // *******************************************************************************
        // キャプチャ(元の画角)

        private void CaptureButton_Click(object sender, RoutedEventArgs e) { CaptureToFile(); }

        /// <summary>いま映っているフレームを、動画そのままの大きさのPNGで保存する(表示の大きさではない)</summary>
        private async void CaptureToFile()
        {
            if (_source == null)
            {
                return;
            }
            int frameNumber = CurrentIndex() + 1;
            Mat stopped = null;
            BitmapSource playing = CapturePlayingImage();
            if (playing == null && !_source.UseFrame(_source.Current, frame => stopped = frame.Clone()))
            {
                SetStatus("キャプチャできませんでした(フレームを読めません)。");
                return;
            }

            string name = Path.GetFileNameWithoutExtension(_source.Path) + "_" + frameNumber.ToString("000000") + ".png";
            string wanted = string.IsNullOrEmpty(_settings.SnapshotFolder) ? Path.GetDirectoryName(_source.Path) : _settings.SnapshotFolder;
            string size = _source.Width + "x" + _source.Height;
            // PNGにして書くのは時間がかかるので、裏で行う(その間も操作や再生を止めない)
            string saved = await Task.Run(() =>
            {
                using (stopped)
                {
                    return WriteSnapshot(playing != null ? EncodePng(playing) : stopped.ToBytes(".png"), name, wanted);
                }
            });
            SetStatus(saved != null
                ? "スナップショットを保存したよ: " + saved + "  (" + size + ")"
                    + (!string.Equals(Path.GetDirectoryName(saved), wanted.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase) ? "  ※ " + wanted + " には書けなかったため" : "")
                : "スナップショットを保存できませんでした。");
            Notice(saved != null ? "📷 保存したよ" : "保存できませんでした");
        }

        private static byte[] EncodePng(BitmapSource image)
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using (var memory = new MemoryStream())
            {
                encoder.Save(memory);
                return memory.ToArray();
            }
        }

        /// <summary>PNGを wanted に書く。書けないとき(読み取り専用・つながっていないドライブなど)は、ピクチャ\MoviePlayer に書く。どちらもだめなら null</summary>
        private static string WriteSnapshot(byte[] png, string name, string wanted)
        {
            foreach (string folder in new[] { wanted, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), _appName) })
            {
                try
                {
                    Directory.CreateDirectory(folder);
                    string path = UniquePath(Path.Combine(folder, name));
                    File.WriteAllBytes(path, png);
                    return path;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is NotSupportedException || ex is ArgumentException)
                {
                    // 次の候補へ
                }
            }
            return null;
        }

        /// <summary>
        /// MediaElementで再生している間に、いま映っている絵を動画そのままの大きさで写し取る(再生は止めない)。
        /// MediaElementで再生していないときは null
        /// </summary>
        private BitmapSource CapturePlayingImage()
        {
            if (!_mediaPlaying || VideoMedia.Opacity == 0)
            {
                return null;
            }
            var visual = new DrawingVisual();
            using (DrawingContext context = visual.RenderOpen())
            {
                context.DrawRectangle(new VisualBrush(VideoMedia) { Stretch = Stretch.Fill }, null, new Rect(0, 0, _source.Width, _source.Height));
            }
            var target = new RenderTargetBitmap(_source.Width, _source.Height, 96, 96, PixelFormats.Pbgra32);
            target.Render(visual);
            var image = new FormatConvertedBitmap(target, PixelFormats.Bgr24, null, 0);
            image.Freeze();
            return image;
        }

        // 同じ名前があれば上書きせず、_2 _3 … を付ける
        private static string UniquePath(string path)
        {
            if (!File.Exists(path))
            {
                return path;
            }
            string dir = Path.GetDirectoryName(path);
            string stem = Path.GetFileNameWithoutExtension(path);
            string ext = Path.GetExtension(path);
            for (int n = 2; ; n++)
            {
                string candidate = Path.Combine(dir, stem + "_" + n + ext);
                if (!File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        private void CopyToClipboard()
        {
            if (_source == null)
            {
                return;
            }
            BitmapSource image = CapturePlayingImage();
            if (image == null)
            {
                _source.UseFrame(_source.Current, frame =>
                {
                    int stride = (int)frame.Step();
                    image = BitmapSource.Create(frame.Width, frame.Height, 96, 96, PixelFormats.Bgr24, null,
                        frame.Data, stride * frame.Height, stride);
                    image.Freeze();
                });
            }
            if (image == null)
            {
                return;
            }
            try
            {
                Clipboard.SetImage(image);
                SetStatus("クリップボードにコピーしたよ(" + image.PixelWidth + "x" + image.PixelHeight + ")");
                Notice("コピーしたよ");
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                SetStatus("クリップボードを他のアプリが使っていてコピーできませんでした。");
            }
        }

        // *******************************************************************************

        private void Window_Closing(object sender, CancelEventArgs e)
        {
            CompositionTarget.Rendering -= OnRendering;
            _playing = false;
            Mouse.OverrideCursor = null;
            SaveSettings();
            _mediaPlaying = false;
            VideoMedia.Close();
            CloseAudio();
            _source?.Dispose();
            _source = null;
        }
    }
}
