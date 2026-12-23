using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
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
        private static readonly double[] _speedChoices = { 0.1, 0.25, 0.5, 1, 2, 4 };

        // 設定(settings.json)の置き場。システムメニューの「データ保存先を変更」で差し替わる
        private string _userDataFolder = UserDataLocation.GetUserDataFolder(_appName);
        private string SettingsPath => Path.Combine(_userDataFolder, AppSettings.FileName);

        private VideoSource _source;
        // 順方向の再生はMediaElementに任せる(使えない動画は _audio+OpenCV の従来方式に戻す)
        private AudioPlayer _audio;
        private bool _mediaReady;
        private bool _mediaPlaying;
        private double _mediaStartSeconds;
        private double _mediaStartClock;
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

        private bool _updatingUi;
        private bool _fullscreen;
        private WindowStyle _savedStyle;
        private WindowState _savedState;
        private ResizeMode _savedResize;
        private readonly DispatcherTimer _hidePanelTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };

        public MainWindow()
        {
            InitializeComponent();

            SpeedCombo.ItemsSource = _speedChoices.Select(s => s + "x").ToList();
            ApplySettings(AppSettings.Load(SettingsPath));

            WpfDataFolderMenu.Attach(this, ChangeDataFolder);
            WpfDarkTheme.AttachSystemMenu(this);

            CompositionTarget.Rendering += OnRendering;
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
                    OpenFile(args[1]);
                }
            };
            UpdateControlState();
        }

        private void ApplySettings(AppSettings settings)
        {
            _settings = settings;
            LoopCheck.IsChecked = settings.Loop;
            VolumeSlider.Value = settings.Volume;
            int speedIndex = Array.IndexOf(_speedChoices, settings.Speed);
            SpeedCombo.SelectedIndex = speedIndex >= 0 ? speedIndex : Array.IndexOf(_speedChoices, 1.0);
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
                OpenFile(dialog.FileName);
            }
        }

        private void OpenFile(string path)
        {
            Pause();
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

            _source?.Dispose();
            _audio?.Dispose();
            _audio = null;
            _source = opened;
            _mediaReady = false;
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
                OpenFile(paths[0]);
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

        // 音は「順方向・等速で再生中」だけ鳴らす(それ以外は止める)
        private void ResyncAudio()
        {
            if (_audio == null)
            {
                return;
            }
            if (_playing && _direction > 0 && _speed == 1.0 && _source != null)
            {
                _audio.Start(_anchorFrame / _source.Fps);
            }
            else
            {
                _audio.Stop();
            }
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
            }
            else
            {
                EnableFallbackAudio("向きや大きさが食い違うため");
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
            _audio?.Dispose();
            _audio = AudioPlayer.TryOpen(_source.Path);
            ApplyVolume();
            SetStatus(_openInfo + "  [" + reason + "OpenCVで再生" + (_audio != null ? "(音は等速の順方向のみ)" : "。この動画の音は出せません") + "]");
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
            }
            else
            {
                // 終わったままの状態だと、次に再生位置を指定しても先頭から始まってしまう。Stop で巻き戻しておく
                PauseMedia(_source.FrameCount - 1);
                VideoMedia.Stop();
            }
        }

        /// <summary>MediaElementの再生位置から、いまのフレーム番号を出す</summary>
        private int MediaFrameIndex()
        {
            // 次のコマの時刻になるまでは前のコマが映っているので、切り捨てる(0.01は、時刻の端数で1コマ手前になるのを防ぐ分)
            int index = (int)Math.Floor(VideoMedia.Position.TotalSeconds * _source.Fps + 0.01);
            return Math.Max(0, Math.Min(index, _source.FrameCount - 1));
        }

        /// <summary>MediaElementでの再生を終え、止めた位置のフレームをOpenCVで正確に出し直す(コマ送りの起点になる)</summary>
        private void PauseMedia(int stopped)
        {
            _mediaPlaying = false;
            _playing = false;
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
            UpdateControlState();
        }

        private void ApplyVolume()
        {
            VideoMedia.Volume = MuteCheck.IsChecked == true ? 0.0 : VolumeSlider.Value / 100.0;
            if (_audio != null)
            {
                _audio.Volume = MuteCheck.IsChecked == true ? 0f : (float)(VolumeSlider.Value / 100.0);
            }
        }

        private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (VolumeSlider != null && MuteCheck != null)
            {
                _settings.Volume = VolumeSlider.Value;
                ApplyVolume();
            }
        }

        private void MuteCheck_Changed(object sender, RoutedEventArgs e) { ApplyVolume(); }

        private void Play(int direction)
        {
            if (_source == null)
            {
                return;
            }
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
            if (_source == null)
            {
                return;
            }
            Pause();
            ShowIndex(_source.Current + delta);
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
                }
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
                ? _audio.PlayedSeconds - _anchorFrame / _source.Fps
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
            int index = (int)Math.Round(SeekSlider.Value);
            if (_mediaPlaying)
            {
                VideoMedia.Position = TimeSpan.FromSeconds(index / _source.Fps);
                return;
            }
            ShowIndex(index);
            if (_playing)
            {
                SetAnchor(_source.Current);
            }
        }

        private void PlayButton_Click(object sender, RoutedEventArgs e) { TogglePlay(1); }
        private void ReverseButton_Click(object sender, RoutedEventArgs e) { TogglePlay(-1); }
        private void PrevButton_Click(object sender, RoutedEventArgs e) { Step(-1); }
        private void NextButton_Click(object sender, RoutedEventArgs e) { Step(1); }

        private void SpeedCombo_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (SpeedCombo.SelectedIndex < 0)
            {
                return;
            }
            _speed = _speedChoices[SpeedCombo.SelectedIndex];
            _settings.Speed = _speed;
            if (_mediaPlaying)
            {
                VideoMedia.SpeedRatio = _speed;
            }
            else if (_playing && _source != null)
            {
                SetAnchor(_source.Current);
            }
        }

        private void ChangeSpeed(int delta)
        {
            int index = Math.Max(0, Math.Min(_speedChoices.Length - 1, SpeedCombo.SelectedIndex + delta));
            SpeedCombo.SelectedIndex = index;
        }

        // *******************************************************************************
        // キー・ホイール

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            bool handled = true;

            switch (key)
            {
                case Key.Space: TogglePlay(1); break;
                case Key.R when !ctrl: TogglePlay(-1); break;
                case Key.Right: Step(shift ? 10 : 1); break;
                case Key.Left: Step(shift ? -10 : -1); break;
                case Key.Home: Step(int.MinValue / 2); break;
                case Key.End: Step(int.MaxValue / 2); break;
                case Key.Up: ChangeSpeed(1); break;
                case Key.Down: ChangeSpeed(-1); break;
                case Key.M: MuteCheck.IsChecked = MuteCheck.IsChecked != true; break;
                case Key.L: LoopCheck.IsChecked = LoopCheck.IsChecked != true; break;
                case Key.F:
                case Key.F11: ToggleFullscreen(); break;
                case Key.Escape:
                    if (_fullscreen) { ToggleFullscreen(); } else { handled = false; }
                    break;
                case Key.C when ctrl: CopyToClipboard(); break;
                case Key.C: CaptureToFile(); break;
                case Key.O when ctrl: OpenWithDialog(); break;
                case Key.D1:
                case Key.NumPad1: FitWindow(1.0, false); break;
                case Key.D2:
                case Key.NumPad2: FitWindow(2.0, false); break;
                case Key.D5:
                case Key.NumPad5: FitWindow(0.5, false); break;
                default: handled = false; break;
            }
            e.Handled = handled;
        }

        private void Window_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
            {
                // Ctrl+ホイール: ウィンドウの拡大縮小(動画に対する倍率を1割ずつ)
                if (_source != null)
                {
                    double current = CurrentScale();
                    FitWindow(current * (e.Delta > 0 ? 1.1 : 1 / 1.1), false);
                }
            }
            else
            {
                Step(e.Delta > 0 ? -1 : 1);
            }
            e.Handled = true;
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
        private void CaptureToFile()
        {
            if (_source == null)
            {
                return;
            }
            byte[] png = null;
            int width = 0;
            int height = 0;
            // 日本語パスでも書けるよう、PNGのバイト列にしてから自分で書く
            bool got = _source.UseFrame(_source.Current, frame =>
            {
                width = frame.Width;
                height = frame.Height;
                Cv2.ImEncode(".png", frame, out png);
            });
            if (!got)
            {
                SetStatus("キャプチャできませんでした(フレームを読めません)。");
                return;
            }
            int frameNumber = _source.Current + 1;

            string name = Path.GetFileNameWithoutExtension(_source.Path) + "_" + frameNumber.ToString("000000") + ".png";
            string saved = null;
            foreach (string folder in new[]
            {
                Path.GetDirectoryName(_source.Path),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), _appName),
            })
            {
                try
                {
                    Directory.CreateDirectory(folder);
                    string path = UniquePath(Path.Combine(folder, name));
                    File.WriteAllBytes(path, png);
                    saved = path;
                    break;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    // 動画のフォルダに書けないとき(読み取り専用など)は、ピクチャ\MoviePlayer に保存する
                }
            }
            SetStatus(saved != null
                ? "キャプチャを保存したよ: " + saved + "  (" + width + "x" + height + ")"
                : "キャプチャを保存できませんでした。");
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
            BitmapSource image = null;
            _source.UseFrame(_source.Current, frame =>
            {
                int stride = (int)frame.Step();
                image = BitmapSource.Create(frame.Width, frame.Height, 96, 96, PixelFormats.Bgr24, null,
                    frame.Data, stride * frame.Height, stride);
                image.Freeze();
            });
            if (image == null)
            {
                return;
            }
            try
            {
                Clipboard.SetImage(image);
                SetStatus("クリップボードにコピーしたよ(" + image.PixelWidth + "x" + image.PixelHeight + ")");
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
            try
            {
                _settings.Loop = LoopCheck.IsChecked == true;
                _settings.Save(SettingsPath);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // 設定が保存できなくても終了は妨げない
            }
            _mediaPlaying = false;
            VideoMedia.Close();
            _audio?.Dispose();
            _audio = null;
            _source?.Dispose();
            _source = null;
        }
    }
}
