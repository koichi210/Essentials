using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using StandardTemplate.Wpf;

namespace FileArranger
{
    // フォルダ名変更タブ(rd)の処理(WinForms版Form1.RenameDirectory.csから移植)
    public partial class MainWindow
    {
        private void rd_button_Listup_Target_Click(object sender, RoutedEventArgs e)
        {
            ListupRenameTargetDirectory();
        }

        private void rd_button_Execute_Rename_Click(object sender, RoutedEventArgs e)
        {
            ExecuteRenameFolder();
        }

        private void rd_button_RenameFolderRestore_Click(object sender, RoutedEventArgs e)
        {
            if (!_renameDirMemory.RestoreLastBatch(Utils.RenameDirectory))
            {
                MessageBox.Show("これ以上復元できません");
                return;
            }

            ListupRenameTargetDirectory();
        }

        private void ExecuteRenameFolder()
        {
            List<int> selectedIndices = WpfControlUtils.GetSelectedIndices(rd_listView_Target);
            if (!HasSelectedItems(selectedIndices.Count))
            {
                return;
            }

            for (int i = 0; i < selectedIndices.Count; i++)
            {
                ListViewRow row = (ListViewRow)rd_listView_Target.Items[selectedIndices[i]];

                // 変更後が空(番号が見つからず結合文字も空)なら何もしない。
                // 空のまま進むと、格納元フォルダ自身が変更先になり、重複回避の名前で格納元の外へ移してしまう
                if (String.IsNullOrWhiteSpace(row[_renameDestIdx]))
                {
                    continue;
                }

                String srcName = Path.Combine(_rdListedDir, row[_renameSrcIdx]);
                String destName = Path.Combine(_rdListedDir, row[_renameDestIdx]);

                // 変更後が今と同じ名前なら何もしない
                // (以前は自分自身と重複したとみなして、重複回避の連番付きの名前にリネームしていた)
                if (srcName == destName)
                {
                    continue;
                }

                if (String.Equals(srcName, destName, StringComparison.OrdinalIgnoreCase))
                {
                    // 大文字小文字だけ違う場合も自分自身との重複なので、重複回避せずにその名前へ変える
                    try
                    {
                        Utils.RenameDirectory(srcName, destName);
                        _renameDirMemory.AddRestoreItem(srcName, destName);
                    }
                    catch (Exception)
                    {
                        MessageBox.Show("Move処理に失敗しました。" + Environment.NewLine +
                            "[" + srcName + "]" + Environment.NewLine +
                            "[" + destName + "]" + Environment.NewLine);
                    }
                    continue;
                }

                // フォルダ名の重複回避
                _util.AvoidFolderNameConflict(ref destName, i);
                _fio.MoveDirectory(srcName, destName);
                // MoveDirectoryは失敗してもメッセージを出すだけなので、実際にリネームできたものだけ履歴に残す
                // (失敗分まで残すと「元に戻す」が存在しないフォルダを戻そうとして例外になり、他の分も戻せなくなる)。
                // 移動先は重複回避で存在しない名前にしてあるので、移動後にあればリネームできている
                if (Directory.Exists(destName))
                {
                    _renameDirMemory.AddRestoreItem(srcName, destName);
                }
            }
            _renameDirMemory.CommitBatch();

            // 最後にリネームした項目の位置が見えるようにしておく
            ListupRenameTargetDirectory(selectedIndices[selectedIndices.Count - 1]);
        }

        // scrollToIdx: リストアップ後に表示位置を合わせる項目のインデックス
        private void ListupRenameTargetDirectory(int scrollToIdx = 0)
        {
            String[] folders = ListupInto(rd_listView_Target, rd_label_TotalNum, rd_comboBox_RenameDir.Text,
                Directory.GetDirectories, name => new ListViewRow(name, ""));
            if (folders == null)
            {
                return;
            }
            _rdListedDir = rd_comboBox_RenameDir.Text;

            scrollToIdx = Math.Min(scrollToIdx, folders.Length - 1);
            if (scrollToIdx > 0)
            {
                rd_listView_Target.ScrollIntoView(rd_listView_Target.Items[scrollToIdx]);
            }

            AutoResizeRenameColumns();
        }

        public void UpdateRenameComboBox()
        {
            // いったん絞り込みなしで候補を入れ、入力中の文字をスペースで区切ってOR検索で絞り込む
            // (どれか1語でも含む候補は全部出す。共通部品の絞り込みは入力全体の部分一致なので使わない)
            String query = rd_comboBox_MergeWord.Text;
            WpfControlUtils.SetComboBoxFromArraySubString(
                rd_comboBox_MergeWord,
                ReferenceCandidateFolders,
                rd_textBox_ExistItemDir.Text.Length + 1,
                rd_textBox_SplitWord3.Text,
                String.Empty,
                true);
            WpfControlUtils.SetItemsKeepText(rd_comboBox_MergeWord,
                WpfControlUtils.GetItems(rd_comboBox_MergeWord).Where(item => Logic.MatchesAnyWord(item, query)));
        }

        private void rd_listView_Rename_SelectedIndexChanged(object sender, SelectionChangedEventArgs e)
        {
            // 一旦全行の[変更後]を消してから、選択中の行だけ作り直す
            WpfControlHelper.SetColumnText(rd_listView_Target.Items.Cast<ListViewRow>(), "", _renameDestIdx);
            UpdateRenameDestNames();
        }

        // rd_comboBox_MergeWord/rd_comboBox_AddTitlePostWordのText変更(InitializeControlsで監視している)
        private void rd_comboBox_TextChanged(object sender, EventArgs e)
        {
            UpdateRenameDestNames();
        }

        // 区切り文字・番号前に追加・番号検索の後部/検索長のTextBox(WinForms版はrd_RenameSetting_TextChangedを共用していた)
        private void rd_textBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            UpdateRenameDestNames();
        }

        // 選択数の表示を更新し、選択項目の「変更後」列を作り直す(WinForms版rd_listView_Rename_UpdateListBox)
        private void UpdateRenameDestNames()
        {
            List<ListViewRow> selectedRows = WpfControlHelper.GetSelectedRows(rd_listView_Target);
            UpdateSelectedCountLabel(rd_label_TotalNum, selectedRows.Count);

            // 番号以外の部分は全行共通なので、ループの外で1回だけ組み立てる
            String mergeWord = rd_comboBox_MergeWord.Text;
            String prefix = rd_textBox_AddTitlePreWord.Text;
            String suffix = rd_comboBox_AddTitlePostWord.Text;
            bool autoSearch = rd_checkBox_ManualSearchNumber.IsChecked != true;

            foreach (ListViewRow row in selectedRows)
            {
                // 文字列から番号を取得(自動なら後方の数字の塊、手動なら後部と検索長の指定どおり)
                String srcName = row[_renameSrcIdx];
                String numberText = autoSearch
                    ? Logic.ExtractRearNumberString(srcName)
                    : SearchNumberManually(srcName);

                row[_renameDestIdx] = Logic.BuildRenameDestName(mergeWord, prefix, numberText, suffix);
            }
        }

        // 「後方」「検索長」の指定で番号を探す。見つからなければ空文字
        private String SearchNumberManually(String srcName)
        {
            // 読み取るのは数字だけで負の数にはならないので、-1を「見つからない」の目印にする
            const long notFound = -1;
            long number = _util.GetNumberFromRear(Logic.ChangeWide2Narrow(srcName),
                rd_textBox_SearchTitleLine.Text,
                rd_textBox_SearchTitleLength.Text,
                notFound.ToString());
            return number == notFound ? String.Empty : Logic.ToPaddedNumberString(number);
        }

        // 「番号を手動検索」の切り替え。手動のときだけ後方・検索長を使えるようにする
        private void rd_checkBox_ManualSearchNumber_Changed(object sender, RoutedEventArgs e)
        {
            // XAMLの読み込み中(チェックの反映時)は他の部品がまだ無いので何もしない
            if (!IsInitialized)
            {
                return;
            }
            bool manual = rd_checkBox_ManualSearchNumber.IsChecked == true;
            rd_textBox_SearchTitleLine.IsEnabled = manual;
            rd_textBox_SearchTitleLength.IsEnabled = manual;
            UpdateRenameDestNames();
        }

        // 項目のダブルクリック(WinForms版ListView.DoubleClickは項目上でだけ発生していたため、項目側で受ける)
        private void rd_listView_Rename_DoubleClick(object sender, MouseButtonEventArgs e)
        {
            OpenSelectedRenameDir();
        }

        // ダブルクリックとEnterで共通: チェックボックスの状態に応じて、フォルダかフォルダ内の先頭ファイルを開く
        private void OpenSelectedRenameDir()
        {
            ListViewRow firstRow = WpfControlHelper.GetSelectedRows(rd_listView_Target).FirstOrDefault();
            if (firstRow == null)
            {
                return;
            }

            // 先頭の選択項目を開く
            String openPath = Path.Combine(_rdListedDir, firstRow[_renameSrcIdx]);
            if (!Directory.Exists(openPath))
            {
                return;
            }

            if (rd_checkBox_FileOpen.IsChecked == true)
            {
                // 先頭の1件だけ分かればよいので、サブフォルダ以下を全部列挙せずに最初の1件で打ち切る
                openPath = Directory.EnumerateFiles(openPath, "*", SearchOption.AllDirectories).FirstOrDefault() ?? openPath;
            }
            System.Diagnostics.Process.Start(openPath);
            rd_comboBox_MergeWord.Focus();
        }

        private void ResizeRenameColumnsEvenly()
        {
            // 列(変更前/変更後)はXAMLで定義済み。幅はListViewの幅を等分する
            double width = rd_listView_Target.ActualWidth;
            if (width <= 0)
            {
                return;
            }
            // 枠線の分だけ引いて、横スクロールバーが出ないようにする
            double column = Math.Max((width - 8) / 2, 20);
            rd_column_Source.Width = column;
            rd_column_Dest.Width = column;
        }

        // WinForms版のAutoResizeColumns(HeaderSize)相当。先頭列は内容に合わせ、最後の列は残りの幅いっぱいにする
        private void AutoResizeRenameColumns()
        {
            rd_column_Source.Width = Double.NaN;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                double rest = rd_listView_Target.ActualWidth - rd_column_Source.ActualWidth - SystemParameters.VerticalScrollBarWidth - 8;
                rd_column_Dest.Width = Math.Max(rest, 60);
            }));
        }

        private void rd_listView_Target_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            // WinForms版はウィンドウのResizeEndでAutoResizeColumnsしていた
            if (rd_listView_Target.Items.Count == 0)
            {
                ResizeRenameColumnsEvenly();
            }
            else
            {
                AutoResizeRenameColumns();
            }
        }

        // rdタブの各入力欄で共通: Ctrl+Enterでリネーム実行
        private void rd_RenameInput_KeyDown(object sender, KeyEventArgs e)
        {
            if (IsCtrlEnter(e))
            {
                ExecuteRenameFolder();
            }
        }

        private void rd_listView_Target_KeyDown(object sender, KeyEventArgs e)
        {
            if (IsCtrlEnter(e))
            {
                ExecuteRenameFolder();
                rd_comboBox_MergeWord.Focus();
            }
            else if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None)
            {
                e.Handled = true;
                OpenSelectedRenameDir();
            }
            else
            {
                WpfControlUtils.CopyToClipboard(e, rd_listView_Target, item => ((ListViewRow)item)[_renameSrcIdx]);
            }
        }

        private void rd_label_ExistItemDir_DoubleClick(object sender, MouseButtonEventArgs e)
        {
            rd_textBox_ExistItemDir.IsReadOnly = !rd_textBox_ExistItemDir.IsReadOnly;
        }

        private void rd_comboBox_MergeWord_DropDown(object sender, EventArgs e)
        {
            UpdateRenameComboBox();
        }
    }
}
