using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StandardTemplate.Wpf.Tests;

namespace FileArranger.Tests
{
    /// <summary>
    /// フォルダ振り分けタブ(pf)のテスト。
    /// </summary>
    [TestClass]
    public class PartitionFileTabTests
    {
        [TestMethod]
        public void ファイルを選ぶと候補から探した移動後名称が入りフォルダ名の欄にも表示される()
        {
            // 設定の読み書き先。何も保存しないのでフォルダは作られない
            string dataDirectory = Path.Combine(Path.GetTempPath(), "FileArrangerPartitionFileTabTests_" + Guid.NewGuid().ToString("N"));
            string text = null;
            ListViewRow row = new ListViewRow("banana_new.zip", "", "");
            StaRunner.Run(() =>
            {
                var window = new MainWindow(dataDirectory);
                window.pf_textBox_ReferenceFile.Text = @"D:\ref";
                window.pf_textBox_TargetSeparator.Text = "_";
                window.pf_checkBox_IncrementNumber.IsChecked = true;
                window.ReferenceCandidateFolders = new[] { @"D:\ref\apple_01", @"D:\ref\banana_05" };
                window.UpdateMoveDestDirCandidates();

                window.pf_listView_Target.Items.Add(row);
                window.pf_listView_Target.SelectedIndex = 0;
                text = window.pf_textBox_MoveDestDirName.Text;
            });
            Assert.AreEqual("banana_05", row[1]);
            Assert.AreEqual("banana_06", row[2]);
            Assert.AreEqual("banana_06", text);
        }

        [TestMethod]
        public void 候補に無いファイルはいつも新しいフォルダ名が入る()
        {
            string dataDirectory = Path.Combine(Path.GetTempPath(), "FileArrangerPartitionFileTabTests_" + Guid.NewGuid().ToString("N"));
            var row = new ListViewRow("cherry_01.zip", "", "");
            StaRunner.Run(() =>
            {
                var window = new MainWindow(dataDirectory);
                window.pf_textBox_TargetSeparator.Text = "_";
                window.cmn_textBox_AddListSuffix.Text = "_00";
                window.pf_listView_Target.Items.Add(row);
                window.pf_listView_Target.SelectedIndex = 0;
            });
            Assert.AreEqual("", row[1]);
            Assert.AreEqual("cherry_01", row[2]);
        }

        [TestMethod]
        public void 番号の手動検索は番号を自動で増やすがオンの時だけ使える()
        {
            string dataDirectory = Path.Combine(Path.GetTempPath(), "FileArrangerPartitionFileTabTests_" + Guid.NewGuid().ToString("N"));
            StaRunner.Run(() =>
            {
                var window = new MainWindow(dataDirectory);
                window.pf_checkBox_ManualSearchNumber.IsChecked = true;
                Assert.IsTrue(window.pf_checkBox_IncrementNumber.IsChecked == true, "初期値はオン");
                window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Loaded);
                Assert.IsTrue(window.pf_checkBox_ManualSearchNumber.IsEnabled);
                Assert.IsTrue(window.pf_textBox_SearchTitleLine.IsEnabled);

                window.pf_checkBox_IncrementNumber.IsChecked = false;
                window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Loaded);
                Assert.IsFalse(window.pf_checkBox_ManualSearchNumber.IsEnabled);
                Assert.IsFalse(window.pf_textBox_SearchTitleLine.IsEnabled);
                Assert.IsFalse(window.pf_textBox_SearchTitleLength.IsEnabled);
            });
        }

        [TestMethod]
        public void 指定文字以降を削除は全部の選択行に1回だけ効きオフに戻すと元の名前になる()
        {
            string dataDirectory = Path.Combine(Path.GetTempPath(), "FileArrangerPartitionFileTabTests_" + Guid.NewGuid().ToString("N"));
            var rows = new[] { new ListViewRow("ほげ_01.zip", "", ""), new ListViewRow("ほげ_02.zip", "", "") };
            StaRunner.Run(() =>
            {
                var window = new MainWindow(dataDirectory);
                window.pf_textBox_ReferenceFile.Text = @"D:\ref";
                window.pf_textBox_TargetSeparator.Text = "_";
                window.pf_checkBox_IncrementNumber.IsChecked = false;
                window.ReferenceCandidateFolders = new[] { @"D:\ref\ほげのほげぞうです" };
                window.UpdateMoveDestDirCandidates();
                window.pf_listView_Target.Items.Add(rows[0]);
                window.pf_listView_Target.Items.Add(rows[1]);
                window.pf_listView_Target.SelectAll();
                Assert.AreEqual("ほげのほげぞうです", window.pf_textBox_MoveDestDirName.Text);

                window.pf_checkBox_TrimDestName.IsChecked = true;
                window.pf_textBox_TrimDestWord.Text = "げ";
                Assert.AreEqual("ほげのほげ", window.pf_textBox_MoveDestDirName.Text);
                Assert.AreEqual("ほげのほげ", rows[0][2]);
                Assert.AreEqual("ほげのほげ", rows[1][2]);
                Assert.AreEqual("ほげのほげぞうです", rows[1][1]);

                window.pf_checkBox_TrimDestName.IsChecked = false;
                Assert.AreEqual("ほげのほげぞうです", window.pf_textBox_MoveDestDirName.Text);
            });
        }
    }
}
