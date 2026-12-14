using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using StandardTemplate;
using StandardTemplate.Wpf;

namespace EpubToPng
{
    public partial class MainWindow : Window
    {
        // 設定(settings.json)の置き場。実データは既定で%LOCALAPPDATA%\EpubToPng\にあり、
        // exe直下にはその場所を示す案内板ファイル(DataFolder.txt)だけを置く([[_Common/UserDataLocation.cs]])。
        // システムメニューの「データ保存先を変更」で差し替わるので readonly にしない
        private const string _appName = "EpubToPng";
        private string _userDataFolder = UserDataLocation.GetUserDataFolder(_appName);
        private string SettingsPath => Path.Combine(_userDataFolder, AppSettings.FileName);
        private readonly List<string> _sources = new List<string>();
        private CancellationTokenSource _cts;
        private bool _isConverting;
        // 変換中に閉じようとしたので、中止が終わったら閉じる
        private bool _closeRequested;
        // WebView2(Edge)のキャッシュ置き場。exeの隣に作られるとリポジトリの中が汚れるので、ローカルのアプリデータに置く
        private static readonly string _webViewDataFolder =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), _appName, "WebView2");
        // WebView2 は Edge のプロセスを6〜7個起こして200MB以上使うので、起動時には作らない。
        // 文字のページを初めて描くときに作り、変換が終わったら閉じる(画像だけの本なら最後まで起こさない)
        private WebView2 _previewView;
        private WebViewPageRenderer _renderer;
        // この変換で準備に失敗したときの理由(同じ変換の中では準備をやり直さない)
        private string _rendererError;

        // コマンドライン: EpubToPng.exe [EPUBかフォルダ…] [/out:出力先] [/autorun] [/log:ログファイル]
        // /autorun は起動したらすぐ変換し、終わったら閉じる(設定は保存しない)。動作確認・一括処理用
        private bool _autoRun;
        private string _autoRunLogPath;

        public MainWindow()
        {
            // 設定の読み込み(初回は Newtonsoft.Json の読み込みと準備に時間がかかる)を、画面の組み立てと並行して進める
            Task<AppSettings> settingsTask = Task.Run(() => AppSettings.Load(SettingsPath));
            InitializeComponent();

            ApplySettings(settingsTask.GetAwaiter().GetResult());
            ApplyCommandLine(Environment.GetCommandLineArgs().Skip(1).ToArray());
            UpdateControlState();

            WpfDataFolderMenu.Attach(this, ChangeDataFolder);
            StandardTemplate.Wpf.WpfDarkTheme.AttachSystemMenu(this);
        }

        private void ApplyCommandLine(string[] args)
        {
            var paths = new List<string>();
            foreach (string arg in args)
            {
                if (string.Equals(arg, "/autorun", StringComparison.OrdinalIgnoreCase))
                {
                    _autoRun = true;
                }
                else if (arg.StartsWith("/out:", StringComparison.OrdinalIgnoreCase))
                {
                    OutputFolderBox.Text = arg.Substring("/out:".Length);
                }
                else if (arg.StartsWith("/log:", StringComparison.OrdinalIgnoreCase))
                {
                    _autoRunLogPath = arg.Substring("/log:".Length);
                }
                else
                {
                    paths.Add(arg);
                }
            }
            if (paths.Count > 0)
            {
                // exeにEPUBをドロップしたときは、前回の変換元ではなくドロップしたものだけを変換元にする
                _sources.Clear();
                AddSources(paths);
            }
        }

        private void ApplySettings(AppSettings settings)
        {
            _sources.Clear();
            AddSources(settings.Sources);
            SubfolderCheck.IsChecked = settings.IncludeSubfolders;
            OutputFolderBox.Text = settings.OutputFolder ?? "";
            OverwriteCheck.IsChecked = settings.Overwrite;
            PageWidthBox.Text = settings.PageWidth.ToString();
            PageHeightBox.Text = settings.PageHeight.ToString();
            FontSizeBox.Text = settings.FontSize.ToString();
            MarginBox.Text = settings.Margin.ToString();
        }

        // 数値欄が正しくないときは既定値で保存する(読み直したときに壊れた値で始まらないように)
        private AppSettings CollectSettings()
        {
            var defaults = new AppSettings();
            return new AppSettings
            {
                Sources = _sources.ToList(),
                IncludeSubfolders = SubfolderCheck.IsChecked == true,
                OutputFolder = OutputFolderBox.Text.Trim(),
                Overwrite = OverwriteCheck.IsChecked == true,
                PageWidth = ParseOr(PageWidthBox.Text, defaults.PageWidth),
                PageHeight = ParseOr(PageHeightBox.Text, defaults.PageHeight),
                FontSize = ParseOr(FontSizeBox.Text, defaults.FontSize),
                Margin = ParseOr(MarginBox.Text, defaults.Margin),
            };
        }

        private static int ParseOr(string text, int fallback)
        {
            int value;
            return int.TryParse(text.Trim(), out value) ? value : fallback;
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

        private async void Window_Loaded(object sender, RoutedEventArgs e)
        {
            UpdateControlState();

            if (_autoRun)
            {
                await StartConvertAsync();
                WriteAutoRunLog();
                Close();
            }
        }

        private async void ConvertButton_Click(object sender, RoutedEventArgs e)
        {
            await StartConvertAsync();
        }

        private async Task StartConvertAsync()
        {
            if (_sources.Count == 0)
            {
                ShowInputError("変換元のEPUBかフォルダを追加してください。", AddFileButton);
                return;
            }
            string outputFolder = OutputFolderBox.Text.Trim();
            if (outputFolder.Length == 0 || !Path.IsPathRooted(outputFolder))
            {
                ShowInputError("出力先のフォルダを選んでください(D:\\… のような完全なパスで)。", OutputFolderBox);
                return;
            }

            RenderOptions render;
            string renderError = ReadRenderOptions(out render);
            if (renderError != null)
            {
                ShowInputError(renderError, PageWidthBox);
                return;
            }
            try
            {
                Directory.CreateDirectory(outputFolder);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
            {
                ShowInputError("出力先のフォルダを作れません: " + ex.Message, OutputFolderBox);
                return;
            }

            AppSettings settings = CollectSettings();
            var options = new ConvertOptions
            {
                Sources = settings.Sources,
                IncludeSubfolders = settings.IncludeSubfolders,
                OutputFolder = Path.GetFullPath(outputFolder),
                Overwrite = settings.Overwrite,
                Render = render,
            };

            _cts = new CancellationTokenSource();
            _isConverting = true;
            UpdateControlState();
            WorkProgressBar.Value = 0;
            WorkProgressBar.IsIndeterminate = true;
            StatusText.Text = "EPUBを探しています…";
            AddLog(string.Format("{0:HH:mm:ss} 変換開始(変換元 {1} 件 → {2})", DateTime.Now, options.Sources.Count, options.OutputFolder));
            var progress = new Progress<ConvertProgress>(ShowProgress);
            try
            {
                ConvertResult result = await EpubConverter.RunAsync(options, new OnDemandRenderer(this), progress, _cts.Token);
                _isConverting = false;
                ShowResult(result);
            }
            finally
            {
                // 終わったらEdgeのプロセスごと閉じてメモリを返す(次の変換でまた作る)
                ReleaseRenderer();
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

        private string ReadRenderOptions(out RenderOptions render)
        {
            render = null;
            int width, height, fontSize, margin;
            if (!int.TryParse(PageWidthBox.Text.Trim(), out width) || width < 200 || width > 8000
                || !int.TryParse(PageHeightBox.Text.Trim(), out height) || height < 200 || height > 8000)
            {
                return "文字のページの幅と高さは 200〜8000 の数で入れてください。";
            }
            if (!int.TryParse(FontSizeBox.Text.Trim(), out fontSize) || fontSize < 8 || fontSize > 200)
            {
                return "文字の大きさは 8〜200 の数で入れてください。";
            }
            if (!int.TryParse(MarginBox.Text.Trim(), out margin) || margin < 0 || margin * 2 > Math.Min(width, height) - 100)
            {
                return "余白は 0 以上で、ページの幅・高さに本文が 100px 以上残る数にしてください。";
            }
            render = new RenderOptions { PageWidth = width, PageHeight = height, FontSize = fontSize, Margin = margin };
            return null;
        }

        private void ShowInputError(string message, Control focusTarget)
        {
            if (_autoRun)
            {
                AddLog(message);
                return;
            }
            MessageBox.Show(this, message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            focusTarget.Focus();
        }

        private void ShowProgress(ConvertProgress progress)
        {
            // 変換が終わった後に、遅れて届いた通知で表示を上書きしない
            if (!_isConverting)
            {
                return;
            }
            if (progress.Enumerating)
            {
                WorkProgressBar.IsIndeterminate = true;
                StatusText.Text = string.Format("EPUBを探しています… {0:N0} 件  {1}", progress.BookCount, progress.CurrentPath);
                return;
            }

            WorkProgressBar.IsIndeterminate = false;
            double bookRatio = progress.ItemCount == 0 ? 0 : (double)progress.ItemsDone / progress.ItemCount;
            double ratio = progress.BookCount == 0 ? 1 : (progress.BookNumber - 1 + bookRatio) / progress.BookCount;
            WorkProgressBar.Value = ratio * WorkProgressBar.Maximum;
            StatusText.Text = string.Format("変換中… {0:N0} / {1:N0} 冊目  {2:N0} 枚書き出し  {3}",
                progress.BookNumber, progress.BookCount, progress.PagesWritten, Path.GetFileName(progress.CurrentPath));
        }

        private void ShowResult(ConvertResult result)
        {
            WorkProgressBar.IsIndeterminate = false;
            if (!result.Cancelled)
            {
                WorkProgressBar.Value = WorkProgressBar.Maximum;
            }

            foreach (string detail in result.Details)
            {
                AddLog("  " + detail);
            }
            foreach (string failure in result.Failures)
            {
                AddLog("  失敗: " + failure);
            }
            string summary = string.Format("{0}: 対象 {1:N0} 冊 / 変換 {2:N0} 冊({3:N0} 枚) / スキップ(フォルダあり) {4:N0} 冊 / 失敗 {5:N0} 冊",
                result.Cancelled ? "中止" : "完了", result.Total, result.Converted, result.PagesWritten, result.Skipped, result.Failures.Count);
            AddLog(string.Format("{0:HH:mm:ss} {1}", DateTime.Now, summary));
            StatusText.Text = summary;

            // 閉じる途中・自動実行のときは、結果のダイアログは出さない
            if (_closeRequested || _autoRun)
            {
                return;
            }
            if (result.Total == 0 && !result.Cancelled && result.Failures.Count == 0)
            {
                MessageBox.Show(this, "EPUBファイル(.epub)が見つかりませんでした。", Title, MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else if (result.Failures.Count > 0)
            {
                MessageBox.Show(this, summary + Environment.NewLine + Environment.NewLine + "失敗した本はログに出しています。",
                    Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void WriteAutoRunLog()
        {
            if (string.IsNullOrEmpty(_autoRunLogPath))
            {
                return;
            }
            try
            {
                File.WriteAllLines(_autoRunLogPath, LogList.Items.Cast<string>(), Encoding.UTF8);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
            {
                // ログが書けなくても終了は妨げない
            }
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            _cts?.Cancel();
            StatusText.Text = "中止しています…(書き出し中のページが終わるまでお待ちください)";
        }

        private void UpdateControlState()
        {
            bool busy = _isConverting;
            SourceList.IsEnabled = !busy;
            AddFolderButton.IsEnabled = !busy;
            AddFileButton.IsEnabled = !busy;
            RemoveSourceButton.IsEnabled = !busy;
            ClearSourceButton.IsEnabled = !busy;
            OutputFolderBox.IsEnabled = !busy;
            BrowseOutputButton.IsEnabled = !busy;
            SubfolderCheck.IsEnabled = !busy;
            OverwriteCheck.IsEnabled = !busy;
            PageWidthBox.IsEnabled = !busy;
            PageHeightBox.IsEnabled = !busy;
            FontSizeBox.IsEnabled = !busy;
            MarginBox.IsEnabled = !busy;
            ConvertButton.IsEnabled = !busy;
            CancelButton.IsEnabled = busy;
        }

        // *******************************************************************************
        // 変換元のリスト・出力先

        private void AddFolderButton_Click(object sender, RoutedEventArgs e)
        {
            string last = _sources.LastOrDefault();
            string folder = ChooseFolder("EPUBを探すフォルダを選んでください", last != null && File.Exists(last) ? Path.GetDirectoryName(last) : last);
            if (folder != null)
            {
                AddSources(new[] { folder });
            }
        }

        private void BrowseOutputButton_Click(object sender, RoutedEventArgs e)
        {
            string folder = ChooseFolder("PNGを書き出すフォルダを選んでください(この下に本ごとのフォルダを作ります)", OutputFolderBox.Text.Trim());
            if (folder != null)
            {
                OutputFolderBox.Text = folder;
            }
        }

        private string ChooseFolder(string description, string initialFolder)
        {
            using (var dialog = new System.Windows.Forms.FolderBrowserDialog())
            {
                dialog.Description = description;
                if (!string.IsNullOrEmpty(initialFolder) && Directory.Exists(initialFolder))
                {
                    dialog.SelectedPath = initialFolder;
                }
                return dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK ? dialog.SelectedPath : null;
            }
        }

        private void AddFileButton_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "変換するEPUBを選んでください(複数可)",
                Filter = "EPUB (*.epub)|*.epub|すべてのファイル (*.*)|*.*",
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

        private void AddLog(string line)
        {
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
            List<string> lines = LogList.Items.Cast<string>().Where(item => LogList.SelectedItems.Contains(item)).ToList();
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

        // 出力先の欄に落としたら出力先にする。それ以外の場所なら、フォルダもファイルもそのまま変換元に足す(複数可)。
        // EPUB以外のファイルは変換時に無視される
        private void Window_PreviewDrop(object sender, DragEventArgs e)
        {
            var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
            e.Handled = true;
            if (paths == null || paths.Length == 0 || !SourceList.IsEnabled)
            {
                return;
            }
            if (IsOverOutputFolderBox(e))
            {
                SetOutputFolderFromDrop(paths[0]);
                return;
            }
            AddSources(paths);
        }

        private bool IsOverOutputFolderBox(DragEventArgs e)
        {
            // テキスト欄の中の部品(文字の表示部分など)に落ちることもあるので、座標で判定する
            Point point = e.GetPosition(OutputFolderBox);
            return point.X >= 0 && point.Y >= 0 && point.X < OutputFolderBox.ActualWidth && point.Y < OutputFolderBox.ActualHeight;
        }

        // フォルダならそのまま、ファイル(EPUBなど)ならそれが入っているフォルダを出力先にする
        private void SetOutputFolderFromDrop(string path)
        {
            string folder = Directory.Exists(path) ? path : Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(folder))
            {
                OutputFolderBox.Text = folder;
            }
        }

        private void Window_Closing(object sender, CancelEventArgs e)
        {
            if (_isConverting)
            {
                MessageBoxResult answer = MessageBox.Show(this, "変換中です。中止して閉じますか？(書き出し途中の本のフォルダは消します。終わった本は残ります)",
                    Title, MessageBoxButton.YesNo, MessageBoxImage.Question);
                // 今すぐ閉じると書きかけの「.part」フォルダと作業フォルダが残るので、中止を待ってから閉じ直す(StartConvertAsync の finally)
                e.Cancel = true;
                if (answer == MessageBoxResult.Yes)
                {
                    _closeRequested = true;
                    CancelButton_Click(this, null);
                }
                return;
            }

            if (_autoRun)
            {
                return;
            }
            try
            {
                CollectSettings().Save(SettingsPath);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // 設定が保存できなくても終了は妨げない
            }
        }

        // *******************************************************************************
        // WebView2 の準備と後片付け

        /// <summary>
        /// 文字のページを描く部品を用意する(初回だけWebView2を作って起こす)。
        /// 使えないとき(WebView2 ランタイムが無いなど)は理由をログに出して null を返し、この変換の間は作り直さない
        /// </summary>
        private async Task<WebViewPageRenderer> EnsureRendererAsync()
        {
            if (_renderer != null || _rendererError != null)
            {
                return _renderer;
            }
            var view = new WebView2();
            PreviewGroup.Content = view;
            var renderer = new WebViewPageRenderer(view, _webViewDataFolder);
            try
            {
                await renderer.InitializeAsync();
            }
            catch (Exception ex) when (ex is WebView2RuntimeNotFoundException || ex is IOException || ex is UnauthorizedAccessException
                || ex is System.Runtime.InteropServices.COMException)
            {
                PreviewGroup.Content = null;
                view.Dispose();
                _rendererError = ex.Message;
                AddLog("文字のページを描く部品(WebView2)を準備できませんでした: " + ex.Message);
                if (!_autoRun && !_closeRequested)
                {
                    MessageBox.Show(this,
                        "文字のページを描く部品(Microsoft Edge WebView2 ランタイム)を準備できませんでした。" + Environment.NewLine
                            + "画像だけのEPUBは変換できますが、文字のページがある本は失敗します。" + Environment.NewLine + Environment.NewLine
                            + ex.Message,
                        Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                return null;
            }
            _previewView = view;
            _renderer = renderer;
            return renderer;
        }

        private void ReleaseRenderer()
        {
            _renderer = null;
            _rendererError = null;
            if (_previewView != null)
            {
                PreviewGroup.Content = null;
                _previewView.Dispose();
                _previewView = null;
            }
        }

        /// <summary>
        /// 文字のページが来たときに初めて WebView2 を起こす描画部品。画像だけの本では WebView2 を作らない。
        /// WebView2 が使えないときは、画像だけのページは変換でき、描画の要るページでその本だけ失敗にする
        /// </summary>
        private sealed class OnDemandRenderer : IPageRenderer
        {
            private readonly MainWindow _owner;
            private string _bookFolder;
            // この本を WebView2 に登録済みか
            private WebViewPageRenderer _openedRenderer;

            public OnDemandRenderer(MainWindow owner)
            {
                _owner = owner;
            }

            public Task OpenBookAsync(string bookFolder)
            {
                _bookFolder = bookFolder;
                _openedRenderer = null;
                return Task.CompletedTask;
            }

            public async Task RenderAsync(EpubPage page, RenderOptions options, Func<byte[], Task> onPage, CancellationToken token)
            {
                if (_openedRenderer == null)
                {
                    WebViewPageRenderer renderer = await _owner.EnsureRendererAsync();
                    if (renderer == null)
                    {
                        throw new RenderException("文字のページを描く部品(WebView2)が使えないため変換できません(" + page.ContentPath + ")");
                    }
                    await renderer.OpenBookAsync(_bookFolder);
                    _openedRenderer = renderer;
                }
                await _openedRenderer.RenderAsync(page, options, onPage, token);
            }

            public async Task CloseBookAsync()
            {
                if (_openedRenderer != null)
                {
                    WebViewPageRenderer renderer = _openedRenderer;
                    _openedRenderer = null;
                    await renderer.CloseBookAsync();
                }
            }
        }
    }
}
