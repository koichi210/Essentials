using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using StandardTemplate.Wpf;

namespace FiddleAroundString
{
    /// <summary>
    /// 「ファイル加工」タブ: 指定フォルダ内のファイルから、指定文字(またはその文字を含む行)を削除する。
    /// 旧ToyingFile(CS_Wpf\ToyingFile)のMainWindowを、タブに載せるためUserControlにしたもの。
    /// 実行すると先に書き換え内容の確認画面(DryRunWindow)を出し、確定されたときだけファイルを書き換える。
    /// </summary>
    public partial class ToyingFileView : UserControl
    {
        // 書き換え内容を見せて、確定するかを返す処理。テストで画面が出ないよう差し替えられるようにしてある
        internal Func<IList<FileChange>, Boolean> ConfirmChanges { get; set; }

        public ToyingFileView()
        {
            InitializeComponent();
            ConfirmChanges = ShowDryRunWindow;

            // WinForms版ではCtrl+Aの全選択をKeyDownで自前処理していたが、WPFのTextBoxは標準でCtrl+Aが全選択なので不要。
            // 入力例(プレースホルダー)はXAML側で付けている。削除文字列欄はWinForms版(複数行の欄はWindowsの仕様で
            // 表示されなかった)に合わせて付けていない
        }

        // このタブの設定項目を登録する
        internal void RegisterSettingItems(WpfSaveRestore saveRestore)
        {
            const String section = "ToyingFile";
            saveRestore.RegisterCtrl(section, "radioButton_DeleteString", radioButton_DeleteString, "True");
            saveRestore.RegisterCtrl(section, "textBox_DeleteString", textBox_DeleteString);
            saveRestore.RegisterCtrl(section, "checkBox_CaseSensitive", checkBox_CaseSensitive);
            saveRestore.RegisterCtrl(section, "checkBox_DeleteLine", checkBox_DeleteLine);
            saveRestore.RegisterCtrl(section, "textBox_Directory", textBox_Directory);
            saveRestore.RegisterCtrl(section, "textBox_File", textBox_File);
            saveRestore.RegisterCtrl(section, "checkBox_SubDirectory", checkBox_SubDirectory, "True");
        }

        private Boolean ShowDryRunWindow(IList<FileChange> changes)
        {
            DryRunWindow dialog = new DryRunWindow(changes) { Owner = Window.GetWindow(this) };
            return dialog.ShowDialog() == true;
        }

        private void button_Execute_Click(object sender, RoutedEventArgs e)
        {
            Execute();
        }

        internal void Execute()
        {
            String error = ToyingFileLogic.ValidateDirectory(textBox_Directory.Text);
            if (error != null)
            {
                MessageBox.Show(error);
                return;
            }

            //リストアップ
            // ディレクトリがあっても、アクセス権の無いサブフォルダやパターンに使えない文字があると列挙の途中で失敗する
            String[] targetFiles;
            try
            {
                targetFiles = ToyingFileLogic.GetTargetFiles(textBox_Directory.Text, textBox_File.Text, checkBox_SubDirectory.IsChecked == true);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
            {
                MessageBox.Show("対象ファイルを列挙できませんでした" + Environment.NewLine + ex.Message);
                return;
            }

            // メニュー
            if (radioButton_DeleteString.IsChecked != true)
            {
                MessageBox.Show("メニューを選んでください");
                return;
            }
            DeleteStringFromFiles(targetFiles);
        }

        private void DeleteStringFromFiles(String[] filePaths)
        {
            textBlock_Result.Text = "";

            // まず書き換えずに結果だけを作る(DryRun)
            int failedCount;
            List<FileChange> changes = PlanChanges(filePaths, out failedCount);
            if (changes.Count == 0)
            {
                textBlock_Result.Text = filePaths.Length + " 個中、書き換えるファイルはありません"
                    + (failedCount > 0 ? "（" + failedCount + " 個は読み込めませんでした）" : "");
                return;
            }
            if (!ConfirmChanges(changes))
            {
                textBlock_Result.Text = "キャンセルしました（ファイルは書き換えていません）";
                return;
            }

            int changedCount = 0;
            int staleCount = 0;
            foreach (FileChange change in changes)
            {
                try
                {
                    // 確認画面を出している間に別の所で書き換えられたファイルは、確認した内容と違うので触らない
                    Encoding encoding;
                    if (!File.Exists(change.FilePath)
                        || ToyingFileLogic.ReadAllTextDetect(change.FilePath, out encoding) != change.Before)
                    {
                        staleCount++;
                        continue;
                    }
                    ToyingFileLogic.WriteAllTextWith(change.FilePath, change.After, change.Encoding);
                    changedCount++;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    // 読み取り専用・他で使用中など。1つ失敗しても残りは続ける
                    failedCount++;
                }
            }

            // 完了の表示(ダイアログは出さず、実行ボタンの左に出す)
            String message = filePaths.Length + " 個中 " + changedCount + " 個のファイルを書き換えました";
            if (failedCount > 0)
            {
                message += "（" + failedCount + " 個は読み書きできませんでした）";
            }
            if (staleCount > 0)
            {
                message += "（" + staleCount + " 個は確認後に内容が変わったため、書き換えていません）";
            }
            textBlock_Result.Text = message;
        }

        // 書き換えることになるファイルと、その前後の内容を調べる。ファイルには一切書き込まない
        internal List<FileChange> PlanChanges(String[] filePaths, out int failedCount)
        {
            // WPFのTextBoxもEnterで入る改行はEnvironment.NewLine(CRLF)なので、WinForms版と同じ区切りで分けられる
            String[] deleteStrings = ToyingFileLogic.SplitDeleteStrings(textBox_DeleteString.Text);
            String root = textBox_Directory.Text.TrimEnd('\\', '/') + "\\";

            List<FileChange> changes = new List<FileChange>();
            failedCount = 0;
            foreach (String filePath in filePaths)
            {
                try
                {
                    // 文字コード(BOM付きUTF-8・UTF-16・BOMなしUTF-8・Shift_JIS)を判定して読み、同じ文字コードで書き戻す
                    String fileData = ToyingFileLogic.ReadAllTextDetect(filePath, out Encoding encoding);
                    String resultData = ToyingFileLogic.DeleteStringFromContent(fileData, deleteStrings,
                        checkBox_CaseSensitive.IsChecked == true, checkBox_DeleteLine.IsChecked == true);

                    // 削除する文字列が無かったファイルは書き戻さない。以前は対象の全ファイルをShift_JISで書き直していたため、
                    // 一致しなかったUTF-8のテキストや画像等のバイナリ(ファイル名パターン空欄=全ファイル)まで化けて壊れていた
                    if (resultData == fileData)
                    {
                        continue;
                    }
                    String name = filePath.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? filePath.Substring(root.Length) : filePath;
                    changes.Add(new FileChange(filePath, name, encoding, fileData, resultData));
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    failedCount++;
                }
            }
            return changes;
        }
    }
}
