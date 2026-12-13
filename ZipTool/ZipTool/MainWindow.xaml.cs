using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace ZipTool
{
    public partial class MainWindow : Window
    {
        private const string AppName = "ZipTool";

        private readonly string _verb;
        private readonly string _userDataFolder = StandardTemplate.UserDataLocation.GetUserDataFolder(AppName);
        private readonly ObservableCollection<string> _targets = new ObservableCollection<string>();
        private CancellationTokenSource _cts;
        private bool _running;
        private bool _loading = true;

        private string SettingsPath
        {
            get { return Path.Combine(_userDataFolder, AppSettings.FileName); }
        }

        /// <param name="verb">"compress"・"extract"・null(設定画面だけ)</param>
        public MainWindow(string verb, IEnumerable<string> paths)
        {
            _verb = verb;
            InitializeComponent();
            TargetList.ItemsSource = _targets;

            // Esc で画面を閉じる(圧縮・解凍の実行中は、うっかり閉じないよう何もしない)
            PreviewKeyDown += (sender, args) =>
            {
                if (args.Key == Key.Escape && !_running)
                {
                    args.Handled = true;
                    Close();
                }
            };

            ApplySettings(AppSettings.Load(SettingsPath));
            AddTargets(paths);
            // ダークモードのオン・オフは設定ファイルではなく WpfDarkTheme がこのPCに覚えている(同じ値なので切り替えは起きない)
            DarkModeCheck.IsChecked = StandardTemplate.Wpf.WpfDarkTheme.IsDark;

            // 登録済みなのにexeの場所が変わっていたら、新しい場所で登録し直す(右クリックが古い場所を指したままにしない)
            try
            {
                if (ContextMenuRegistrar.NeedsRefresh())
                {
                    ContextMenuRegistrar.Refresh();
                }
                ContextMenuCheck.IsChecked = ContextMenuRegistrar.IsRegistered();
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException || ex is System.Security.SecurityException || ex is IOException)
            {
                ContextMenuCheck.IsChecked = false;
                ShowStatus("右クリックメニューの状態を確認できませんでした: " + ex.Message);
            }

            CompressButton.IsDefault = _verb == "compress";
            ExtractButton.IsDefault = _verb == "extract";
            if (_verb == "extracthere")
            {
                // 「ここに解凍」: 設定を確認する画面は挟まず、開いたらすぐ、zip・rarと同じ場所へ解凍を始める
                Loaded += (sender, args) => ExtractTargets(true);
            }
            else if (_verb == "compresseach" || _verb == "compressbundle")
            {
                // 「個別に圧縮」「まとめて1ファイルに圧縮」: 設定の まとめる/個別 に関わらず、選んだ方で、すぐ圧縮を始める
                bool bundle = _verb == "compressbundle";
                Loaded += (sender, args) => CompressTargets(bundle);
            }
            UpdateControlState();
            _loading = false;
        }

        // *******************************************************************************
        // 設定

        private void ApplySettings(AppSettings s)
        {
            LevelFast.IsChecked = s.Level == ZipLevel.Fast;
            LevelNormal.IsChecked = s.Level == ZipLevel.Normal;
            LevelMax.IsChecked = s.Level == ZipLevel.Max;
            BundleRadio.IsChecked = s.Bundle;
            IndividualRadio.IsChecked = !s.Bundle;
            CompressCustomRadio.IsChecked = s.CompressToCustomFolder;
            CompressSameRadio.IsChecked = !s.CompressToCustomFolder;
            CompressFolderBox.Text = s.CompressFolder ?? "";
            ExtractCustomRadio.IsChecked = s.ExtractToCustomFolder;
            ExtractSameRadio.IsChecked = !s.ExtractToCustomFolder;
            ExtractFolderBox.Text = s.ExtractFolder ?? "";
            NamedFolderCheck.IsChecked = s.ExtractIntoNamedFolder;
            CloseWhenDoneCheck.IsChecked = s.CloseWhenDone;
        }

        private AppSettings CollectSettings()
        {
            // ビューア側で変えた項目(ShowPreview)を消さないよう、保存済みの設定から始めて、この画面の項目だけ上書きする
            AppSettings s = AppSettings.Load(SettingsPath);
            return new AppSettings
            {
                ShowPreview = s.ShowPreview,
                Level = LevelFast.IsChecked == true ? ZipLevel.Fast : LevelMax.IsChecked == true ? ZipLevel.Max : ZipLevel.Normal,
                Bundle = BundleRadio.IsChecked == true,
                CompressToCustomFolder = CompressCustomRadio.IsChecked == true,
                CompressFolder = CompressFolderBox.Text.Trim(),
                ExtractToCustomFolder = ExtractCustomRadio.IsChecked == true,
                ExtractFolder = ExtractFolderBox.Text.Trim(),
                ExtractIntoNamedFolder = NamedFolderCheck.IsChecked == true,
                CloseWhenDone = CloseWhenDoneCheck.IsChecked == true,
            };
        }

        private void SaveSettings()
        {
            try
            {
                CollectSettings().Save(SettingsPath);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                ShowStatus("設定を保存できませんでした: " + ex.Message);
            }
        }

        // *******************************************************************************
        // 対象リスト

        private void AddTargets(IEnumerable<string> paths)
        {
            foreach (string p in paths)
            {
                string path = p.Length > 3 ? p.TrimEnd('\\', '/') : p;
                if ((Directory.Exists(path) || File.Exists(path)) && !_targets.Contains(path, StringComparer.OrdinalIgnoreCase))
                {
                    _targets.Add(path);
                }
            }
            if (string.IsNullOrWhiteSpace(BundleNameBox.Text) || _lastDefaultBundleName == BundleNameBox.Text)
            {
                _lastDefaultBundleName = ZipService.DefaultBundleName(_targets.ToList());
                BundleNameBox.Text = _lastDefaultBundleName;
            }
            UpdateControlState();
        }

        private string _lastDefaultBundleName = "";

        // 解凍できるのは zip と rar
        private static bool IsZip(string path)
        {
            return ArchiveFile.IsSupported(path);
        }

        private void UpdateControlState()
        {
            bool idle = !_running;
            bool hasTarget = _targets.Count > 0;
            CompressButton.IsEnabled = idle && hasTarget;
            ExtractButton.IsEnabled = idle && _targets.Any(IsZip);
            CancelButton.IsEnabled = _running;
            EmptyHint.Visibility = hasTarget ? Visibility.Collapsed : Visibility.Visible;
            BundleNamePanel.IsEnabled = BundleRadio.IsChecked == true;
        }

        private void BundleRadio_Changed(object sender, RoutedEventArgs e)
        {
            if (BundleNamePanel != null)
            {
                BundleNamePanel.IsEnabled = BundleRadio.IsChecked == true;
            }
        }

        private void TargetList_ContextMenuOpening(object sender, System.Windows.Controls.ContextMenuEventArgs e)
        {
            // 行を選んでいないとき、実行中は、メニューを出さない
            if (_running || TargetList.SelectedItems.Count == 0)
            {
                e.Handled = true;
            }
        }

        private void RemoveMenuItem_Click(object sender, RoutedEventArgs e)
        {
            RemoveSelected();
        }

        private void TargetList_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Delete && !_running)
            {
                RemoveSelected();
            }
        }

        private void RemoveSelected()
        {
            foreach (string item in TargetList.SelectedItems.Cast<string>().ToList())
            {
                _targets.Remove(item);
            }
            UpdateControlState();
        }

        private void Window_PreviewDragOver(object sender, DragEventArgs e)
        {
            e.Effects = !_running && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        private void Window_PreviewDrop(object sender, DragEventArgs e)
        {
            if (_running || !e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                return;
            }
            AddTargets((string[])e.Data.GetData(DataFormats.FileDrop));
            e.Handled = true;
        }

        // *******************************************************************************
        // フォルダ選択

        /// <summary>フォルダ選択の最初の場所: 対象にしたもの(最初の1つ)がある場所</summary>
        private string FirstTargetFolder()
        {
            return _targets.Count == 0 ? null : ZipService.ParentOf(_targets[0]);
        }

        /// <summary>入力欄に実在するフォルダがあればそこ、なければ対象の場所</summary>
        private string FolderOrDefault(string typed)
        {
            return !string.IsNullOrWhiteSpace(typed) && Directory.Exists(typed.Trim()) ? typed.Trim() : FirstTargetFolder();
        }

        private void CompressBrowseButton_Click(object sender, RoutedEventArgs e)
        {
            string folder = FolderPicker.Pick("zipを作るフォルダを選んでください", FolderOrDefault(CompressFolderBox.Text));
            if (folder != null)
            {
                CompressFolderBox.Text = folder;
                CompressCustomRadio.IsChecked = true;
            }
        }

        private void ExtractBrowseButton_Click(object sender, RoutedEventArgs e)
        {
            string folder = FolderPicker.Pick("解凍先のフォルダを選んでください", FolderOrDefault(ExtractFolderBox.Text));
            if (folder != null)
            {
                ExtractFolderBox.Text = folder;
                ExtractCustomRadio.IsChecked = true;
            }
        }

        // *******************************************************************************
        // 右クリックメニューの登録(チェックを変えたらすぐ反映する)

        private void DarkModeCheck_Changed(object sender, RoutedEventArgs e)
        {
            StandardTemplate.Wpf.WpfDarkTheme.SetDark(DarkModeCheck.IsChecked == true);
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
                    ShowStatus("右クリックメニューに追加しました(Windows 11では「その他のオプションを確認」の中です)。");
                }
                else
                {
                    ContextMenuRegistrar.Unregister();
                    ShowStatus("右クリックメニューから外しました。");
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException || ex is System.Security.SecurityException || ex is IOException)
            {
                ShowStatus("右クリックメニューを変更できませんでした: " + ex.Message);
            }
        }

        // *******************************************************************************
        // 実行

        private void CompressButton_Click(object sender, RoutedEventArgs e)
        {
            CompressTargets(null);
        }

        /// <param name="bundleOverride">null なら画面の「まとめる/個別」の選択どおり。true・false なら、それに関わらず、まとめる・個別にする(右クリックの専用メニュー)</param>
        private async void CompressTargets(bool? bundleOverride)
        {
            List<string> items = _targets.Where(p => Directory.Exists(p) || File.Exists(p)).ToList();
            if (items.Count == 0)
            {
                ShowStatus("圧縮する対象がありません。");
                return;
            }
            AppSettings s = CollectSettings();
            string outDir = null;
            if (s.CompressToCustomFolder)
            {
                outDir = s.CompressFolder;
                if (outDir.Length == 0)
                {
                    ShowStatus("zipを作る場所(指定)が空です。");
                    return;
                }
            }
            // 右クリックの「まとめて1ファイルに圧縮」は1つだけの選択なら個別と同じ。設定画面は選んだとおりにする
            bool bundle = bundleOverride.HasValue ? (bundleOverride.Value && items.Count > 1) : s.Bundle;
            string bundleName = BundleNameBox.Text;
            await RunAsync((svc, ct) => svc.Compress(items, bundle, bundleName, outDir, s.Level, ct), "圧縮");
        }

        private void ExtractButton_Click(object sender, RoutedEventArgs e)
        {
            ExtractTargets(false);
        }

        /// <param name="here">true なら、解凍先の設定に関わらず、各zip・rarと同じ場所へ解凍する(右クリックの「ここに解凍」)</param>
        private async void ExtractTargets(bool here)
        {
            List<string> zips = _targets.Where(IsZip).ToList();
            if (zips.Count == 0)
            {
                ShowStatus("解凍するzip・rarがありません。");
                return;
            }
            AppSettings s = CollectSettings();
            string outDir = null;
            if (s.ExtractToCustomFolder && !here)
            {
                outDir = s.ExtractFolder;
                if (outDir.Length == 0)
                {
                    ShowStatus("解凍先(指定)が空です。");
                    return;
                }
            }
            await RunAsync((svc, ct) => svc.Extract(zips, s.ExtractIntoNamedFolder, outDir, ct), "解凍");
        }

        private async Task RunAsync(Func<ZipService, CancellationToken, ZipResult> work, string label)
        {
            SaveSettings();
            LogBox.Clear();
            _cts = new CancellationTokenSource();
            _running = true;
            UpdateControlState();
            WorkProgressBar.Value = 0;
            int jobsDone = 0, jobsTotal = 0;
            ShowStatus("準備中…");

            var service = new ZipService
            {
                // 完了数 / 全体数(複数のフォルダ・zipを処理するとき、いくつ終わったか)
                JobProgress = (done, total) => Dispatcher.BeginInvoke(new Action(() =>
                {
                    jobsDone = done;
                    jobsTotal = total;
                    ShowStatus(done + " / " + total + " 完了");
                })),
                Log = line => Dispatcher.BeginInvoke(new Action(() => AppendLog(line))),
                Progress = (done, total) => Dispatcher.BeginInvoke(new Action(() =>
                    WorkProgressBar.Value = total == 0 ? 0 : 1000.0 * done / total)),
            };

            ZipResult result = null;
            bool cancelled = false;
            try
            {
                CancellationToken token = _cts.Token;
                result = await Task.Run(() => work(service, token));
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
            {
                AppendLog("失敗: " + ex.Message);
                result = new ZipResult { Failed = 1 };
            }
            finally
            {
                _running = false;
                _cts.Dispose();
                _cts = null;
            }

            UpdateControlState();
            if (cancelled)
            {
                ShowStatus(label + "を中止しました(" + jobsDone + " / " + jobsTotal + " 完了)");
                return;
            }

            WorkProgressBar.Value = 1000;
            foreach (string output in result.Outputs)
            {
                AppendLog("→ " + output);
            }
            int total = result.Succeeded + result.Failed;
            ShowStatus(result.Succeeded + " / " + total + " 完了" + (result.Failed > 0 ? "(失敗 " + result.Failed + ")" : ""));

            if (result.Failed == 0 && _verb != null && CloseWhenDoneCheck.IsChecked == true)
            {
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
                timer.Tick += (s2, e2) =>
                {
                    timer.Stop();
                    Close();
                };
                timer.Start();
            }
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            if (_cts != null)
            {
                _cts.Cancel();
            }
        }

        private void AppendLog(string line)
        {
            LogBox.AppendText(line + Environment.NewLine);
            LogBox.ScrollToEnd();
        }

        private void ShowStatus(string text)
        {
            StatusText.Text = text;
        }

        private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (_running)
            {
                MessageBox.Show(this, "処理中です。「中止」してから閉じてください。", Title, MessageBoxButton.OK, MessageBoxImage.Information);
                e.Cancel = true;
                return;
            }
            SaveSettings();
        }
    }
}
