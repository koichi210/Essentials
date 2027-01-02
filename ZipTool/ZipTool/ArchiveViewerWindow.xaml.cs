using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Forms = System.Windows.Forms;

namespace ZipTool
{
    /// <summary>一覧の1行(アーカイブの中の項目)</summary>
    internal sealed class ViewerRow
    {
        public ArchiveItem Item { get; set; }
        public ImageSource Icon { get; set; }
        public string DisplayName { get; set; }
        public string SizeText { get; set; }
        public string PackedText { get; set; }
        public string DateText { get; set; }
        public string TypeText { get; set; }
    }

    /// <summary>zip・rar の中身を、エクスプローラのように見る画面</summary>
    public partial class ArchiveViewerWindow : Window
    {
        private readonly string _archivePath;
        private readonly bool _readOnly; // rar は読み取り専用
        private readonly string _userDataFolder = StandardTemplate.UserDataLocation.GetUserDataFolder("ZipTool");
        private string SettingsPath { get { return Path.Combine(_userDataFolder, AppSettings.FileName); } }
        private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "ZipTool", Guid.NewGuid().ToString("N"));
        private ArchiveFile _archive;
        private readonly Dictionary<string, TreeViewItem> _treeNodes = new Dictionary<string, TreeViewItem>(StringComparer.Ordinal);
        private string _currentDir = "";
        private string _sortKey = "名前";
        private bool _sortDescending;
        private bool _busy;
        private bool _loadingSettings = true;
        private CancellationTokenSource _previewCts;

        // WIC(Windows標準の画像読み込み)で表示を試す拡張子。webp・heic などは、PCにコーデックが入っていれば出る
        private static readonly HashSet<string> ImageExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".png", ".jpg", ".jpeg", ".jpe", ".jfif", ".gif", ".bmp", ".dib", ".ico", ".tif", ".tiff", ".webp", ".heic", ".heif", ".avif",
        };

        // 巨大な画像を取り出してまで見せない(rarは1枚だけ取り出すのにも時間がかかるため)
        private const long PreviewMaxBytes = 64L * 1024 * 1024;

        internal ArchiveViewerWindow(string archivePath)
        {
            _archivePath = archivePath;
            _readOnly = string.Equals(Path.GetExtension(archivePath), ".rar", StringComparison.OrdinalIgnoreCase);
            InitializeComponent();
            // ドラッグは「エクスプローラへ取り出す」に使うので、ListViewEx のドラッグ範囲選択は切る(複数選択は Ctrl/Shift+クリック)
            StandardTemplate.Wpf.ListBoxDragSelect.SetEnabled(ItemList, false);
            // 中身を見る画面には設定画面が無いので、タイトルバー左上のメニューで切り替える
            StandardTemplate.Wpf.WpfDarkTheme.AttachSystemMenu(this);
            Title = Path.GetFileName(archivePath) + " - ZipTool(中身を見る)";
            PreviewToggle.IsChecked = AppSettings.Load(SettingsPath).ShowPreview;
            ApplyPreviewVisibility();
            _loadingSettings = false;
            Loaded += (s, e) =>
            {
                LoadArchive("");
                // 開いたときはフォルダツリーにフォーカスを置く(矢印キーですぐ階層をたどれる)
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    TreeViewItem selected = FolderTree.SelectedItem as TreeViewItem;
                    if (selected != null)
                    {
                        selected.Focus();
                    }
                    else
                    {
                        FolderTree.Focus();
                    }
                }), System.Windows.Threading.DispatcherPriority.Input);
            };
        }

        // *******************************************************************************
        // 読み込み・表示

        private void LoadArchive(string showDir)
        {
            try
            {
                DisposeArchive();
                _archive = ArchiveFile.Open(_archivePath);
            }
            catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException
                || ex is NotSupportedException || ex is SharpCompress.Common.SharpCompressException)
            {
                MessageBox.Show(this, "開けませんでした。\n" + FailureText.Describe(ex), "ZipTool", MessageBoxButton.OK, MessageBoxImage.Warning);
                Close();
                return;
            }

            BuildTree();
            SelectDirectory(_treeNodes.ContainsKey(showDir) ? showDir : "");
        }

        private void BuildTree()
        {
            _treeNodes.Clear();
            FolderTree.Items.Clear();

            // 項目のあるフォルダ(明示されていない途中のフォルダも含む)を全部集める
            var dirs = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (ArchiveItem item in _archive.Items)
            {
                string dir = item.IsDirectory ? item.Path : item.ParentPath;
                while (dir.Length > 0 && dirs.Add(dir))
                {
                    int slash = dir.LastIndexOf('/');
                    dir = slash < 0 ? "" : dir.Substring(0, slash);
                }
            }

            var root = new TreeViewItem { Header = TreeHeader(ShellIcons.ForExistingFile(_archivePath), Path.GetFileName(_archivePath)), Tag = "", IsExpanded = true };
            _treeNodes[""] = root;
            FolderTree.Items.Add(root);
            foreach (string dir in dirs) // 親が先に並ぶ順(文字列順)なので、親ノードは必ず作成済み
            {
                int slash = dir.LastIndexOf('/');
                string parent = slash < 0 ? "" : dir.Substring(0, slash);
                string name = slash < 0 ? dir : dir.Substring(slash + 1);
                var node = new TreeViewItem { Header = TreeHeader(ShellIcons.Folder(), name), Tag = dir };
                _treeNodes[dir] = node;
                TreeViewItem parentNode;
                (_treeNodes.TryGetValue(parent, out parentNode) ? parentNode : root).Items.Add(node);
            }
        }

        private static StackPanel TreeHeader(ImageSource icon, string text)
        {
            var panel = new StackPanel { Orientation = Orientation.Horizontal };
            panel.Children.Add(new Image { Source = icon, Width = 16, Height = 16, Margin = new Thickness(0, 0, 4, 0) });
            panel.Children.Add(new TextBlock { Text = text });
            return panel;
        }

        private void SelectDirectory(string dir)
        {
            TreeViewItem node;
            if (!_treeNodes.TryGetValue(dir, out node))
            {
                node = _treeNodes[""];
                dir = "";
            }
            // 親を開いて、選ぶ
            string p = dir;
            while (p.Length > 0)
            {
                int slash = p.LastIndexOf('/');
                p = slash < 0 ? "" : p.Substring(0, slash);
                TreeViewItem ancestor;
                if (_treeNodes.TryGetValue(p, out ancestor))
                {
                    ancestor.IsExpanded = true;
                }
            }
            if (node.IsSelected)
            {
                ShowDirectory(dir); // 選び直しでは SelectedItemChanged が来ないので、ここで更新する
            }
            else
            {
                node.IsSelected = true;
            }
            node.BringIntoView();
        }

        private void FolderTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
        {
            TreeViewItem node = FolderTree.SelectedItem as TreeViewItem;
            if (node != null)
            {
                ShowDirectory((string)node.Tag);
            }
        }

        private void ShowDirectory(string dir)
        {
            _currentDir = dir;
            PathBox.Text = _archivePath + ":/" + dir; // zipのフルパス + 中のフォルダ
            UpButton.IsEnabled = dir.Length > 0;

            var rows = new List<ViewerRow>();
            var seenDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (ArchiveItem item in _archive.Items)
            {
                if (item.ParentPath != dir || item.IsDirectory && !seenDirs.Add(item.Path))
                {
                    continue;
                }
                rows.Add(MakeRow(item));
            }
            // 項目として書かれていない途中のフォルダ(ファイルだけが入っているzip)も、フォルダとして出す
            foreach (string childDir in _treeNodes.Keys.Where(k => k.Length > 0 && ParentOfPath(k) == dir))
            {
                if (seenDirs.Add(childDir))
                {
                    rows.Add(MakeRow(new ArchiveItem { Path = childDir, IsDirectory = true }));
                }
            }

            ItemList.ItemsSource = Sort(rows);
            UpdatePreview();
            long files = rows.Count(r => !r.Item.IsDirectory);
            StatusText.Text = rows.Count + " 個の項目(ファイル " + files + ")" + (_readOnly ? "  ※rarは読み取り専用(名前変更・削除はできません)" : "");
            UpdateButtons();
        }

        private static string ParentOfPath(string path)
        {
            int slash = path.LastIndexOf('/');
            return slash < 0 ? "" : path.Substring(0, slash);
        }

        private static ViewerRow MakeRow(ArchiveItem item)
        {
            return new ViewerRow
            {
                Item = item,
                Icon = item.IsDirectory ? ShellIcons.Folder() : ShellIcons.ForFileName(item.Name),
                DisplayName = item.Name,
                SizeText = item.IsDirectory ? "" : FormatSize(item.Size),
                PackedText = item.IsDirectory ? "" : FormatSize(item.CompressedSize),
                DateText = item.LastWriteTime.HasValue ? item.LastWriteTime.Value.ToString("yyyy/MM/dd HH:mm") : "",
                TypeText = item.IsDirectory ? "フォルダ" : (Path.GetExtension(item.Name).TrimStart('.').ToUpperInvariant() + " ファイル").Trim(),
            };
        }

        internal static string FormatSize(long bytes)
        {
            if (bytes < 1024)
            {
                return bytes + " B";
            }
            double kb = bytes / 1024.0;
            if (kb < 1024)
            {
                return kb.ToString("0.#") + " KB";
            }
            double mb = kb / 1024.0;
            return mb < 1024 ? mb.ToString("0.#") + " MB" : (mb / 1024.0).ToString("0.##") + " GB";
        }

        // *******************************************************************************
        // 並べ替え(フォルダは常に先頭)

        private List<ViewerRow> Sort(IEnumerable<ViewerRow> rows)
        {
            Func<ViewerRow, object> key;
            switch (_sortKey)
            {
                case "サイズ": key = r => r.Item.Size; break;
                case "圧縮後": key = r => r.Item.CompressedSize; break;
                case "更新日時": key = r => r.Item.LastWriteTime ?? DateTime.MinValue; break;
                case "種類": key = r => r.TypeText; break;
                default: key = r => r.Item.Name; break;
            }
            IOrderedEnumerable<ViewerRow> ordered = rows.OrderBy(r => r.Item.IsDirectory ? 0 : 1);
            ordered = _sortDescending
                ? ordered.ThenByDescending(key, Comparer<object>.Create(CompareKeys))
                : ordered.ThenBy(key, Comparer<object>.Create(CompareKeys));
            return ordered.ToList();
        }

        private static int CompareKeys(object a, object b)
        {
            if (a is string && b is string)
            {
                return string.Compare((string)a, (string)b, StringComparison.CurrentCultureIgnoreCase);
            }
            return Comparer<object>.Default.Compare(a, b);
        }

        private void ItemList_HeaderClick(object sender, RoutedEventArgs e)
        {
            GridViewColumnHeader header = e.OriginalSource as GridViewColumnHeader;
            if (header == null || header.Role == GridViewColumnHeaderRole.Padding)
            {
                return;
            }
            string key = header.Content as string ?? "名前";
            _sortDescending = key == _sortKey && !_sortDescending;
            _sortKey = key;
            ItemList.ItemsSource = Sort(ItemList.Items.Cast<ViewerRow>());
        }

        // *******************************************************************************
        // 操作の有効・無効

        private List<ViewerRow> Selected()
        {
            return ItemList.SelectedItems.Cast<ViewerRow>().ToList();
        }

        private void ItemList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateButtons();
            UpdatePreview();
        }

        private void UpdateButtons()
        {
            List<ViewerRow> sel = Selected();
            bool any = sel.Count > 0 && !_busy;
            OpenButton.IsEnabled = any && sel.Any(r => !r.Item.IsDirectory);
            ExtractButton.IsEnabled = any;
            ExtractAllButton.IsEnabled = !_busy;
            RenameButton.IsEnabled = any && !_readOnly && sel.Count == 1;
            DeleteButton.IsEnabled = any && !_readOnly;
            UpButton.IsEnabled = !_busy && _currentDir.Length > 0;
        }

        private void ItemContextMenu_Opened(object sender, RoutedEventArgs e)
        {
            RenameMenuItem.IsEnabled = RenameButton.IsEnabled;
            DeleteMenuItem.IsEnabled = DeleteButton.IsEnabled;
        }

        // *******************************************************************************
        // 移動・開く

        private void UpButton_Click(object sender, RoutedEventArgs e)
        {
            GoUp();
        }

        private void GoUp()
        {
            if (_currentDir.Length > 0)
            {
                SelectDirectory(ParentOfPath(_currentDir));
            }
        }

        private void ItemList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            // 行の上でのダブルクリックだけ(ヘッダや空き地では何もしない)
            DependencyObject source = e.OriginalSource as DependencyObject;
            while (source != null && !(source is ListViewItem))
            {
                source = System.Windows.Media.VisualTreeHelper.GetParent(source);
            }
            if (source != null)
            {
                OpenSelected();
            }
        }

        // 項目のない空白をクリックしても、WPF は何もフォーカスしない。クリックした領域(ツリー・一覧・プレビュー)にフォーカスを移す。
        // 項目の上のクリックは項目側で処理済み(Handled)なので、ここへは来ない
        private void ItemList_MouseDown(object sender, MouseButtonEventArgs e)
        {
            var item = ItemList.SelectedItem == null ? null : ItemList.ItemContainerGenerator.ContainerFromItem(ItemList.SelectedItem) as UIElement;
            (item ?? ItemList).Focus();
        }

        private void FolderTree_MouseDown(object sender, MouseButtonEventArgs e)
        {
            FocusSelectedNodeOrTree();
        }

        private void PreviewPanel_MouseDown(object sender, MouseButtonEventArgs e)
        {
            PreviewPanel.Focus();
        }

        /// <summary>選んでいるフォルダがあればそこへ(矢印キーがその位置から動く)、なければツリー自身へフォーカスを置く</summary>
        private void FocusSelectedNodeOrTree()
        {
            TreeViewItem node = FolderTree.SelectedItem as TreeViewItem;
            (node != null ? (UIElement)node : FolderTree).Focus();
        }

        private void ItemList_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                OpenSelected();
            }
            else if (e.Key == Key.Back)
            {
                GoUp();
            }
            else if (e.Key == Key.F2 && RenameButton.IsEnabled)
            {
                RenameButton_Click(sender, e);
            }
            else if (e.Key == Key.Delete && DeleteButton.IsEnabled)
            {
                DeleteButton_Click(sender, e);
            }
            else
            {
                return;
            }
            e.Handled = true;
        }

        private void OpenButton_Click(object sender, RoutedEventArgs e)
        {
            OpenSelected();
        }

        private async void OpenSelected()
        {
            List<ViewerRow> sel = Selected();
            if (sel.Count == 0 || _busy)
            {
                return;
            }
            ViewerRow first = sel[0];
            if (first.Item.IsDirectory)
            {
                SelectDirectory(first.Item.Path);
                return;
            }

            // 一時フォルダへ取り出して、関連付けられたアプリで開く(閉じるときに一時フォルダを消す)
            SetBusy(true, "「" + first.Item.Name + "」を取り出しています…");
            try
            {
                string tempDir = Path.Combine(_tempRoot, Guid.NewGuid().ToString("N"));
                ArchiveFile archive = _archive;
                ArchiveItem item = first.Item;
                string extracted = await Task.Run(() => new ZipService().ExtractItem(archive, item, tempDir, CancellationToken.None));
                if (extracted != null)
                {
                    Process.Start(new ProcessStartInfo(extracted) { UseShellExecute = true });
                    StatusText.Text = "開きました: " + first.Item.Name;
                }
            }
            catch (Exception ex) when (IsExpected(ex))
            {
                MessageBox.Show(this, "開けませんでした。\n" + FailureText.Describe(ex), "ZipTool", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                SetBusy(false, null);
            }
        }

        // *******************************************************************************
        // 取り出し

        private async void ExtractButton_Click(object sender, RoutedEventArgs e)
        {
            List<ViewerRow> sel = Selected();
            if (sel.Count == 0 || _busy)
            {
                return;
            }
            string dest = FolderPicker.Pick("取り出し先のフォルダを選んでください", Path.GetDirectoryName(_archivePath));
            if (dest == null)
            {
                return;
            }

            SetBusy(true, "取り出しています…");
            try
            {
                var logs = new List<string>();
                List<ViewerRow> rows = sel;
                int written = await Task.Run(() => ExtractRows(rows, dest, logs.Add));
                StatusText.Text = "取り出しました: ファイル " + written + " 個 → " + dest;
                if (logs.Count > 0)
                {
                    MessageBox.Show(this, string.Join("\n", logs), "ZipTool", MessageBoxButton.OK, MessageBoxImage.Information);
                }
            }
            catch (Exception ex) when (IsExpected(ex))
            {
                MessageBox.Show(this, "取り出せませんでした。\n" + FailureText.Describe(ex), "ZipTool", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                SetBusy(false, null);
            }
        }

        /// <summary>選んだ項目(フォルダなら中身も)を、いま見ているフォルダからの相対位置のまま dest へ書き出す。書き出したファイル数を返す</summary>
        private int ExtractRows(List<ViewerRow> rows, string dest, Action<string> log)
        {
            string prefix = _currentDir.Length == 0 ? "" : _currentDir + "/";
            List<string> roots = rows.Select(r => r.Item.Path).ToList();
            ArchiveFile archive = _archive;
            List<ArchiveItem> targets = archive.Items
                .Where(i => roots.Any(r => i.Path == r || i.Path.StartsWith(r + "/", StringComparison.Ordinal)))
                .ToList();
            var service = new ZipService { Log = log };
            int count = 0;
            foreach (ArchiveItem item in targets)
            {
                string relative = item.Path.StartsWith(prefix, StringComparison.Ordinal) ? item.Path.Substring(prefix.Length) : item.Path;
                var shifted = new ArchiveItem
                {
                    Path = relative, IsDirectory = item.IsDirectory, Size = item.Size,
                    CompressedSize = item.CompressedSize, LastWriteTime = item.LastWriteTime, Tag = item.Tag,
                };
                if (service.ExtractItem(archive, shifted, dest, CancellationToken.None) != null && !item.IsDirectory)
                {
                    count++;
                }
            }
            return count;
        }

        // *******************************************************************************
        // ドラッグで取り出す(一覧の項目をエクスプローラへドロップ)

        private Point _dragStart;
        private List<ViewerRow> _dragRows; // 押した瞬間の選択(押すと選択が1つに変わるので、複数選択ごと運べるように控えておく)
        private bool _dragging;

        private static ListViewItem RowAt(DependencyObject source)
        {
            while (source != null && !(source is ListViewItem))
            {
                source = source is Visual || source is System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source);
            }
            return source as ListViewItem;
        }

        private void ItemList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _dragRows = null;
            ListViewItem row = RowAt(e.OriginalSource as DependencyObject);
            if (row == null || _busy)
            {
                return;
            }
            _dragStart = e.GetPosition(null);
            ViewerRow pressed = row.DataContext as ViewerRow;
            bool ctrlOrShift = (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0;
            List<ViewerRow> sel = Selected();
            _dragRows = !ctrlOrShift && sel.Contains(pressed) ? sel : new List<ViewerRow> { pressed };
        }

        private void ItemList_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed || _dragRows == null || _dragging || _busy)
            {
                return;
            }
            Point now = e.GetPosition(null);
            if (Math.Abs(now.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(now.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance)
            {
                return;
            }
            List<ViewerRow> rows = _dragRows;
            _dragRows = null;
            StartDragOut(rows);
        }

        private void StartDragOut(List<ViewerRow> rows)
        {
            // ドロップ先が決まる前に実物が要るので、一時フォルダへ先に取り出してから、そのファイルを運ぶ
            string tempDir = Path.Combine(_tempRoot, "drag-" + Guid.NewGuid().ToString("N"));
            var logs = new List<string>();
            _dragging = true;
            try
            {
                SetBusy(true, "ドラッグ用に取り出しています…");
                Directory.CreateDirectory(tempDir);
                ExtractRows(rows, tempDir, logs.Add);
                string[] paths = rows
                    .Select(r => Path.Combine(tempDir, r.Item.Name))
                    .Where(p => File.Exists(p) || Directory.Exists(p))
                    .ToArray();
                if (paths.Length == 0)
                {
                    return;
                }
                SetBusy(false, "ドロップ先のフォルダへ離してください");
                var data = new DataObject(DataFormats.FileDrop, paths);
                DragDropEffects effect = DragDrop.DoDragDrop(ItemList, data, DragDropEffects.Copy);
                StatusText.Text = effect == DragDropEffects.None ? "ドラッグをやめました" : "取り出しました: " + paths.Length + " 個";
            }
            catch (Exception ex) when (IsExpected(ex))
            {
                MessageBox.Show(this, "取り出せませんでした。\n" + FailureText.Describe(ex), "ZipTool", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                _dragging = false;
                if (_busy)
                {
                    SetBusy(false, null);
                }
            }
        }

        private async void ExtractAllButton_Click(object sender, RoutedEventArgs e)
        {
            if (_busy)
            {
                return;
            }
            string dest = FolderPicker.Pick("解凍先のフォルダを選んでください", Path.GetDirectoryName(_archivePath));
            if (dest == null)
            {
                return;
            }
            SetBusy(true, "解凍しています…");
            try
            {
                string path = _archivePath;
                var logs = new List<string>();
                ZipResult result = await Task.Run(() =>
                    new ZipService { Log = logs.Add }.Extract(new[] { path }, true, dest, CancellationToken.None));
                StatusText.Text = result.Failed == 0 ? "解凍しました → " + string.Join(", ", result.Outputs) : "解凍に失敗しました。";
                if (logs.Count > 0)
                {
                    MessageBox.Show(this, string.Join("\n", logs), "ZipTool", MessageBoxButton.OK, MessageBoxImage.Information);
                }
            }
            finally
            {
                SetBusy(false, null);
            }
        }

        // *******************************************************************************
        // 名前変更・削除(zipだけ)

        private void RenameButton_Click(object sender, RoutedEventArgs e)
        {
            List<ViewerRow> sel = Selected();
            if (_readOnly || sel.Count != 1 || _busy)
            {
                return;
            }
            ArchiveItem item = sel[0].Item;
            string newName = InputDialog.Ask(this, "名前を変更", "新しい名前:", item.Name);
            if (newName == null || newName == item.Name)
            {
                return;
            }
            EditArchive(() => ZipEditor.Rename(_archivePath, item.Path, newName), _currentDir, "名前を変更しました: " + item.Name + " → " + newName);
        }

        private void DeleteButton_Click(object sender, RoutedEventArgs e)
        {
            List<ViewerRow> sel = Selected();
            if (_readOnly || sel.Count == 0 || _busy)
            {
                return;
            }
            string what = sel.Count == 1 ? "「" + sel[0].Item.Name + "」" : sel.Count + " 個の項目";
            MessageBoxResult answer = MessageBox.Show(this,
                what + "を、zipの中から削除します(フォルダなら中身も)。\nzipファイル自体が書き換わり、元に戻せません。よろしいですか?",
                "ZipTool", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (answer != MessageBoxResult.Yes)
            {
                return;
            }
            List<string> paths = sel.Select(r => r.Item.Path).ToList();
            EditArchive(() => ZipEditor.Delete(_archivePath, paths), _currentDir, what + "を削除しました。");
        }

        /// <summary>zip を書き換える。書き換え中は開いたままにせず、終わったら開き直して同じフォルダを表示する</summary>
        private void EditArchive(Action edit, string showDir, string doneText)
        {
            DisposeArchive();
            try
            {
                edit();
                LoadArchive(showDir);
                StatusText.Text = doneText;
            }
            catch (Exception ex) when (IsExpected(ex) || ex is InvalidOperationException)
            {
                MessageBox.Show(this, "変更できませんでした(zipは元のままです)。\n" + FailureText.Describe(ex), "ZipTool", MessageBoxButton.OK, MessageBoxImage.Warning);
                LoadArchive(showDir);
            }
        }

        // *******************************************************************************
        // 設定画面(右クリックメニューへの追加などは、ここから)

        private MainWindow _settingsWindow;

        private void SettingsButton_Click(object sender, RoutedEventArgs e)
        {
            if (_settingsWindow != null)
            {
                _settingsWindow.Activate(); // もう開いていれば、前に出すだけ
                return;
            }
            _settingsWindow = new MainWindow(null, new string[0]);
            _settingsWindow.Closed += (s, args) => _settingsWindow = null;
            _settingsWindow.Show();
        }

        // *******************************************************************************
        // サムネイル(プレビュー)

        private bool PreviewOn
        {
            get { return PreviewToggle.IsChecked == true; }
        }

        private void PreviewToggle_Changed(object sender, RoutedEventArgs e)
        {
            ApplyPreviewVisibility();
            if (_loadingSettings)
            {
                return;
            }
            try
            {
                AppSettings settings = AppSettings.Load(SettingsPath);
                settings.ShowPreview = PreviewOn;
                settings.Save(SettingsPath);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                StatusText.Text = "サムネ表示の設定を保存できませんでした: " + FailureText.Describe(ex);
            }
            UpdatePreview();
        }

        private void ApplyPreviewVisibility()
        {
            Visibility v = PreviewOn ? Visibility.Visible : Visibility.Collapsed;
            PreviewSplitter.Visibility = v;
            PreviewPanel.Visibility = v;
            PreviewSplitterColumn.Width = PreviewOn ? GridLength.Auto : new GridLength(0);
            PreviewColumn.Width = PreviewOn ? new GridLength(280) : new GridLength(0);
            PreviewColumn.MinWidth = PreviewOn ? 120 : 0;
        }

        private void ShowPreviewMessage(string message, ImageSource icon, string info)
        {
            PreviewImage.Source = icon;
            PreviewMessage.Text = message;
            PreviewMessage.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
            PreviewInfo.Text = info ?? "";
        }

        private async void UpdatePreview()
        {
            if (_previewCts != null)
            {
                _previewCts.Cancel(); // 前の読み込みは捨てる(選択が素早く変わっても、最後に選んだものだけを出す)
                _previewCts = null;
            }
            if (!PreviewOn || _archive == null)
            {
                return;
            }

            List<ViewerRow> sel = Selected();
            if (sel.Count == 0)
            {
                ShowPreviewMessage("ファイルを選ぶと、ここに\nサムネイルが出ます", null, "");
                return;
            }
            if (sel.Count > 1)
            {
                ShowPreviewMessage(sel.Count + " 個の項目を選んでいます", null, "");
                return;
            }

            ArchiveItem item = sel[0].Item;
            if (item.IsDirectory)
            {
                ShowPreviewMessage("", null, item.Name + "\nフォルダ");
                return;
            }

            string sizeText = FormatSize(item.Size);
            if (!ImageExtensions.Contains(Path.GetExtension(item.Name)))
            {
                ShowPreviewMessage("サムネイルを出せない\n種類のファイルです", null, item.Name + "\n" + sizeText);
                return;
            }
            if (item.Size > PreviewMaxBytes)
            {
                ShowPreviewMessage("大きすぎるため、\nサムネイルは出しません", null, item.Name + "\n" + sizeText);
                return;
            }

            var cts = new CancellationTokenSource();
            _previewCts = cts;
            ShowPreviewMessage("読み込んでいます…", null, "");
            ArchiveFile archive = _archive;
            try
            {
                BitmapSource bitmap = await Task.Run(() => LoadThumbnail(archive, item, cts.Token));
                if (cts.IsCancellationRequested)
                {
                    return;
                }
                PreviewMessage.Visibility = Visibility.Collapsed;
                PreviewImage.Source = bitmap;
                PreviewInfo.Text = item.Name + "\n" + bitmap.PixelWidth + "×" + bitmap.PixelHeight + "(原寸 " +
                    OriginalSizeText + ")  " + sizeText;
            }
            catch (Exception ex) when (ex is NotSupportedException || ex is InvalidOperationException || ex is IOException
                || ex is ObjectDisposedException || ex is FileFormatException || ex is ArgumentException
                || ex is System.Runtime.InteropServices.COMException || ex is SharpCompress.Common.SharpCompressException)
            {
                if (!cts.IsCancellationRequested)
                {
                    ShowPreviewMessage("この画像は表示できません", null, item.Name + "\n" + sizeText);
                }
            }
        }

        // 直近に読んだ画像の原寸(表示は縮小して読むので、元の大きさは別に持つ)
        private string OriginalSizeText = "";

        /// <summary>アーカイブから画像1枚を取り出して、表示用に縮めて読む(背景スレッドで呼ぶ)</summary>
        private BitmapSource LoadThumbnail(ArchiveFile archive, ArchiveItem item, CancellationToken ct)
        {
            byte[] data;
            lock (archive) // 同じアーカイブを同時に読まない(ZipArchive は複数スレッドから読めない)
            {
                ct.ThrowIfCancellationRequested();
                using (Stream src = archive.OpenItem(item))
                using (var ms = new MemoryStream())
                {
                    src.CopyTo(ms);
                    data = ms.ToArray();
                }
            }
            ct.ThrowIfCancellationRequested();

            // 原寸の大きさを先に調べる(デコードはしない)
            int width, height;
            using (var probe = new MemoryStream(data))
            {
                BitmapFrame frame = BitmapDecoder.Create(probe, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
                width = frame.PixelWidth;
                height = frame.PixelHeight;
            }
            Dispatcher.BeginInvoke(new Action(() => OriginalSizeText = width + "×" + height));

            // 大きい画像は、表示に要る分だけに縮めて読む(メモリと時間を節約)
            var image = new BitmapImage();
            using (var ms = new MemoryStream(data))
            {
                image.BeginInit();
                image.StreamSource = ms;
                image.CacheOption = BitmapCacheOption.OnLoad;
                if (width >= height && width > 640)
                {
                    image.DecodePixelWidth = 640;
                }
                else if (height > width && height > 640)
                {
                    image.DecodePixelHeight = 640;
                }
                image.EndInit();
            }
            image.Freeze();
            return image;
        }

        // *******************************************************************************
        // 共通

        /// <summary>背景でプレビューが読んでいる最中は待ってから閉じる</summary>
        private void DisposeArchive()
        {
            if (_previewCts != null)
            {
                _previewCts.Cancel();
            }
            if (_archive != null)
            {
                lock (_archive)
                {
                    _archive.Dispose();
                }
                _archive = null;
            }
        }

        private static bool IsExpected(Exception ex)
        {
            return ex is IOException || ex is UnauthorizedAccessException || ex is InvalidDataException
                || ex is NotSupportedException || ex is System.ComponentModel.Win32Exception
                || ex is SharpCompress.Common.SharpCompressException;
        }

        private void SetBusy(bool busy, string status)
        {
            _busy = busy;
            Cursor = busy ? Cursors.Wait : null;
            if (status != null)
            {
                StatusText.Text = status;
            }
            UpdateButtons();
        }

        private void Window_Closed(object sender, EventArgs e)
        {
            if (_previewCts != null)
            {
                _previewCts.Cancel();
            }
            DisposeArchive();
            try
            {
                if (Directory.Exists(_tempRoot))
                {
                    Directory.Delete(_tempRoot, true); // 開いたままのファイルは消せないが、その分は次の掃除に任せる
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>1行だけ入力してもらう小さな画面</summary>
    internal static class InputDialog
    {
        public static string Ask(Window owner, string title, string label, string initial)
        {
            var box = new TextBox { Text = initial, Margin = new Thickness(0, 4, 0, 10), MinWidth = 320 };
            var ok = new Button { Content = "OK", IsDefault = true, Padding = new Thickness(18, 2, 18, 2) };
            var cancel = new Button { Content = "キャンセル", IsCancel = true, Padding = new Thickness(12, 2, 12, 2), Margin = new Thickness(8, 0, 0, 0) };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);
            var panel = new StackPanel { Margin = new Thickness(14) };
            panel.Children.Add(new TextBlock { Text = label });
            panel.Children.Add(box);
            panel.Children.Add(buttons);
            var window = new Window
            {
                Title = title, Content = panel, Owner = owner, SizeToContent = SizeToContent.WidthAndHeight,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
            };
            ok.Click += (s, e) => window.DialogResult = true;
            window.Loaded += (s, e) =>
            {
                box.Focus();
                // 拡張子の前までを選んでおく(拡張子を残したまま名前だけ直すことが多いので)
                int dot = initial.LastIndexOf('.');
                box.Select(0, dot > 0 ? dot : initial.Length);
            };
            return window.ShowDialog() == true ? box.Text : null;
        }
    }
}
