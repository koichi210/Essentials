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

            ApplySettings(AppSettings.Load(SettingsPath));
            AddTargets(paths);

            // 登録済みなのにexeの場所が変わっていたら、新しい場所で登録し直す(右クリックが古い場所を指したままにしない)
            try
            {
                if (ContextMenuRegistrar.NeedsRefresh())
                {
                    ContextMenuRegistrar.Register();
                }
                if (ContextMenuRegistrar.AssociationNeedsRefresh())
                {
                    ContextMenuRegistrar.RegisterAssociation();
                }
                ContextMenuCheck.IsChecked = ContextMenuRegistrar.IsRegistered();
                AssociationCheck.IsChecked = ContextMenuRegistrar.IsAssociationRegistered();
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException || ex is System.Security.SecurityException || ex is IOException)
            {
                ContextMenuCheck.IsChecked = false;
                AssociationCheck.IsChecked = false;
                ShowStatus("右クリックメニューの状態を確認できませんでした: " + ex.Message);
            }

            CompressButton.IsDefault = _verb == "compress";
            ExtractButton.IsDefault = _verb == "extract";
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
            AddFolderButton.IsEnabled = idle;
            AddFileButton.IsEnabled = idle;
            RemoveButton.IsEnabled = idle;
            BundleNamePanel.IsEnabled = BundleRadio.IsChecked == true;
        }

        private void BundleRadio_Changed(object sender, RoutedEventArgs e)
        {
            if (BundleNamePanel != null)
            {
                BundleNamePanel.IsEnabled = BundleRadio.IsChecked == true;
            }
        }

        private void AddFolderButton_Click(object sender, RoutedEventArgs e)
        {
            string folder = FolderPicker.Pick("圧縮するフォルダを選んでください", FirstTargetFolder());
            if (folder != null)
            {
                AddTargets(new[] { folder });
            }
        }

        private void AddFileButton_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = "ファイルを選んでください" };
            if (dialog.ShowDialog(this) == true)
            {
                AddTargets(dialog.FileNames);
            }
        }

        private void RemoveButton_Click(object sender, RoutedEventArgs e)
        {
            RemoveSelected();
        }

        private void TargetList_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Delete)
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

        // zip・rar のダブルクリック(ビューアで開く)の候補登録。既定にする操作は、Windowsの仕様でここからはできない
        private void AssociationCheck_Changed(object sender, RoutedEventArgs e)
        {
            if (_loading)
            {
                return;
            }
            try
            {
                if (AssociationCheck.IsChecked == true)
                {
                    ContextMenuRegistrar.RegisterAssociation();
                    ShowStatus("候補に登録しました。右の「既定のアプリを開く」で、.zip と .rar を ZipTool にしてください。");
                }
                else
                {
                    ContextMenuRegistrar.UnregisterAssociation();
                    ShowStatus("ダブルクリックの候補から外しました。");
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException || ex is System.Security.SecurityException || ex is IOException)
            {
                ShowStatus("登録を変更できませんでした: " + ex.Message);
            }
        }

        private void DefaultAppsButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                ContextMenuRegistrar.OpenDefaultAppsSettings();
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                ShowStatus("設定画面を開けませんでした: " + ex.Message);
            }
        }

        // *******************************************************************************
        // 実行

        private async void CompressButton_Click(object sender, RoutedEventArgs e)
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
            bool bundle = s.Bundle && items.Count > 1;
            string bundleName = BundleNameBox.Text;
            await RunAsync((svc, ct) => svc.Compress(items, bundle, bundleName, outDir, s.Level, ct), "圧縮", "zipを作りました");
        }

        private async void ExtractButton_Click(object sender, RoutedEventArgs e)
        {
            List<string> zips = _targets.Where(IsZip).ToList();
            if (zips.Count == 0)
            {
                ShowStatus("解凍するzip・rarがありません。");
                return;
            }
            AppSettings s = CollectSettings();
            string outDir = null;
            if (s.ExtractToCustomFolder)
            {
                outDir = s.ExtractFolder;
                if (outDir.Length == 0)
                {
                    ShowStatus("解凍先(指定)が空です。");
                    return;
                }
            }
            await RunAsync((svc, ct) => svc.Extract(zips, s.ExtractIntoNamedFolder, outDir, ct), "解凍", "解凍しました");
        }

        private async Task RunAsync(Func<ZipService, CancellationToken, ZipResult> work, string label, string doneText)
        {
            SaveSettings();
            LogBox.Clear();
            _cts = new CancellationTokenSource();
            _running = true;
            UpdateControlState();
            WorkProgressBar.Value = 0;
            ShowStatus(label + "しています…");

            var service = new ZipService
            {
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
                ShowStatus(label + "を中止しました。");
                return;
            }

            WorkProgressBar.Value = 1000;
            foreach (string output in result.Outputs)
            {
                AppendLog("→ " + output);
            }
            string text = doneText + ": " + result.Succeeded + "件" + (result.Failed > 0 ? " / 失敗: " + result.Failed + "件" : "");
            ShowStatus(text);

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
