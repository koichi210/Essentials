using System;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;

namespace FiddleAroundString
{
    /// <summary>
    /// 「ファイル加工」タブ: 指定フォルダ内のファイルから、指定文字(またはその文字を含む行)を削除する。
    /// 旧ToyingFile(CS_Wpf\ToyingFile)のMainWindowを、タブに載せるためUserControlにしたもの(処理は変えていない)。
    /// </summary>
    public partial class ToyingFileView : UserControl
    {
        public ToyingFileView()
        {
            InitializeComponent();

            // WinForms版ではCtrl+Aの全選択をKeyDownで自前処理していたが、WPFのTextBoxは標準でCtrl+Aが全選択なので不要。
            // 入力例(プレースホルダー)はXAML側で付けている。削除文字列欄はWinForms版(複数行の欄はWindowsの仕様で
            // 表示されなかった)に合わせて付けていない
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
            // WPFのTextBoxもEnterで入る改行はEnvironment.NewLine(CRLF)なので、WinForms版と同じ区切りで分けられる
            String[] deleteStrings = ToyingFileLogic.SplitDeleteStrings(textBox_DeleteString.Text);

            int changedCount = 0;
            int failedCount = 0;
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
                    ToyingFileLogic.WriteAllTextWith(filePath, resultData, encoding);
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
                message += "（" + failedCount + " 個は書き込めませんでした）";
            }
            textBlock_Result.Text = message;
        }
    }
}
