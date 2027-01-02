using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Controls;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StandardTemplate.Wpf.Tests;

namespace FileArranger.Tests
{
    /// <summary>
    /// フォルダ振り分けタブ(pf)のフォルダ格納先プルダウンのテスト。
    /// </summary>
    [TestClass]
    public class PartitionFileTabTests
    {
        [TestMethod]
        public void 文字を入力してプルダウンを開閉しても項目は全件のまま入れ直さない()
        {
            // 設定の読み書き先。何も保存しないのでフォルダは作られない
            string dataDirectory = Path.Combine(Path.GetTempPath(), "FileArrangerPartitionFileTabTests_" + Guid.NewGuid().ToString("N"));
            string[] items = null;
            string text = null;
            StaRunner.Run(() =>
            {
                var window = new MainWindow(dataDirectory);
                ComboBox combo = window.pf_comboBox_MoveDestDirName;
                window.pf_textBox_ReferenceFile.Text = @"D:\ref";
                window.ReferenceCandidateFolders = new[] { @"D:\ref\apple 01", @"D:\ref\banana 01" };
                window.UpdateMoveDestDirComboBox();

                // 候補だけ差し替えておく。開閉で入れ直していれば、項目がこちらに変わる
                window.ReferenceCandidateFolders = new[] { @"D:\ref\cherry 01" };
                combo.Text = "ap";
                RaiseDropDownEvent(combo, "OnDropDownOpened");
                RaiseDropDownEvent(combo, "OnDropDownClosed");

                items = combo.Items.Cast<object>().Select(item => item.ToString()).ToArray();
                text = combo.Text;
            });
            CollectionAssert.AreEqual(new[] { "apple 01", "banana 01" }, items);
            Assert.AreEqual("ap", text);
        }

        // 画面を出さずに、プルダウンを開いた・閉じた時のイベントを起こす
        private static void RaiseDropDownEvent(ComboBox combo, string methodName)
        {
            typeof(ComboBox).GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(combo, new object[] { EventArgs.Empty });
        }
    }
}
