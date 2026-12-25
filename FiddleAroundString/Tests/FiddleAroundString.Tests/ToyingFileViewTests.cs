using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Controls;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StandardTemplate.Wpf.Tests;

namespace FiddleAroundString.Tests
{
    /// <summary>
    /// ToyingFileView（「ファイル加工」タブ。複数ファイルから指定文字列を含む行を処理する）を実際に生成して操作するテスト。
    /// 旧ToyingFileのMainWindowTestsを移植したもの(WinForms版のForm1Testsに相当)。書き換えるファイルは必ず一時フォルダに作る。
    ///
    /// ⚠️ textBox_Directory が空だと MessageBox.Show を呼ぶため、テストでは常に実在するディレクトリを指定する。
    /// </summary>
    [TestClass]
    public class ToyingFileViewTests
    {
        private string _tempDirectory;

        [TestInitialize]
        public void SetUp()
        {
            _tempDirectory = Path.Combine(Path.GetTempPath(), "ToyingFileTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDirectory);
        }

        [TestCleanup]
        public void TearDown()
        {
            try
            {
                if (Directory.Exists(_tempDirectory)) Directory.Delete(_tempDirectory, true);
            }
            catch (IOException)
            {
                // 後片付けの失敗はテストの成否に関係ないので黙って流す
            }
        }

        private static T Find<T>(ToyingFileView window, string name) where T : class
        {
            T control = window.FindName(name) as T;
            Assert.IsNotNull(control, name + " が見つからない");
            return control;
        }

        [TestMethod]
        public void 実行ボタンで対象フォルダ内のファイルから文字列が削除される()
        {
            string filePath = Path.Combine(_tempDirectory, "a.txt");
            File.WriteAllText(filePath, "keep" + Environment.NewLine + "delete SECRET here");

            StaRunner.Run(() =>
            {
                ToyingFileView window = new ToyingFileView();
                Find<TextBox>(window, "textBox_Directory").Text = _tempDirectory;
                Find<TextBox>(window, "textBox_DeleteString").Text = "SECRET";
                Find<RadioButton>(window, "radioButton_DeleteString").IsChecked = true;
                Find<CheckBox>(window, "checkBox_CaseSensitive").IsChecked = true;

                window.ConfirmChanges = changes => true;
                window.Execute();
            });

            Assert.AreEqual("keep" + Environment.NewLine + "delete  here", File.ReadAllText(filePath));
        }

        [TestMethod]
        public void SubDirectoryチェックで再帰的に対象ファイルを見つける()
        {
            string subDir = Path.Combine(_tempDirectory, "sub");
            Directory.CreateDirectory(subDir);
            string nestedFile = Path.Combine(subDir, "b.txt");
            File.WriteAllText(nestedFile, "delete TARGET word");

            StaRunner.Run(() =>
            {
                ToyingFileView window = new ToyingFileView();
                Find<TextBox>(window, "textBox_Directory").Text = _tempDirectory;
                Find<TextBox>(window, "textBox_DeleteString").Text = "TARGET";
                Find<CheckBox>(window, "checkBox_SubDirectory").IsChecked = true;
                Find<RadioButton>(window, "radioButton_DeleteString").IsChecked = true;
                Find<CheckBox>(window, "checkBox_CaseSensitive").IsChecked = true;

                window.ConfirmChanges = changes => true;
                window.Execute();
            });

            Assert.AreEqual("delete  word", File.ReadAllText(nestedFile));
        }

        [TestMethod]
        public void ファイル名パターンに合わないファイルは書き換えない()
        {
            string txtFile = Path.Combine(_tempDirectory, "a.txt");
            string logFile = Path.Combine(_tempDirectory, "b.log");
            File.WriteAllText(txtFile, "x TARGET y");
            File.WriteAllText(logFile, "x TARGET y");

            StaRunner.Run(() =>
            {
                ToyingFileView window = new ToyingFileView();
                Find<TextBox>(window, "textBox_Directory").Text = _tempDirectory;
                Find<TextBox>(window, "textBox_File").Text = "*.txt";
                Find<TextBox>(window, "textBox_DeleteString").Text = "TARGET";
                Find<RadioButton>(window, "radioButton_DeleteString").IsChecked = true;
                Find<CheckBox>(window, "checkBox_DeleteLine").IsChecked = true;

                window.ConfirmChanges = changes => true;
                window.Execute();
            });

            Assert.AreEqual("", File.ReadAllText(txtFile), "行を削除なので行ごと空になる");
            Assert.AreEqual("x TARGET y", File.ReadAllText(logFile));
        }

        [TestMethod]
        public void 削除する文字列が無かったファイルは書き戻さない()
        {
            // 以前は一致しなかったファイルもShift_JISで書き直していたため、UTF-8の日本語やバイナリが化けていた
            string hitFile = Path.Combine(_tempDirectory, "hit.txt");
            string utf8File = Path.Combine(_tempDirectory, "utf8.txt");
            byte[] utf8Bytes = new UTF8Encoding(false).GetBytes("日本語だけの行" + Environment.NewLine + "対象なし");
            File.WriteAllText(hitFile, "x TARGET y");
            File.WriteAllBytes(utf8File, utf8Bytes);

            StaRunner.Run(() =>
            {
                ToyingFileView window = new ToyingFileView();
                Find<TextBox>(window, "textBox_Directory").Text = _tempDirectory;
                Find<TextBox>(window, "textBox_DeleteString").Text = "TARGET";
                Find<RadioButton>(window, "radioButton_DeleteString").IsChecked = true;
                Find<CheckBox>(window, "checkBox_CaseSensitive").IsChecked = true;

                window.ConfirmChanges = changes => true;
                window.Execute();
            });

            Assert.AreEqual("x  y", File.ReadAllText(hitFile));
            CollectionAssert.AreEqual(utf8Bytes, File.ReadAllBytes(utf8File), "一致しなかったファイルはバイト列ごとそのまま");
        }

        [TestMethod]
        public void ShiftJISのファイルを読み書きできる()
        {
            Encoding sjis = Encoding.GetEncoding("Shift_JIS");
            string filePath = Path.Combine(_tempDirectory, "sjis.txt");
            File.WriteAllText(filePath, "日本語の行" + Environment.NewLine + "消す文字列あり", sjis);

            StaRunner.Run(() =>
            {
                ToyingFileView window = new ToyingFileView();
                Find<TextBox>(window, "textBox_Directory").Text = _tempDirectory;
                Find<TextBox>(window, "textBox_DeleteString").Text = "消す";
                Find<RadioButton>(window, "radioButton_DeleteString").IsChecked = true;

                window.ConfirmChanges = changes => true;
                window.Execute();
            });

            Assert.AreEqual("日本語の行" + Environment.NewLine + "文字列あり", File.ReadAllText(filePath, sjis));
        }

        [TestMethod]
        public void 起動直後の初期状態()
        {
            StaRunner.Run(() =>
            {
                ToyingFileView window = new ToyingFileView();

                // 旧版にあったタイトル("ToyingFile")の確認は、タブ名の確認としてMainWindowTestsへ移した
                Assert.AreEqual(true, Find<CheckBox>(window, "checkBox_SubDirectory").IsChecked, "サブディレクトリは既定でオン");
                Assert.AreEqual(true, Find<RadioButton>(window, "radioButton_DeleteString").IsChecked, "メニューは1つだけなので最初から選択済み");
                Assert.AreNotEqual(true, Find<CheckBox>(window, "checkBox_CaseSensitive").IsChecked);
                Assert.AreNotEqual(true, Find<CheckBox>(window, "checkBox_DeleteLine").IsChecked);
            });
        }

        [TestMethod]
        public void UTF8のファイルは文字コードを保ったまま文字を消せる()
        {
            string noBom = Path.Combine(_tempDirectory, "nobom.txt");
            string withBom = Path.Combine(_tempDirectory, "bom.txt");
            File.WriteAllBytes(noBom, new UTF8Encoding(false).GetBytes("日本語 TARGET の行"));
            File.WriteAllBytes(withBom, new UTF8Encoding(true).GetPreamble().Concat(new UTF8Encoding(false).GetBytes("日本語 TARGET の行")).ToArray());

            StaRunner.Run(() =>
            {
                ToyingFileView window = new ToyingFileView();
                Find<TextBox>(window, "textBox_Directory").Text = _tempDirectory;
                Find<TextBox>(window, "textBox_DeleteString").Text = "TARGET";
                Find<CheckBox>(window, "checkBox_CaseSensitive").IsChecked = true;

                window.ConfirmChanges = changes => true;
                window.Execute();
            });

            CollectionAssert.AreEqual(new UTF8Encoding(false).GetBytes("日本語  の行"), File.ReadAllBytes(noBom), "BOMなしUTF-8のまま");
            CollectionAssert.AreEqual(new UTF8Encoding(true).GetPreamble().Concat(new UTF8Encoding(false).GetBytes("日本語  の行")).ToArray(),
                File.ReadAllBytes(withBom), "BOM付きUTF-8のまま");
        }

        [TestMethod]
        public void 文字コードの判定はBOMとUTF8の厳密判定でShiftJISに落ちる()
        {
            string path = Path.Combine(_tempDirectory, "enc.txt");
            Encoding enc;

            File.WriteAllBytes(path, Encoding.GetEncoding("Shift_JIS").GetBytes("日本語"));
            Assert.AreEqual("日本語", ToyingFileLogic.ReadAllTextDetect(path, out enc));
            Assert.AreEqual(932, enc.CodePage);

            File.WriteAllBytes(path, new UnicodeEncoding(false, true).GetPreamble().Concat(new UnicodeEncoding(false, false).GetBytes("日本語")).ToArray());
            Assert.AreEqual("日本語", ToyingFileLogic.ReadAllTextDetect(path, out enc));
            Assert.AreEqual(1200, enc.CodePage);

            Assert.AreEqual("", ToyingFileLogic.ReadAllTextDetect(Path.Combine(_tempDirectory, "none.txt"), out enc));
            Assert.AreEqual(932, enc.CodePage);
        }

        [TestMethod]
        public void 確認でキャンセルするとファイルは書き換えない()
        {
            string filePath = Path.Combine(_tempDirectory, "a.txt");
            File.WriteAllText(filePath, "x TARGET y");

            StaRunner.Run(() =>
            {
                ToyingFileView window = new ToyingFileView();
                Find<TextBox>(window, "textBox_Directory").Text = _tempDirectory;
                Find<TextBox>(window, "textBox_DeleteString").Text = "TARGET";
                window.ConfirmChanges = changes => false;

                window.Execute();

                StringAssert.StartsWith(Find<TextBlock>(window, "textBlock_Result").Text, "キャンセルしました");
            });

            Assert.AreEqual("x TARGET y", File.ReadAllText(filePath));
        }

        [TestMethod]
        public void 確認には変わるファイルと行だけが出てその時点ではまだ書き換わっていない()
        {
            string filePath = Path.Combine(_tempDirectory, "a.txt");
            string original = "keep\r\nx TARGET y\nkeep2\rTARGET";
            File.WriteAllText(filePath, original);
            File.WriteAllText(Path.Combine(_tempDirectory, "b.txt"), "nothing");

            StaRunner.Run(() =>
            {
                ToyingFileView window = new ToyingFileView();
                Find<TextBox>(window, "textBox_Directory").Text = _tempDirectory;
                Find<TextBox>(window, "textBox_DeleteString").Text = "TARGET";
                window.ConfirmChanges = changes =>
                {
                    Assert.AreEqual(1, changes.Count);
                    Assert.AreEqual("a.txt（2行）", changes[0].Summary);
                    Assert.AreEqual(2, changes[0].Lines[0].LineNumber);
                    Assert.AreEqual("x TARGET y", changes[0].Lines[0].Before);
                    Assert.AreEqual("x  y", changes[0].Lines[0].After);
                    Assert.AreEqual(4, changes[0].Lines[1].LineNumber);
                    Assert.AreEqual(original, File.ReadAllText(filePath), "確定するまで書き換えない");
                    return true;
                };

                window.Execute();
            });

            Assert.AreEqual("keep\r\nx  y\nkeep2\r", File.ReadAllText(filePath));
        }

        [TestMethod]
        public void 確認している間に変わったファイルは書き換えない()
        {
            string filePath = Path.Combine(_tempDirectory, "a.txt");
            File.WriteAllText(filePath, "x TARGET y");

            StaRunner.Run(() =>
            {
                ToyingFileView window = new ToyingFileView();
                Find<TextBox>(window, "textBox_Directory").Text = _tempDirectory;
                Find<TextBox>(window, "textBox_DeleteString").Text = "TARGET";
                window.ConfirmChanges = changes =>
                {
                    File.WriteAllText(filePath, "別の所で書き換えた TARGET");
                    return true;
                };

                window.Execute();

                StringAssert.Contains(Find<TextBlock>(window, "textBlock_Result").Text, "確認後に内容が変わった");
            });

            Assert.AreEqual("別の所で書き換えた TARGET", File.ReadAllText(filePath));
        }

        [TestMethod]
        public void 確認画面はファイルの一覧と行の前後を表示する()
        {
            StaRunner.Run(() =>
            {
                var change = new FileChange(@"C:\dummy\a.txt", "a.txt", new UTF8Encoding(false), "x TARGET", "x ");
                var dialog = new DryRunWindow(new[] { change });

                Assert.AreSame(change, dialog.listBox_Files.SelectedItem);
                Assert.AreSame(change.Lines, dialog.dataGrid_Lines.ItemsSource);
                StringAssert.StartsWith(dialog.textBlock_Summary.Text, "1 個のファイル、1 行が変わります");
                dialog.Close();
            });
        }
    }
}
