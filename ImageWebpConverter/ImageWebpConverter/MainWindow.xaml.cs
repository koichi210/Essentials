using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using StandardTemplate;
using StandardTemplate.Wpf;

namespace ImageWebpConverter
{
    public enum LogLevel
    {
        Normal,
        Warning,
        Error,
    }

    // ログの1行。同じ文章の行があっても別々に選べるように、文字列のままにしない
    public sealed class LogLine
    {
        public LogLine(string text, LogLevel level)
        {
            Text = text;
            Level = level;
        }

        public string Text { get; }
        public LogLevel Level { get; }

        public override string ToString()
        {
            return Text;
        }
    }

    public partial class MainWindow : Window
    {
        private static readonly int[] _parallelChoices = { 1, 2, 4, 8, 16 };
        private static readonly int[] _qualityChoices = { 50, 60, 70, 75, 80, 85, 90, 95, 100 };

        // 設定(settings.json)の置き場。実データは既定で%LOCALAPPDATA%\ImageWebpConverter\にあり、
        // exe直下にはその場所を示す案内板ファイル(DataFolder.txt)だけを置く([[_Common/UserDataLocation.cs]])。
        // システムメニューの「データ保存先を変更」で差し替わるので readonly にしない
        private const string _appName = "ImageWebpConverter";
        private string _userDataFolder = UserDataLocation.GetUserDataFolder(_appName);
        private string SettingsPath => Path.Combine(_userDataFolder, AppSettings.FileName);
        private readonly List<string> _sources = new List<string>();
        private CancellationTokenSource _cts;
        private bool _isConverting;
        // 変換中に閉じようとしたので、中止が終わったら閉じる
        private bool _closeRequested;
        // 起動直後の設定の反映中は、チェックの変更を右クリックの登録・解除として扱わない
        private bool _loading = true;
        // 右クリックから開いたときの変換元は前回のリストと入れ替えるので、閉じるときに前回のリストを書き戻す
        private readonly LaunchArguments _launch;
        private List<string> _savedSources = new List<string>();

        internal MainWindow(LaunchArguments launch)
        {
            _launch = launch ?? new LaunchArguments();
            // 設定の読み込み(初回は Newtonsoft.Json の読み込みと準備に時間がかかる)を、画面の組み立てと並行して進める
            Task<AppSettings> settingsTask = Task.Run(() => AppSettings.Load(SettingsPath));
            InitializeComponent();

            ParallelCombo.ItemsSource = _parallelChoices;
            QualityCombo.ItemsSource = _qualityChoices;
            ApplySettings(settingsTask.GetAwaiter().GetResult());
            ApplyLaunchArguments();
            UpdateControlState();

            WpfDataFolderMenu.Attach(this, ChangeDataFolder);
            WpfDarkTheme.AttachSystemMenu(this);
            ShowContextMenuState();
            _loading = false;

            if (_launch.StartsImmediately && _sources.Count > 0)
            {
                // 「webpへ変換」「pngへ変換」: 画面で確認は挟まず、開いたらすぐ変換を始める
                Loaded += (sender, args) => ConvertButton_Click(this, null);
            }
        }

        // 右クリックから開いたときは、選んだものだけを変換元にする(前回のリストは閉じるときに書き戻す)
        private void ApplyLaunchArguments()
        {
            if (!_launch.FromContextMenu)
            {
                return;
            }
            _savedSources = _sources.ToList();
            _sources.Clear();
            AddSources(_launch.Paths);
            ConvertMode? mode = _launch.ResolveMode();
            if (mode.HasValue)
            {
                ToPngRadio.IsChecked = mode == ConvertMode.ToPng;
                ToWebpRadio.IsChecked = mode != ConvertMode.ToPng;
            }
        }

        // *******************************************************************************
        // 右クリックメニューの登録(チェックを変えたらすぐ反映する)

        private void ShowContextMenuState()
        {
            // 登録済みなのにexeの場所が変わっていたら、新しい場所で登録し直す(右クリックが古い場所を指したままにしない)
            try
            {
                if (ContextMenuRegistrar.NeedsRefresh())
                {
                    ContextMenuRegistrar.Refresh();
                }
                ContextMenuCheck.IsChecked = ContextMenuRegistrar.IsRegistered();
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException || ex is System.Security.SecurityException || ex is IOException
                || ex is DllNotFoundException || ex is BadImageFormatException || ex is EntryPointNotFoundException)
            {
                ContextMenuCheck.IsChecked = false;
                StatusText.Text = "右クリックメニューの状態を確認できませんでした: " + ex.Message;
            }
        }

        private void ContextMenuCheck_Changed(object sender, RoutedEventArgs e)
        {
            if (_loading)
            {
                return;
            }
            try
            {
                if (ContextMenuCheck.IsChecked == true)
                {
                    ContextMenuRegistrar.Register();
                    StatusText.Text = "右クリックメニューに追加しました(Windows 11では「その他のオプションを確認」の中です)。";
                }
                else
                {
                    ContextMenuRegistrar.Unregister();
                    StatusText.Text = "右クリックメニューから外しました。";
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException || ex is System.Security.SecurityException || ex is IOException
                || ex is DllNotFoundException || ex is BadImageFormatException || ex is EntryPointNotFoundException)
            {
                StatusText.Text = "右クリックメニューを変更できませんでした: " + ex.Message;
            }
        }

        private void ApplySettings(AppSettings settings)
        {
            _sources.Clear();
            AddSources(settings.Sources);
            SubfolderCheck.IsChecked = settings.IncludeSubfolders;
            OverwriteCheck.IsChecked = settings.Overwrite;
            BackupCheck.IsChecked = settings.KeepBackup;
            OutputFolderCheck.IsChecked = settings.UseOutputFolder;
            OutputFolderBox.Text = settings.OutputFolder ?? "";
            TimestampCheck.IsChecked = settings.KeepTimestamps;
            ParallelCombo.SelectedItem = _parallelChoices.Contains(settings.MaxParallelism) ? settings.MaxParallelism : 4;
            QualityCombo.SelectedItem = _qualityChoices.Contains(settings.Quality) ? settings.Quality : 85;
            ToPngRadio.IsChecked = settings.Mode == ConvertMode.ToPng;
            ToWebpRadio.IsChecked = settings.Mode != ConvertMode.ToPng;
            LosslessCheck.IsChecked = settings.Lossless;
            JpegLossyCheck.IsChecked = settings.JpegAlwaysLossy;
            KeepSmallerCheck.IsChecked = settings.KeepOriginalIfNotSmaller;
        }

        private AppSettings CollectSettings()
        {
            return new AppSettings
            {
                Sources = _sources.ToList(),
                IncludeSubfolders = SubfolderCheck.IsChecked == true,
                Overwrite = OverwriteCheck.IsChecked == true,
                KeepBackup = BackupCheck.IsChecked == true,
                UseOutputFolder = OutputFolderCheck.IsChecked == true,
                OutputFolder = OutputFolderBox.Text.Trim(),
                KeepTimestamps = TimestampCheck.IsChecked == true,
                MaxParallelism = ParallelCombo.SelectedItem is int parallelism ? parallelism : 4,
                Mode = ToPngRadio.IsChecked == true ? ConvertMode.ToPng : ConvertMode.ToWebp,
                Quality = QualityCombo.SelectedItem is int quality ? quality : 85,
                Lossless = LosslessCheck.IsChecked == true,
                JpegAlwaysLossy = JpegLossyCheck.IsChecked == true,
                KeepOriginalIfNotSmaller = KeepSmallerCheck.IsChecked == true,
            };
        }

        // *******************************************************************************
        // データ保存先フォルダの変更(システムメニューの「データ保存先を変更」から呼ばれる)

        private void ChangeDataFolder()
        {
            if (_isConverting)
            {
                MessageBox.Show(this, "変換中は保存先を変更できません。終わってからやり直してください。",
                    Title, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            DataFolderMenu.ChangeDataFolder(_appName, _userDataFolder, MoveSettingFile, newFolder =>
            {
                _userDataFolder = newFolder;
                ApplySettings(AppSettings.Load(SettingsPath));
                UpdateControlState();
            });
        }

        // 設定ファイルは1つだけなので、全プロファイルの引っ越しではなくこの1ファイルだけを移す
        private void MoveSettingFile(string oldFolder, string newFolder)
        {
            string oldPath = Path.Combine(oldFolder, AppSettings.FileName);
            string newPath = Path.Combine(newFolder, AppSettings.FileName);
            if (!File.Exists(oldPath) || File.Exists(newPath))
            {
                return;
            }

            MessageBoxResult moveResult = MessageBox.Show(this,
                "既存の設定ファイルを新しい保存先に移動しますか？" + Environment.NewLine + Environment.NewLine
                    + "移動元: " + oldPath + Environment.NewLine
                    + "移動先: " + newPath,
                _appName + " - 設定ファイルの引っ越し",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (moveResult != MessageBoxResult.Yes)
            {
                return;
            }

            try
            {
                File.Move(oldPath, newPath);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                MessageBox.Show(this, "移動に失敗したよ: " + ex.Message,
                    _appName + " - 設定ファイルの引っ越し", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        // *******************************************************************************
        // 変換

        private async void ConvertButton_Click(object sender, RoutedEventArgs e)
        {
            if (_sources.Count == 0)
            {
                MessageBox.Show(this, "変換元のフォルダかファイルを追加してください。", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                AddFolderButton.Focus();
                return;
            }

            AppSettings settings = CollectSettings();
            string outputFolder = null;
            if (settings.KeepBackup && settings.UseOutputFolder)
            {
                string error;
                outputFolder = ImageConverter.NormalizeOutputFolder(settings.OutputFolder, out error);
                if (outputFolder == null)
                {
                    MessageBox.Show(this, error, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                    OutputFolderBox.Focus();
                    return;
                }
            }
            var options = new ConvertOptions
            {
                Sources = settings.Sources,
                IncludeSubfolders = settings.IncludeSubfolders,
                Overwrite = settings.Overwrite,
                KeepBackup = settings.KeepBackup,
                OutputFolder = outputFolder,
                KeepTimestamps = settings.KeepTimestamps,
                MaxParallelism = settings.MaxParallelism,
                Mode = settings.Mode,
                Quality = settings.Quality,
                Lossless = settings.Lossless,
                JpegAlwaysLossy = settings.JpegAlwaysLossy,
                KeepOriginalIfNotSmaller = settings.KeepOriginalIfNotSmaller,
            };

            // 作業フォルダが変換元の中だと、フォルダの名前を変えられない(変換元はフルパスなので移して困らない)
            Environment.CurrentDirectory = AppDomain.CurrentDomain.BaseDirectory;

            _cts = new CancellationTokenSource();
            _isConverting = true;
            UpdateControlState();
            WorkProgressBar.Value = 0;
            WorkProgressBar.IsIndeterminate = true;
            StatusText.Text = "画像とzipを探しています…";
            AddLog(string.Format("{0:HH:mm:ss} 変換開始(変換元 {1} 件)", DateTime.Now, options.Sources.Count)
                + (outputFolder != null ? " 出力先: " + outputFolder : ""));
            var progress = new Progress<ConvertProgress>(ShowProgress);
            try
            {
                CancellationToken token = _cts.Token;
                ConvertResult result = await Task.Run(() => ImageConverter.Run(options, progress, token));
                _isConverting = false;
                ShowResult(result);
            }
            finally
            {
                _isConverting = false;
                _cts.Dispose();
                _cts = null;
                UpdateControlState();
                if (_closeRequested)
                {
                    Close();
                }
            }
        }

        private void ShowProgress(ConvertProgress progress)
        {
            // 変換が終わった後に、間引かれて遅れて届いた通知で表示を上書きしない
            if (!_isConverting)
            {
                return;
            }
            if (progress.Copying)
            {
                WorkProgressBar.IsIndeterminate = true;
                StatusText.Text = "新しいフォルダにコピーしています…  " + progress.CurrentPath;
                return;
            }
            if (progress.Enumerating)
            {
                WorkProgressBar.IsIndeterminate = true;
                StatusText.Text = string.Format("画像とzipを探しています… {0:N0} 件  {1}", progress.Total, progress.CurrentPath);
                return;
            }

            WorkProgressBar.IsIndeterminate = false;
            // zipを変換中は、zipの中の進み具合も足して、バーが1ファイルごとにしか動かないのを防ぐ
            double inner = progress.SubTotal > 0 ? (double)progress.SubDone / progress.SubTotal : 0;
            double ratio = progress.Total == 0 ? 1 : Math.Min(1, (progress.Done + inner) / progress.Total);
            WorkProgressBar.Value = ratio * WorkProgressBar.Maximum;
            string inside = progress.SubTotal > 0 ? string.Format(" (中の画像 {0:N0} / {1:N0})", progress.SubDone, progress.SubTotal) : "";
            StatusText.Text = string.Format("変換中… {0:N0} / {1:N0}  {2}{3}", progress.Done, progress.Total, progress.CurrentPath, inside);
        }

        private void ShowResult(ConvertResult result)
        {
            WorkProgressBar.IsIndeterminate = false;
            if (!result.Cancelled)
            {
                WorkProgressBar.Value = WorkProgressBar.Maximum;
            }

            foreach (string note in result.Notes)
            {
                AddLog("  注意: " + note, LogLevel.Warning);
            }
            foreach (string failure in result.Failures)
            {
                AddLog("  失敗: " + failure, LogLevel.Error);
            }
            string summary = string.Format("{0}: 対象 {1:N0} 件 / 変換 {2:N0} 件(画像 {3:N0} 枚) / スキップ(変換済み・画像なし) {4:N0} 件 / 失敗・注意 {5:N0} 件",
                result.Cancelled ? "中止" : "完了", result.Total, result.Converted, result.Images, result.Skipped, result.Failures.Count);
            if (result.KeptOriginals > 0)
            {
                summary += string.Format(" / 小さくならず元のまま {0:N0} 枚", result.KeptOriginals);
            }
            if (result.InputBytes > 0)
            {
                summary += string.Format(" / 画像サイズ {0} → {1}({2:P0})", FormatSize(result.InputBytes), FormatSize(result.OutputBytes),
                    (double)result.OutputBytes / result.InputBytes);
            }
            AddLog(string.Format("{0:HH:mm:ss} {1}", DateTime.Now, summary), result.Failures.Count > 0 ? LogLevel.Error : LogLevel.Normal);
            StatusText.Text = summary;

            // 閉じる途中なので、結果のダイアログは出さない
            if (_closeRequested)
            {
                return;
            }
            if (result.Total == 0 && !result.Cancelled && result.Failures.Count == 0)
            {
                MessageBox.Show(this, (CurrentMode == ConvertMode.ToPng ? "WebP画像" : "PNG/JPEG画像") + "("
                    + string.Join(" / ", ImageConverter.SourceExtensions(CurrentMode)) + ")もzipも見つかりませんでした。",
                    Title, MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else if (result.Failures.Count > 0)
            {
                MessageBox.Show(this, summary + Environment.NewLine + Environment.NewLine + "失敗したファイルはログに出しています。",
                    Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            _cts?.Cancel();
            StatusText.Text = "中止しています…(変換中のファイルが終わるまでお待ちください)";
        }

        private void LosslessCheck_Changed(object sender, RoutedEventArgs e)
        {
            UpdateControlState();
        }

        private ConvertMode CurrentMode => ToPngRadio.IsChecked == true ? ConvertMode.ToPng : ConvertMode.ToWebp;

        private void ModeRadio_Changed(object sender, RoutedEventArgs e)
        {
            // 起動中(ラジオが全部できる前)に呼ばれても何もしない
            if (NoteText == null || ToPngRadio == null || QualityCombo == null)
            {
                return;
            }
            UpdateNote();
            UpdateControlState();
        }

        private void BackupCheck_Changed(object sender, RoutedEventArgs e)
        {
            UpdateNote();
            UpdateControlState();
        }

        private void OutputFolder_Changed(object sender, RoutedEventArgs e)
        {
            UpdateNote();
            UpdateControlState();
        }

        private void BrowseOutputButton_Click(object sender, RoutedEventArgs e)
        {
            using (var dialog = new System.Windows.Forms.FolderBrowserDialog())
            {
                dialog.Description = "変換結果を作るフォルダを選んでください";
                string error;
                string current = ImageConverter.NormalizeOutputFolder(OutputFolderBox.Text, out error);
                if (current != null && Directory.Exists(current))
                {
                    dialog.SelectedPath = current;
                }
                if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                {
                    OutputFolderBox.Text = dialog.SelectedPath;
                }
            }
        }

        // 設定の下の説明は、変換の向き・元を残すか・出力先を指定するかで変わる
        private void UpdateNote()
        {
            // 起動中(画面が全部できる前)に呼ばれても何もしない
            if (NoteText == null)
            {
                return;
            }
            string place = OutputFolderCheck.IsChecked == true ? "出力先のフォルダ" : "元と同じ場所";
            string extension = CurrentMode == ConvertMode.ToPng ? ".png" : ".webp";
            string targets = CurrentMode == ConvertMode.ToPng ? "中のWebPだけPNG" : "中のPNG/JPEGだけWebP";
            string suffix = ImageConverter.OutputSuffix(CurrentMode);
            NoteText.Text = BackupCheck.IsChecked == true
                ? string.Format("元は変えずに、{3}に、名前に {0} を付けて新しく作ります(フォルダは「名前{0}」、zipは{1}に差し替えた「名前{0}.zip」、画像は「名前{0}{2}」)。", suffix, targets, extension, place)
                : string.Format("画像は元と同じ名前の {0} を作り、zipは{1}に差し替えて上書きします。変換できた元の画像は削除します(元には戻せません)。", extension, targets);
        }

        private static string FormatSize(long bytes)
        {
            if (bytes >= 1024L * 1024 * 1024)
            {
                return (bytes / (1024.0 * 1024 * 1024)).ToString("0.0") + "GB";
            }
            if (bytes >= 1024L * 1024)
            {
                return (bytes / (1024.0 * 1024)).ToString("0.0") + "MB";
            }
            return (bytes / 1024.0).ToString("0") + "KB";
        }

        private void UpdateControlState()
        {
            // 起動中(画面が全部できる前)に呼ばれても何もしない
            if (CancelButton == null)
            {
                return;
            }
            bool busy = _isConverting;
            SourceList.IsEnabled = !busy;
            AddFolderButton.IsEnabled = !busy;
            AddFileButton.IsEnabled = !busy;
            RemoveSourceButton.IsEnabled = !busy;
            ClearSourceButton.IsEnabled = !busy;
            SubfolderCheck.IsEnabled = !busy;
            OverwriteCheck.IsEnabled = !busy;
            BackupCheck.IsEnabled = !busy;
            // 出力先は「名前_webp」を作る場所なので、元をその場で置き換えるときは使わない
            bool canChooseOutput = !busy && BackupCheck.IsChecked == true;
            OutputFolderCheck.IsEnabled = canChooseOutput;
            OutputFolderBox.IsEnabled = canChooseOutput && OutputFolderCheck.IsChecked == true;
            BrowseOutputButton.IsEnabled = OutputFolderBox.IsEnabled;
            TimestampCheck.IsEnabled = !busy;
            ParallelCombo.IsEnabled = !busy;
            ToWebpRadio.IsEnabled = !busy;
            ToPngRadio.IsEnabled = !busy;
            // 画質とロスレスはWebPにするときだけ。JPEGの指定はロスレスのときだけ意味があり、
            // ロスレスでもJPEGを画質指定にするなら画質は効く
            bool toWebp = CurrentMode == ConvertMode.ToWebp;
            LosslessCheck.IsEnabled = !busy && toWebp;
            KeepSmallerCheck.IsEnabled = !busy && toWebp;
            JpegLossyCheck.IsEnabled = !busy && toWebp && LosslessCheck.IsChecked == true;
            QualityCombo.IsEnabled = !busy && toWebp && (LosslessCheck.IsChecked != true || JpegLossyCheck.IsChecked == true);
            ConvertButton.IsEnabled = !busy;
            CancelButton.IsEnabled = busy;
        }

        // *******************************************************************************
        // 変換元のリスト

        private void AddFolderButton_Click(object sender, RoutedEventArgs e)
        {
            using (var dialog = new System.Windows.Forms.FolderBrowserDialog())
            {
                dialog.Description = (CurrentMode == ConvertMode.ToPng ? "WebP画像" : "PNG/JPEG画像") + "やzipを変換するフォルダを選んでください";
                dialog.ShowNewFolderButton = false;
                string last = _sources.LastOrDefault();
                string lastFolder = last != null && File.Exists(last) ? Path.GetDirectoryName(last) : last;
                if (lastFolder != null && Directory.Exists(lastFolder))
                {
                    dialog.SelectedPath = lastFolder;
                }
                if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                {
                    AddSources(new[] { dialog.SelectedPath });
                }
            }
        }

        private void AddFileButton_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "変換する" + (CurrentMode == ConvertMode.ToPng ? "WebP画像" : "PNG/JPEG画像") + "かzipを選んでください(複数可)",
                Filter = (CurrentMode == ConvertMode.ToPng ? "WebP画像とzip|" : "PNG/JPEG画像とzip|")
                    + string.Join(";", ImageConverter.SourceExtensions(CurrentMode).Concat(new[] { ImageConverter.ZipExtension }).Select(x => "*" + x))
                    + "|すべてのファイル (*.*)|*.*",
                Multiselect = true,
            };
            if (dialog.ShowDialog(this) == true)
            {
                AddSources(dialog.FileNames);
            }
        }

        // リストの末尾に足す(同じパスは足さない)
        private void AddSources(IEnumerable<string> paths)
        {
            foreach (string path in paths.Where(p => !string.IsNullOrWhiteSpace(p)))
            {
                string normalized;
                try
                {
                    normalized = Path.GetFullPath(path).TrimEnd('\\');
                    // 「D:\」が「D:」になるとカレントフォルダの意味になってしまうので戻す
                    if (normalized.EndsWith(":"))
                    {
                        normalized += "\\";
                    }
                }
                catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
                {
                    continue;
                }
                if (!_sources.Contains(normalized, StringComparer.OrdinalIgnoreCase))
                {
                    _sources.Add(normalized);
                }
            }
            RefreshSourceList();
        }

        private void RefreshSourceList()
        {
            SourceList.ItemsSource = null;
            SourceList.ItemsSource = _sources.ToList();
        }

        private void RemoveSourceButton_Click(object sender, RoutedEventArgs e)
        {
            RemoveSelectedSources();
        }

        private void SourceList_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Delete)
            {
                RemoveSelectedSources();
                e.Handled = true;
            }
        }

        private void RemoveSelectedSources()
        {
            foreach (string path in SourceList.SelectedItems.Cast<string>().ToList())
            {
                _sources.Remove(path);
            }
            RefreshSourceList();
        }

        private void ClearSourceButton_Click(object sender, RoutedEventArgs e)
        {
            _sources.Clear();
            RefreshSourceList();
        }

        // *******************************************************************************
        // ログ

        private void AddLog(string text, LogLevel level = LogLevel.Normal)
        {
            var line = new LogLine(text, level);
            LogList.Items.Add(line);
            LogList.ScrollIntoView(line);
        }

        private void LogList_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control)
            {
                CopySelectedLog();
                e.Handled = true;
            }
        }

        private void CopyLogMenu_Click(object sender, RoutedEventArgs e)
        {
            CopySelectedLog();
        }

        private void CopySelectedLog()
        {
            // 選んだ順ではなく画面の並び順でコピーする
            List<string> lines = LogList.Items.Cast<LogLine>().Where(item => LogList.SelectedItems.Contains(item))
                .Select(item => item.Text).ToList();
            if (lines.Count > 0)
            {
                Clipboard.SetText(string.Join(Environment.NewLine, lines));
            }
        }

        private void ClearLogMenu_Click(object sender, RoutedEventArgs e)
        {
            LogList.Items.Clear();
        }

        // *******************************************************************************
        // ウィンドウ

        private void Window_PreviewDragOver(object sender, DragEventArgs e)
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) && SourceList.IsEnabled ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        // フォルダもファイルもそのまま変換元に足す(複数可)。画像・zip以外のファイルは変換時に無視される
        private void Window_PreviewDrop(object sender, DragEventArgs e)
        {
            var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
            e.Handled = true;
            if (paths == null || !SourceList.IsEnabled)
            {
                return;
            }
            AddSources(paths);
        }

        private void Window_Closing(object sender, CancelEventArgs e)
        {
            if (_isConverting)
            {
                MessageBoxResult answer = MessageBox.Show(this, "変換中です。中止して閉じますか？(変換が終わった分は残ります)",
                    Title, MessageBoxButton.YesNo, MessageBoxImage.Question);
                // 今すぐ閉じると変換中のスレッドが書きかけの一時ファイル(.webp.tmp・.zip.tmp)を残して終わるので、
                // 中止を待ってから閉じ直す(ConvertButton_Click の finally)
                e.Cancel = true;
                if (answer == MessageBoxResult.Yes)
                {
                    _closeRequested = true;
                    CancelButton_Click(this, null);
                }
                return;
            }

            try
            {
                AppSettings settings = CollectSettings();
                if (_launch.FromContextMenu)
                {
                    settings.Sources = _savedSources;
                }
                settings.Save(SettingsPath);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // 設定が保存できなくても終了は妨げない
            }
        }
    }
}
