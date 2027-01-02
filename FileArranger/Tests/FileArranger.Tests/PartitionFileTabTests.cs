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
        public void ファイルを選ぶと候補から探した移動後名称が入りフォルダ格納先にも表示される()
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
                window.pf_checkBox_KeepFolderName.IsChecked = false;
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
    }
}
