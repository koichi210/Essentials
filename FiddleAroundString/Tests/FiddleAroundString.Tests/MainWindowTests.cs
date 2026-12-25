using System;
using System.IO;
using System.Text;
using System.Windows.Controls;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StandardTemplate.Wpf.Tests;

namespace FiddleAroundString.Tests
{
    /// <summary>
    /// MainWindow（4つのツールをタブで切り替える画面）のテスト。
    /// 各タブの中身の動きは ToyingFileViewTests などで確かめるので、ここではタブの並び・データ保存先の割り振り・
    /// タイトルへの進み具合の表示だけを見る。
    /// データ保存先は一時フォルダに差し替え、旧アプリの設定の取り込み(importLegacySettings)もしない
    /// (本物の%LOCALAPPDATA%に触れないため)。Close()も呼ばない。
    /// </summary>
    [TestClass]
    public class MainWindowTests
    {
        private string _tempDirectory;

        [TestInitialize]
        public void SetUp()
        {
            _tempDirectory = Path.Combine(Path.GetTempPath(), "FiddleAroundStringTests_" + Guid.NewGuid().ToString("N"));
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

        private static void WriteJson(string path, string valuesJson)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path,
                "{\n" +
                "  \"Values\": {\n" + valuesJson + "\n  },\n" +
                "  \"Lists\": {},\n" +
                "  \"CheckedStates\": {},\n" +
                "  \"Grids\": {}\n" +
                "}", new UTF8Encoding(false));
        }

        [TestMethod]
        public void タイトルと4つのタブが元のツールの順に並ぶ()
        {
            StaRunner.Run(() =>
            {
                var window = new MainWindow(_tempDirectory);

                Assert.AreEqual("FiddleAroundString", window.Title);
                Assert.AreEqual(4, window.tabControl_Menu.Items.Count);

                TabItem[] tabs =
                {
                    window.tabItem_ToyingFile, window.tabItem_ToyingData, window.tabItem_TrimFileData, window.tabItem_TrimHtmlData,
                };
                CollectionAssert.AreEqual(new object[] { "ファイル加工", "データ加工", "ファイル抽出", "HTML抽出" },
                    Array.ConvertAll(tabs, tab => tab.Header));
                for (int i = 0; i < tabs.Length; i++)
                {
                    Assert.AreSame(tabs[i], window.tabControl_Menu.Items[i], "タブの並び順");
                }

                Assert.IsInstanceOfType(window.tabItem_ToyingFile.Content, typeof(ToyingFileView));
                Assert.IsInstanceOfType(window.tabItem_ToyingData.Content, typeof(ToyingDataView));
                Assert.IsInstanceOfType(window.tabItem_TrimFileData.Content, typeof(TrimFileDataView));
                Assert.IsInstanceOfType(window.tabItem_TrimHtmlData.Content, typeof(TrimHtmlDataView));

                // タブのツールチップで、どの旧ツールの機能か分かるようにしてある
                StringAssert.Contains((string)window.tabItem_ToyingFile.ToolTip, "旧ToyingFile");
                StringAssert.Contains((string)window.tabItem_ToyingData.ToolTip, "旧ToyingData");
                StringAssert.Contains((string)window.tabItem_TrimFileData.ToolTip, "旧TrimFileData");
                StringAssert.Contains((string)window.tabItem_TrimHtmlData.ToolTip, "旧TrimHtmlData");
            });
        }

        [TestMethod]
        public void 起動直後は最初のタブが選ばれている()
        {
            StaRunner.Run(() =>
            {
                var window = new MainWindow(_tempDirectory);

                Assert.AreEqual(0, window.tabControl_Menu.SelectedIndex);
            });
        }

        [TestMethod]
        public void 起動時に既定の設定を全タブに読み込み一覧で選ぶ()
        {
            WriteJson(Path.Combine(_tempDirectory, "FiddleAroundString.json"),
                "    \"ToyingFile|textBox_Directory\": \"dir\",\n" +
                "    \"ToyingData|radioButton_CheckDuplicate\": \"True\",\n" +
                "    \"TrimFileData|textBox_ReferencePath\": \"file-default\",\n" +
                "    \"TrimHtmlData|textBox_SearchWord\": \"html-default\"");
            WriteJson(Path.Combine(_tempDirectory, "another.json"),
                "    \"TrimFileData|textBox_ReferencePath\": \"file-another\"");
            // 統合前のタブ別フォルダに残っているファイルは一覧に出さない
            WriteJson(Path.Combine(_tempDirectory, "TrimFileData", "old.json"),
                "    \"Common|textBox_ReferencePath\": \"old\"");

            StaRunner.Run(() =>
            {
                var window = new MainWindow(_tempDirectory);

                Assert.AreEqual("FiddleAroundString.json", window.comboBox_LoadSetting.SelectedItem);
                Assert.AreEqual(2, window.comboBox_LoadSetting.Items.Count);
                Assert.AreEqual("dir", window.toyingFileView.textBox_Directory.Text);
                Assert.AreEqual(true, window.toyingDataView.radioButton_CheckDuplicate.IsChecked);
                Assert.AreEqual("file-default", window.trimFileDataView.textBox_ReferencePath.Text);
                Assert.AreEqual("html-default", window.trimHtmlDataView.textBox_SearchWord.Text);

                window.comboBox_LoadSetting.SelectedItem = "another.json";
                Assert.AreEqual("file-another", window.trimFileDataView.textBox_ReferencePath.Text);
                Assert.AreEqual("", window.toyingFileView.textBox_Directory.Text, "ファイルに無い項目は既定値に戻る");
            });
        }

        [TestMethod]
        public void 設定ファイルが無ければ既定値で起動する()
        {
            StaRunner.Run(() =>
            {
                var window = new MainWindow(_tempDirectory);

                Assert.AreEqual(0, window.comboBox_LoadSetting.Items.Count);
                Assert.AreEqual(true, window.toyingFileView.radioButton_DeleteString.IsChecked);
                Assert.AreEqual(true, window.toyingFileView.checkBox_SubDirectory.IsChecked);
                Assert.AreEqual(false, window.trimFileDataView.checkBox_OrdinalCase.IsChecked);
            });
        }

        [TestMethod]
        public void 全タブの設定が1つのファイルに保存して読み直すと戻る()
        {
            string path = Path.Combine(_tempDirectory, "setting.json");

            StaRunner.Run(() =>
            {
                var writer = new MainWindow(_tempDirectory);
                writer.toyingFileView.textBox_DeleteString.Text = "a\r\nb";
                writer.toyingFileView.checkBox_DeleteLine.IsChecked = true;
                writer.toyingFileView.checkBox_SubDirectory.IsChecked = false;
                writer.toyingDataView.radioButton_ChangeWide2Narrow.IsChecked = true;
                writer.toyingDataView.checkBox_Wide2Narrow_Space.IsChecked = true;
                writer.toyingDataView.textBox_Source.Text = "保存しないデータ";
                writer.trimFileDataView.textBox_SearchWordList.Text = "apple";
                writer.trimFileDataView.checkBox_OrdinalCase.IsChecked = true;
                writer.trimHtmlDataView.textBox_TrimLineNum.Text = "3";
                writer.trimHtmlDataView.checkBox_FirstWordOnly.IsChecked = true;
                writer.trimHtmlDataView.textBox_SourceList.Text = "https://example.com/";
                Assert.IsTrue(writer.SaveRestore.Save(path));

                var reader = new MainWindow(_tempDirectory);
                Assert.IsTrue(reader.SaveRestore.Load(path));

                Assert.AreEqual("a\r\nb", reader.toyingFileView.textBox_DeleteString.Text);
                Assert.AreEqual(true, reader.toyingFileView.checkBox_DeleteLine.IsChecked);
                Assert.AreEqual(false, reader.toyingFileView.checkBox_SubDirectory.IsChecked);
                Assert.AreEqual(true, reader.toyingDataView.radioButton_ChangeWide2Narrow.IsChecked);
                Assert.AreEqual(true, reader.toyingDataView.checkBox_Wide2Narrow_Space.IsChecked);
                Assert.AreEqual("", reader.toyingDataView.textBox_Source.Text);
                Assert.AreEqual("apple", reader.trimFileDataView.textBox_SearchWordList.Text);
                Assert.AreEqual(true, reader.trimFileDataView.checkBox_OrdinalCase.IsChecked);
                Assert.AreEqual("3", reader.trimHtmlDataView.textBox_TrimLineNum.Text);
                Assert.AreEqual(true, reader.trimHtmlDataView.checkBox_FirstWordOnly.IsChecked);
                Assert.AreEqual(false, reader.trimHtmlDataView.checkBox_OrdinalCase.IsChecked);
                Assert.AreEqual("", reader.trimHtmlDataView.textBox_SourceList.Text);
            });
        }

        [TestMethod]
        public void HTML抽出タブの取得中の進み具合がタイトルに出て終わると戻る()
        {
            StaRunner.Run(() =>
            {
                var window = new MainWindow(_tempDirectory);

                // HTML抽出タブのShowStatusがMainWindowのタイトルにつながっていること
                window.trimHtmlDataView.ShowStatus("HTML取得中 (1/3)");
                Assert.AreEqual("FiddleAroundString - HTML取得中 (1/3)", window.Title);

                window.trimHtmlDataView.ShowStatus(null);
                Assert.AreEqual("FiddleAroundString", window.Title);
            });
        }
    }
}
