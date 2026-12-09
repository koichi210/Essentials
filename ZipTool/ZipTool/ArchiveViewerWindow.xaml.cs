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
        private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "ZipTool", Guid.NewGuid().ToString("N"));
        private ArchiveFile _archive;
        private readonly Dictionary<string, TreeViewItem> _treeNodes = new Dictionary<string, TreeViewItem>(StringComparer.Ordinal);
        private string _currentDir = "";
        private string _sortKey = "名前";
        private bool _sortDescending;
        private bool _busy;

        internal ArchiveViewerWindow(string archivePath)
        {
            _archivePath = archivePath;
            _readOnly = string.Equals(Path.GetExtension(archivePath), ".rar", StringComparison.OrdinalIgnoreCase);
            InitializeComponent();
            Title = Path.GetFileName(archivePath) + " - ZipTool(中身を見る)";
            Loaded += (s, e) => LoadArchive("");
        }

        // *******************************************************************************
        // 読み込み・表示

        private void LoadArchive(string showDir)
        {
            try
            {
                if (_archive != null)
                {
                    _archive.Dispose();
                    _archive = null;
                }
                _archive = ArchiveFile.Open(_archivePath);
            }
            catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException
                || ex is NotSupportedException || ex is SharpCompress.Common.SharpCompressException)
            {
                MessageBox.Show(this, "開けませんでした。\n" + ex.Message, "ZipTool", MessageBoxButton.OK, MessageBoxImage.Warning);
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
            PathBox.Text = Path.GetFileName(_archivePath) + ":/" + dir;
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
                MessageBox.Show(this, "開けませんでした。\n" + ex.Message, "ZipTool", MessageBoxButton.OK, MessageBoxImage.Warning);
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
            string dest = PickFolder("取り出し先のフォルダを選んでください");
            if (dest == null)
            {
                return;
            }

            // 選んだ項目(フォルダなら中身も)を、いま見ているフォルダからの相対位置のまま書き出す
            string prefix = _currentDir.Length == 0 ? "" : _currentDir + "/";
            List<string> roots = sel.Select(r => r.Item.Path).ToList();
            List<ArchiveItem> targets = _archive.Items
                .Where(i => roots.Any(r => i.Path == r || i.Path.StartsWith(r + "/", StringComparison.Ordinal)))
                .ToList();
            ArchiveFile archive = _archive;

            SetBusy(true, "取り出しています…");
            try
            {
                var logs = new List<string>();
                int written = await Task.Run(() =>
                {
                    var service = new ZipService { Log = logs.Add };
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
                });
                StatusText.Text = "取り出しました: ファイル " + written + " 個 → " + dest;
                if (logs.Count > 0)
                {
                    MessageBox.Show(this, string.Join("\n", logs), "ZipTool", MessageBoxButton.OK, MessageBoxImage.Information);
                }
            }
            catch (Exception ex) when (IsExpected(ex))
            {
                MessageBox.Show(this, "取り出せませんでした。\n" + ex.Message, "ZipTool", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                SetBusy(false, null);
            }
        }

        private async void ExtractAllButton_Click(object sender, RoutedEventArgs e)
        {
            if (_busy)
            {
                return;
            }
            string dest = PickFolder("解凍先のフォルダを選んでください(この中に、アーカイブ名のフォルダを作って展開します)");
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

        private static string PickFolder(string description)
        {
            using (var dialog = new Forms.FolderBrowserDialog { Description = description, ShowNewFolderButton = true })
            {
                return dialog.ShowDialog() == Forms.DialogResult.OK ? dialog.SelectedPath : null;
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
            if (_archive != null)
            {
                _archive.Dispose();
                _archive = null;
            }
            try
            {
                edit();
                LoadArchive(showDir);
                StatusText.Text = doneText;
            }
            catch (Exception ex) when (IsExpected(ex) || ex is InvalidOperationException)
            {
                MessageBox.Show(this, "変更できませんでした(zipは元のままです)。\n" + ex.Message, "ZipTool", MessageBoxButton.OK, MessageBoxImage.Warning);
                LoadArchive(showDir);
            }
        }

        // *******************************************************************************
        // 共通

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
            if (_archive != null)
            {
                _archive.Dispose();
                _archive = null;
            }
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
