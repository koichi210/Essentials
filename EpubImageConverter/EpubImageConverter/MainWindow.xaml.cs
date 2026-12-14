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

namespace EpubImageConverter
{
    public partial class MainWindow : Window
    {
        // 設定(settings.json)の置き場。実データは既定で%LOCALAPPDATA%\EpubImageConverter\にあり、
        // exe直下にはその場所を示す案内板ファイル(DataFolder.txt)だけを置く([[_Common/UserDataLocation.cs]])。
        // システムメニューの「データ保存先を変更」で差し替わるので readonly にしない
        private const string _appName = "EpubImageConverter";
        private string _userDataFolder = UserDataLocation.GetUserDataFolder(_appName);
        private string SettingsPath => Path.Combine(_userDataFolder, AppSettings.FileName);
        // 変換元は向きごとに別々に持つ(EPUBの一覧と、画像のフォルダ・zipの一覧)
        private readonly List<string> _epubSources = new List<string>();
        private readonly List<string> _imageSources = new List<string>();
        // 出力先は欄が1つなので、表に出ていない向きの分をここに取っておく
        private string _epubOutputText = "";
        private string _imageOutputText = "";
        private ConvertDirection _direction = ConvertDirection.EpubToImages;
        // 起動直後の設定の反映中は、チェックの変更を右クリックの登録・解除として扱わない
        private bool _loading = true;
        // 右クリックから開いたときの変換元・出力先は一時的なものなので、閉じるときに前回の分を書き戻す
        private readonly LaunchArguments _launch;
        private List<string> _savedEpubSources = new List<string>();
        private List<string> _savedImageSources = new List<string>();
        private string _savedEpubOutput = "";
        private string _savedImageOutput = "";
        // 向きのラジオを設定で切り替えている間は、切り替えの処理を走らせない
        private bool _applyingDirection;
        private List<string> _sources => _direction == ConvertDirection.EpubToImages ? _epubSources : _imageSources;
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

        // コマンドライン: EpubImageConverter.exe [EPUBかフォルダ…] [/out:出力先] [/autorun] [/log:ログファイル]
        // /autorun は起動したらすぐ変換し、終わったら閉じる(設定は保存しない)。動作確認・一括処理用
        private bool _autoRun;
        private string _autoRunLogPath;

        internal MainWindow(LaunchArguments launch)
        {
            _launch = launch ?? new LaunchArguments();
            // 設定の読み込み(初回は Newtonsoft.Json の読み込みと準備に時間がかかる)を、画面の組み立てと並行して進める
            MigrateLegacySettings();
            Task<AppSettings> settingsTask = Task.Run(() => AppSettings.Load(SettingsPath));
            InitializeComponent();

            ApplySettings(settingsTask.GetAwaiter().GetResult());
            if (_launch.FromContextMenu)
            {
                ApplyLaunchArguments();
            }
            else
            {
                ApplyCommandLine(Environment.GetCommandLineArgs().Skip(1).ToArray());
            }
            UpdateControlState();

            WpfDataFolderMenu.Attach(this, ChangeDataFolder);
            StandardTemplate.Wpf.WpfDarkTheme.AttachSystemMenu(this);
            ShowContextMenuState();
            _loading = false;
        }

        // 右クリックから開いたときは、選んだものだけを変換元にする(前回のリスト・出力先は閉じるときに書き戻す)。
        // 「PNGにする」「EPUBにまとめる」は確認なしですぐ変換を始めるので、出力先は選んだものの隣にする
        // (EPUB・zip・画像ならそのフォルダ、フォルダなら 画像 → EPUB はその親フォルダ・EPUB → PNG はそのフォルダ自身)
        private void ApplyLaunchArguments()
        {
            StoreOutputText();
            _savedEpubSources = _epubSources.ToList();
            _savedImageSources = _imageSources.ToList();
            _savedEpubOutput = _epubOutputText;
            _savedImageOutput = _imageOutputText;

            ConvertDirection? direction = _launch.ResolveDirection();
            if (direction.HasValue)
            {
                SetDirection(direction.Value);
            }
            _sources.Clear();
            AddSources(_launch.Paths);

            if (_launch.StartsImmediately)
            {
                string output = DefaultOutputFolder(_sources.FirstOrDefault());
                if (output != null)
                {
                    OutputFolderBox.Text = output;
                }
            }
        }

        private string DefaultOutputFolder(string firstSource)
        {
            if (string.IsNullOrEmpty(firstSource))
            {
                return null;
            }
            if (File.Exists(firstSource))
            {
                return Path.GetDirectoryName(firstSource);
            }
            if (_direction == ConvertDirection.ImagesToEpub)
            {
                // 画像のフォルダの隣(親フォルダ)に「フォルダ名.epub」を作る。ドライブ直下などで親が無ければそのフォルダの中
                DirectoryInfo parent = Directory.GetParent(firstSource);
                return parent != null ? parent.FullName : firstSource;
            }
            return firstSource;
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

        // 改名前(EpubToPng)の設定が残っていて、新しい名前の設定がまだ無いときは、前の設定をそのまま引き継ぐ
        private void MigrateLegacySettings()
        {
            try
            {
                if (File.Exists(SettingsPath))
                {
                    return;
                }
                string legacy = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EpubToPng", AppSettings.FileName);
                if (File.Exists(legacy))
                {
                    Directory.CreateDirectory(_userDataFolder);
                    File.Copy(legacy, SettingsPath);
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // 引き継げなくても既定の設定で始められる
            }
        }

        private void ApplyCommandLine(string[] args)
        {
            // 向きの指定は他の指定(/out: など)より先に反映する(出力先がどちらの向きの欄に入るかが変わるため)
            if (args.Any(a => string.Equals(a, "/toepub", StringComparison.OrdinalIgnoreCase)))
            {
                SetDirection(ConvertDirection.ImagesToEpub);
            }
            else if (args.Any(a => string.Equals(a, "/topng", StringComparison.OrdinalIgnoreCase)))
            {
                SetDirection(ConvertDirection.EpubToImages);
            }

            var paths = new List<string>();
            foreach (string arg in args)
            {
                if (string.Equals(arg, "/autorun", StringComparison.OrdinalIgnoreCase))
                {
                    _autoRun = true;
                }
                else if (string.Equals(arg, "/toepub", StringComparison.OrdinalIgnoreCase) || string.Equals(arg, "/topng", StringComparison.OrdinalIgnoreCase))
                {
                    // 上で反映済み
                }
                else if (string.Equals(arg, "/ltr", StringComparison.OrdinalIgnoreCase))
                {
                    LeftToRightRadio.IsChecked = true;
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
            _epubSources.Clear();
            _imageSources.Clear();
            AddSourcesTo(_epubSources, settings.Sources);
            AddSourcesTo(_imageSources, settings.ImageSources);
            _epubOutputText = settings.OutputFolder ?? "";
            _imageOutputText = settings.EpubOutputFolder ?? "";
            SetDirection(settings.Direction, false);
            SubfolderCheck.IsChecked = settings.IncludeSubfolders;
            OverwriteCheck.IsChecked = settings.Overwrite;
            RightToLeftRadio.IsChecked = settings.RightToLeft;
            LeftToRightRadio.IsChecked = !settings.RightToLeft;
            PageWidthBox.Text = settings.PageWidth.ToString();
            PageHeightBox.Text = settings.PageHeight.ToString();
            FontSizeBox.Text = settings.FontSize.ToString();
            MarginBox.Text = settings.Margin.ToString();
        }

        // 数値欄が正しくないときは既定値で保存する(読み直したときに壊れた値で始まらないように)
        private AppSettings CollectSettings()
        {
            var defaults = new AppSettings();
            StoreOutputText();
            return new AppSettings
            {
                Direction = _direction,
                Sources = _epubSources.ToList(),
                OutputFolder = _epubOutputText.Trim(),
                ImageSources = _imageSources.ToList(),
                EpubOutputFolder = _imageOutputText.Trim(),
                IncludeSubfolders = SubfolderCheck.IsChecked == true,
                Overwrite = OverwriteCheck.IsChecked == true,
                RightToLeft = RightToLeftRadio.IsChecked == true,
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
        // 変換の向き(EPUB → PNG / 画像 → EPUB)

        // 出力先の欄に出ている文字を、いまの向きの分として取っておく
        private void StoreOutputText()
        {
            if (_direction == ConvertDirection.EpubToImages)
            {
                _epubOutputText = OutputFolderBox.Text;
            }
            else
            {
                _imageOutputText = OutputFolderBox.Text;
            }
        }

        // 画面を指定の向きに切り替える。変換元の一覧・出力先・表示する設定欄が向きごとに入れ替わる
        private void SetDirection(ConvertDirection next, bool storeCurrent = true)
        {
            if (storeCurrent)
            {
                StoreOutputText();
            }
            _direction = next;
            _applyingDirection = true;
            ToImagesRadio.IsChecked = next == ConvertDirection.EpubToImages;
            ToEpubRadio.IsChecked = next == ConvertDirection.ImagesToEpub;
            _applyingDirection = false;
            OutputFolderBox.Text = next == ConvertDirection.EpubToImages ? _epubOutputText : _imageOutputText;
            RefreshSourceList();
            UpdateDirectionTexts();
        }

        private void DirectionRadio_Changed(object sender, RoutedEventArgs e)
        {
            if (_applyingDirection)
            {
                return;
            }
            SetDirection(ToEpubRadio.IsChecked == true ? ConvertDirection.ImagesToEpub : ConvertDirection.EpubToImages);
        }

        private void UpdateDirectionTexts()
        {
            bool toEpub = _direction == ConvertDirection.ImagesToEpub;
            PageSettingsPanel.Visibility = toEpub ? Visibility.Collapsed : Visibility.Visible;
            ReadingDirectionPanel.Visibility = toEpub ? Visibility.Visible : Visibility.Collapsed;
            // 文字のページを描くプレビューは、EPUB → PNG のときだけ使う
            PreviewGroup.Visibility = toEpub ? Visibility.Collapsed : Visibility.Visible;

            if (toEpub)
            {
                SourceList.ToolTip = "ここに登録した画像のフォルダ・zip・cbz を、1冊ずつEPUBにします(サブフォルダの中の画像のフォルダも対象にできます)。"
                    + "画像ファイルを入れると、それが入っているフォルダを追加します。ドラッグ＆ドロップでも追加できます";
                OutputFolderBox.ToolTip = "この下に、フォルダ名(zipならzipの名前)の「本の名前.epub」を1冊ずつ作ります。ページは画像のファイル名の順(2 は 10 より前)です。"
                    + "エクスプローラーからフォルダをこの欄へドラッグ＆ドロップしても設定できます";
                OverwriteCheck.Content = "同じ名前のEPUBがあれば作り直す";
                OverwriteCheck.ToolTip = "オフのときは、出力先に同じ名前のEPUBがすでにある本を飛ばします。オンのときは前のEPUBをごみ箱へ移してから作り直します";
                NoteText.Text = "画像のフォルダ(PNG・JPEG・GIF・WebP)かzip・cbzを、1ファイルの固定レイアウトEPUBにまとめます。"
                    + "PNG・JPEG・GIFは作り直さずそのまま入れるので画質は変わらず、サイズもほぼ同じです(WebPだけPNGにします)。元の画像はそのまま残します。";
            }
            else
            {
                SourceList.ToolTip = "ここに登録したEPUBと、フォルダ(とそのサブフォルダ)の中のEPUBを変換します。ドラッグ＆ドロップでも追加できます";
                OutputFolderBox.ToolTip = "この下に、EPUBのファイル名のフォルダを本ごとに作り、0001.png から順にページを書き出します。"
                    + "エクスプローラーからフォルダをこの欄へドラッグ＆ドロップしても設定できます";
                OverwriteCheck.Content = "同じ名前のフォルダがあれば作り直す";
                OverwriteCheck.ToolTip = "オフのときは、出力先に同じ名前のフォルダがすでにある本を飛ばします。オンのときは前のフォルダをごみ箱へ移してから作り直します";
                NoteText.Text = "画像だけのページは中の画像をそのまま取り出し、文字のページは組版して撮ります。元のEPUBはそのまま残します。";
            }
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
            else if (_launch.StartsImmediately && _sources.Count > 0)
            {
                // 「PNGにする」「EPUBにまとめる」: 画面で確認は挟まず、開いたらすぐ変換を始める
                await StartConvertAsync();
            }
        }

        private async void ConvertButton_Click(object sender, RoutedEventArgs e)
        {
            await StartConvertAsync();
        }

        private async Task StartConvertAsync()
        {
            bool toEpub = _direction == ConvertDirection.ImagesToEpub;
            if (_sources.Count == 0)
            {
                ShowInputError(toEpub ? "変換元の画像のフォルダかzipを追加してください。" : "変換元のEPUBかフォルダを追加してください。", AddFileButton);
                return;
            }
            string outputFolder = OutputFolderBox.Text.Trim();
            if (outputFolder.Length == 0 || !Path.IsPathRooted(outputFolder))
            {
                ShowInputError("出力先のフォルダを選んでください(D:\\… のような完全なパスで)。", OutputFolderBox);
                return;
            }

            RenderOptions render = null;
            if (!toEpub)
            {
                string renderError = ReadRenderOptions(out render);
                if (renderError != null)
                {
                    ShowInputError(renderError, PageWidthBox);
                    return;
                }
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
            string fullOutputFolder = Path.GetFullPath(outputFolder);
            List<string> sources = _sources.ToList();
            string target = toEpub ? "画像の本" : "EPUB";

            _cts = new CancellationTokenSource();
            _isConverting = true;
            UpdateControlState();
            WorkProgressBar.Value = 0;
            WorkProgressBar.IsIndeterminate = true;
            StatusText.Text = target + "を探しています…";
            AddLog(string.Format("{0:HH:mm:ss} 変換開始({1}: 変換元 {2} 件 → {3})", DateTime.Now,
                toEpub ? "画像 → EPUB" : "EPUB → PNG", sources.Count, fullOutputFolder));
            var progress = new Progress<ConvertProgress>(p => ShowProgress(p, toEpub));
            try
            {
                ConvertResult result;
                if (toEpub)
                {
                    result = await ImageEpubConverter.RunAsync(new ImageEpubOptions
                    {
                        Sources = sources,
                        IncludeSubfolders = settings.IncludeSubfolders,
                        OutputFolder = fullOutputFolder,
                        Overwrite = settings.Overwrite,
                        RightToLeft = settings.RightToLeft,
                    }, progress, _cts.Token);
                }
                else
                {
                    result = await EpubConverter.RunAsync(new ConvertOptions
                    {
                        Sources = sources,
                        IncludeSubfolders = settings.IncludeSubfolders,
                        OutputFolder = fullOutputFolder,
                        Overwrite = settings.Overwrite,
                        Render = render,
                    }, new OnDemandRenderer(this), progress, _cts.Token);
                }
                _isConverting = false;
                ShowResult(result, toEpub);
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

        private void ShowProgress(ConvertProgress progress, bool toEpub)
        {
            // 変換が終わった後に、遅れて届いた通知で表示を上書きしない
            if (!_isConverting)
            {
                return;
            }
            if (progress.Enumerating)
            {
                WorkProgressBar.IsIndeterminate = true;
                StatusText.Text = string.Format("{0}を探しています… {1:N0} 件  {2}", toEpub ? "画像の本" : "EPUB", progress.BookCount, progress.CurrentPath);
                return;
            }

            WorkProgressBar.IsIndeterminate = false;
            double bookRatio = progress.ItemCount == 0 ? 0 : (double)progress.ItemsDone / progress.ItemCount;
            double ratio = progress.BookCount == 0 ? 1 : (progress.BookNumber - 1 + bookRatio) / progress.BookCount;
            WorkProgressBar.Value = ratio * WorkProgressBar.Maximum;
            StatusText.Text = string.Format("変換中… {0:N0} / {1:N0} 冊目  {2:N0} {3}  {4}",
                progress.BookNumber, progress.BookCount, progress.PagesWritten, toEpub ? "ページ入れた" : "枚書き出し",
                Path.GetFileName(progress.CurrentPath.TrimEnd('\\')));
        }

        private void ShowResult(ConvertResult result, bool toEpub)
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
            string summary = string.Format("{0}: 対象 {1:N0} 冊 / 変換 {2:N0} 冊({3:N0} {4}) / スキップ({5}あり) {6:N0} 冊 / 失敗 {7:N0} 冊",
                result.Cancelled ? "中止" : "完了", result.Total, result.Converted, result.PagesWritten, toEpub ? "ページ" : "枚",
                toEpub ? "EPUB" : "フォルダ", result.Skipped, result.Failures.Count);
            AddLog(string.Format("{0:HH:mm:ss} {1}", DateTime.Now, summary));
            StatusText.Text = summary;

            // 閉じる途中・自動実行のときは、結果のダイアログは出さない
            if (_closeRequested || _autoRun)
            {
                return;
            }
            if (result.Total == 0 && !result.Cancelled && result.Failures.Count == 0)
            {
                MessageBox.Show(this, toEpub
                    ? "画像(PNG・JPEG・GIF・WebP)の入ったフォルダか、zip・cbz が見つかりませんでした。"
                    : "EPUBファイル(.epub)が見つかりませんでした。", Title, MessageBoxButton.OK, MessageBoxImage.Information);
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
            ToImagesRadio.IsEnabled = !busy;
            ToEpubRadio.IsEnabled = !busy;
            RightToLeftRadio.IsEnabled = !busy;
            LeftToRightRadio.IsEnabled = !busy;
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
            string folder = ChooseFolder(_direction == ConvertDirection.ImagesToEpub
                    ? "画像のフォルダ(またはその親フォルダ)を選んでください"
                    : "EPUBを探すフォルダを選んでください",
                last != null && File.Exists(last) ? Path.GetDirectoryName(last) : last);
            if (folder != null)
            {
                AddSources(new[] { folder });
            }
        }

        private void BrowseOutputButton_Click(object sender, RoutedEventArgs e)
        {
            string folder = ChooseFolder(_direction == ConvertDirection.ImagesToEpub
                    ? "EPUBを書き出すフォルダを選んでください(この下に本ごとの .epub を作ります)"
                    : "PNGを書き出すフォルダを選んでください(この下に本ごとのフォルダを作ります)",
                OutputFolderBox.Text.Trim());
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
            bool toEpub = _direction == ConvertDirection.ImagesToEpub;
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = toEpub ? "変換する画像のzip・cbzか画像を選んでください(複数可)" : "変換するEPUBを選んでください(複数可)",
                Filter = toEpub
                    ? "画像のzip・cbz・画像 (*.zip;*.cbz;*.png;*.jpg;*.jpeg;*.gif;*.webp)|*.zip;*.cbz;*.png;*.jpg;*.jpeg;*.gif;*.webp|すべてのファイル (*.*)|*.*"
                    : "EPUB (*.epub)|*.epub|すべてのファイル (*.*)|*.*",
                Multiselect = true,
            };
            if (dialog.ShowDialog(this) == true)
            {
                AddSources(dialog.FileNames);
            }
        }

        // いまの向きのリストの末尾に足す(同じパスは足さない)
        private void AddSources(IEnumerable<string> paths)
        {
            AddSourcesTo(_sources, paths);
            RefreshSourceList();
        }

        // 画像 → EPUB のときは、画像ファイルを入れると、それが入っているフォルダ(1冊分)を足す
        private void AddSourcesTo(List<string> target, IEnumerable<string> paths)
        {
            bool imagesToEpub = ReferenceEquals(target, _imageSources);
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
                if (imagesToEpub && File.Exists(normalized) && ImageEpubConverter.IsImage(normalized))
                {
                    normalized = Path.GetDirectoryName(normalized);
                }
                if (!target.Contains(normalized, StringComparer.OrdinalIgnoreCase))
                {
                    target.Add(normalized);
                }
            }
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
                MessageBoxResult answer = MessageBox.Show(this, "変換中です。中止して閉じますか？(書き出し途中の本は消します。終わった本は残ります)",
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
                AppSettings settings = CollectSettings();
                if (_launch.FromContextMenu)
                {
                    settings.Sources = _savedEpubSources;
                    settings.ImageSources = _savedImageSources;
                    settings.OutputFolder = _savedEpubOutput.Trim();
                    settings.EpubOutputFolder = _savedImageOutput.Trim();
                }
                settings.Save(SettingsPath);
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
