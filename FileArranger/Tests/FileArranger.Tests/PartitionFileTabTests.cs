using System;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StandardTemplate.Wpf.Tests;

namespace FileArranger.Tests
{
    /// <summary>
    /// フォルダ振り分けタブ(pf)の移動後名称プルダウンの絞り込みのテスト。
    /// </summary>
    [TestClass]
    public class PartitionFileTabTests
    {
        // 候補を3つ用意して、欄にtextを入れて絞り込んだ時のプルダウンの中身を返す
        private static string[] Filter(string text)
        {
            // 設定の読み書き先。何も保存しないのでフォルダは作られない
            string dataDirectory = Path.Combine(Path.GetTempPath(), "FileArrangerPartitionFileTabTests_" + Guid.NewGuid().ToString("N"));
            string[] items = null;
            StaRunner.Run(() =>
            {
                var window = new MainWindow(dataDirectory);
                window.pf_textBox_ReferenceFile.Text = @"D:\ref";
                window.ReferenceCandidateFolders = new[] { @"D:\ref\apple 01", @"D:\ref\apricot 01", @"D:\ref\banana 01" };
                window.pf_comboBox_MoveDestDirName.Text = text;
                window.FilterMoveDestDirComboBox();
                items = window.pf_comboBox_MoveDestDirName.Items.Cast<object>().Select(item => item.ToString()).ToArray();
            });
            return items;
        }

        [TestMethod]
        public void 未入力なら全件を出す()
        {
            CollectionAssert.AreEqual(new[] { "apple 01", "apricot 01", "banana 01" }, Filter(""));
        }

        [TestMethod]
        public void 入力した文字を含む候補だけを出す()
        {
            CollectionAssert.AreEqual(new[] { "apple 01", "apricot 01" }, Filter("AP"));
        }

        [TestMethod]
        public void スペース区切りはOR検索()
        {
            CollectionAssert.AreEqual(new[] { "apple 01", "banana 01" }, Filter("ppl nan"));
        }
    }
}
