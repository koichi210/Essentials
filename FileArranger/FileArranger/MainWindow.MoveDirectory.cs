using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using StandardTemplate.Wpf;

namespace FileArranger
{
    // フォルダ移動タブ(md)の処理(WinForms版Form1.MoveDirectory.csから移植)
    public partial class MainWindow
    {
        private void md_button_Listup_Click(object sender, RoutedEventArgs e)
        {
            ListupMoveDirectory();
        }

        private void md_button_MoveSubDir_Click(object sender, RoutedEventArgs e)
        {
            MoveSelectedDirectories();
        }

        private void md_listBox_Listup_KeyDown(object sender, KeyEventArgs e)
        {
            HandleListBoxKeyDown(md_listBox_Listup, e, MoveSelectedDirectories);
        }

        // 「最下層から N 番目を表示」の N。数字でなければ null
        private int? GetLevelFromBottom()
        {
            int level;
            if (int.TryParse(md_textBox_LevelFromBottom.Text.Trim(), out level) && level >= 0)
            {
                return level;
            }
            return null;
        }

        // ↑↓キーで N を増減する(0未満にはしない)
        private void md_textBox_LevelFromBottom_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Up && e.Key != Key.Down)
            {
                return;
            }
            int level = GetLevelFromBottom() ?? 0;
            level = Math.Max(0, level + (e.Key == Key.Up ? 1 : -1));
            md_textBox_LevelFromBottom.Text = level.ToString();
            md_textBox_LevelFromBottom.CaretIndex = md_textBox_LevelFromBottom.Text.Length;
            e.Handled = true;
        }

        // N が変わったら、ディスクを読み直さずに、リストアップ済みの一覧から表示だけ作り直す
        private void md_textBox_LevelFromBottom_TextChanged(object sender, TextChangedEventArgs e)
        {
            // XAMLの読み込み中は他の部品がまだ無いので何もしない
            if (!IsInitialized || GetLevelFromBottom() == null)
            {
                return;
            }
            ShowMoveDirectoryList(false);
        }

        private void md_listBox_Listup_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            String firstName = WpfControlUtils.GetSelectedNames(md_listBox_Listup).FirstOrDefault();
            if (firstName != null)
            {
                _util.ExecutePath(Path.Combine(_mdListedDir, firstName));
            }
        }

        private void md_listBox_Listup_SelectedIndexChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateSelectedCountLabel(md_label_TotalNum, md_listBox_Listup.SelectedItems.Count);
        }

        // 削除/移動の前提チェック(格納先フォルダの確保と選択有無)
        private Boolean CanOperateSelectedDirectories()
        {
            return _fio.EnsureDirectory(md_comboBox_TargetDir.Text)
                && HasSelectedItems(md_listBox_Listup.SelectedItems.Count);
        }

        private void md_button_Delete_Click(object sender, RoutedEventArgs e)
        {
            if (!CanOperateSelectedDirectories())
            {
                return;
            }

            // 中身ごと完全に消える(ごみ箱にも入らない)ので、実行前に確認する
            List<String> selectedNames = WpfControlUtils.GetSelectedNames(md_listBox_Listup);
            if (!ConfirmDelete("選択した" + selectedNames.Count + "個のフォルダを中身ごと削除します。ごみ箱には入りません。よろしいですか？"))
            {
                return;
            }

            foreach (String selectedName in selectedNames)
            {
                // 親フォルダ("A")と子フォルダ("A\B")を両方選んだ場合、親を消した時点で子も無くなっているので飛ばす
                String deletePath = Path.Combine(_mdListedDir, selectedName);
                if (!Directory.Exists(deletePath))
                {
                    continue;
                }
                Directory.Delete(deletePath, true);
            }

            // リストを更新(ディスクは読み直さず、消えたフォルダを一覧から外すだけ)
            RemoveGoneFolders(selectedNames);
        }

        // 選択したフォルダ(一覧に表示されているパス)を移動先へ移動する(WinForms版Move_Directory)。
        // 途中の階層は持っていかず、末尾のフォルダ名だけで移動先の直下に置く。
        // 以前あった「トップディレクトリを移動」は、「最下層から N 番目を表示」で上の階層を表示して移動する形に置き換えた
        private void MoveSelectedDirectories()
        {
            if (!CanOperateSelectedDirectories())
            {
                return;
            }

            List<String> selectedNames = WpfControlUtils.GetSelectedNames(md_listBox_Listup);
            for (int i = 0; i < selectedNames.Count; i++)
            {
                String sourcePath = Path.Combine(_mdListedDir, selectedNames[i]);
                String destPath = Path.Combine(md_comboBox_TargetDir.Text, _fio.GetLastPathName(selectedNames[i]));

                // 親フォルダ("A")と子フォルダ("A\B")を両方選んだ場合など、先に移動して存在しないケースをcare
                if (!Directory.Exists(sourcePath))
                {
                    continue;
                }

                // 移動先にすでにフォルダがある場合は重複回避
                _util.AvoidFolderNameConflict(ref destPath, i);

                _fio.MoveDirectory(sourcePath, destPath);
            }

            // リストを更新(ディスクは読み直さず、移動したフォルダを一覧から外すだけ)
            RemoveGoneFolders(selectedNames);
        }

        // 移動・削除のあとの一覧の更新。格納元を全部読み直すと NAS では1フォルダ約8msかかり、
        // 数千フォルダあると1回ごとに何十秒も待たされるので、操作したフォルダ(と、その中のフォルダ)だけを一覧から外す。
        // 移動・削除に失敗してまだ残っているフォルダは外さない
        private void RemoveGoneFolders(IEnumerable<String> operatedNames)
        {
            List<String> goneNames = operatedNames
                .Where(name => !Directory.Exists(Path.Combine(_mdListedDir, name)))
                .ToList();
            _mdFolderNames = _mdFolderNames
                .Where(name => !goneNames.Any(gone => Logic.IsSameOrUnder(name, gone)))
                .ToArray();
            ShowMoveDirectoryList(true);
        }

        private void ListupMoveDirectory(Boolean keepScrollPosition = false)
        {
            // フォルダパスの末尾に'\\'があったら削除
            md_textBox_SourceDir.Text = md_textBox_SourceDir.Text.TrimEnd('\\', '/');
            String sourceDir = md_textBox_SourceDir.Text;
            if (!IsValidFolderPath(sourceDir))
            {
                return;
            }

            // フォルダ直下にファイルが1つでもあるフォルダだけを集める(空のフォルダは出さない。
            // 出すと、サブディレクトリを移動したあとの抜け殻が一覧に残り続けるため)
            _mdFolderNames = GetSortedDisplayNames(DirectoryScanner.GetFoldersWithFiles(sourceDir), sourceDir);
            _mdListedDir = sourceDir;

            ShowMoveDirectoryList(keepScrollPosition);
        }

        // リストアップ済みのフォルダ(_mdFolderNames)を「最下層から N 番目」の階層にして一覧に出す
        private void ShowMoveDirectoryList(Boolean keepScrollPosition)
        {
            ScrollViewer scroller = FindScrollViewer(md_listBox_Listup);
            double scrollBarPos = (keepScrollPosition && scroller != null) ? scroller.VerticalOffset : 0;

            String[] names = Logic.GetNamesAtLevel(_mdFolderNames, GetLevelFromBottom() ?? 0);
            WpfControlUtils.SetListItems(md_listBox_Listup, names);
            md_label_TotalNum.Tag = names.Length;
            UpdateSelectedCountLabel(md_label_TotalNum, 0);

            // スクロール位置を戻す(WinForms版のTopIndex相当)
            if (scroller != null)
            {
                md_listBox_Listup.UpdateLayout();
                scroller.ScrollToVerticalOffset(scrollBarPos);
            }
        }

        // ListBox内部のScrollViewerを探す(テンプレート適用前はnull)
        private static ScrollViewer FindScrollViewer(DependencyObject parent)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(parent, i);
                ScrollViewer viewer = child as ScrollViewer ?? FindScrollViewer(child);
                if (viewer != null)
                {
                    return viewer;
                }
            }
            return null;
        }

        public void UpdateMoveDestDirComboBox()
        {
            WpfControlUtils.SetComboBoxFromArray(pf_comboBox_MoveDestDirName, ReferenceCandidateFolders, pf_textBox_ReferenceFile.Text);
        }
    }
}
