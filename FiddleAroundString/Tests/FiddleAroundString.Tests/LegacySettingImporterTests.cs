using System;
using System.IO;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StandardTemplate;

namespace FiddleAroundString.Tests
{
    /// <summary>
    /// LegacySettingImporter（タブ別だった頃の設定を、全タブ共通の形式にして取り込む処理）のテスト。
    /// 旧アプリの保存先・新しい保存先とも一時フォルダを使い、本物の%LOCALAPPDATA%には触れない。
    /// </summary>
    [TestClass]
    public class LegacySettingImporterTests
    {
        private string _tempDirectory;
        private string _oldAppsFolder;
        private string _dataFolder;

        [TestInitialize]
        public void SetUp()
        {
            _tempDirectory = Path.Combine(Path.GetTempPath(), "FiddleAroundStringImportTests_" + Guid.NewGuid().ToString("N"));
            _oldAppsFolder = Path.Combine(_tempDirectory, "old");
            _dataFolder = Path.Combine(_tempDirectory, "new");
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

        private static void WriteSetting(string path, string key, string value)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path,
                "{ \"Values\": { \"" + key + "\": \"" + value + "\" }, \"Lists\": {}, \"CheckedStates\": {}, \"Grids\": {} }",
                new UTF8Encoding(false));
        }

        private string Read(string name, string key)
        {
            return JsonFileStorage.Load<GenericProfile>(Path.Combine(_dataFolder, name)).Values[key];
        }

        private int Import()
        {
            return LegacySettingImporter.ImportIfNoSettings(_dataFolder, appName => Path.Combine(_oldAppsFolder, appName));
        }

        [TestMethod]
        public void タブ別の既定の設定は1つにまとめ名前付きは同じ相対パスで作る()
        {
            string fileDefault = Path.Combine(_dataFolder, "TrimFileData", "TrimFileData.json");
            WriteSetting(fileDefault, "Common|textBox_ReferencePath", "ref");
            WriteSetting(Path.Combine(_dataFolder, "TrimFileData", "sub", "work.json"), "Common|textBox_SearchWordList", "word");
            WriteSetting(Path.Combine(_dataFolder, "TrimHtmlData", "TrimHtmlData.json"), "Common|textBox_SearchWord", "title");
            string before = File.ReadAllText(fileDefault);

            Assert.AreEqual(2, Import());

            Assert.AreEqual("ref", Read("FiddleAroundString.json", "TrimFileData|textBox_ReferencePath"));
            Assert.AreEqual("title", Read("FiddleAroundString.json", "TrimHtmlData|textBox_SearchWord"));
            Assert.AreEqual("word", Read(@"sub\work.json", "TrimFileData|textBox_SearchWordList"));
            Assert.AreEqual(before, File.ReadAllText(fileDefault), "元のファイルは変えない");
        }

        [TestMethod]
        public void タブ別フォルダに無ければ旧アプリの保存先から取り込む()
        {
            WriteSetting(Path.Combine(_oldAppsFolder, "TrimHtmlData", "TrimHtmlData.json"), "Common|textBox_SearchWord", "old");

            Assert.AreEqual(1, Import());

            Assert.AreEqual("old", Read("FiddleAroundString.json", "TrimHtmlData|textBox_SearchWord"));
        }

        [TestMethod]
        public void 設定がすでにあれば何もしない()
        {
            WriteSetting(Path.Combine(_dataFolder, "mine.json"), "ToyingFile|textBox_Directory", "dir");
            WriteSetting(Path.Combine(_oldAppsFolder, "TrimHtmlData", "TrimHtmlData.json"), "Common|textBox_SearchWord", "old");

            Assert.AreEqual(0, Import());

            Assert.IsFalse(File.Exists(Path.Combine(_dataFolder, "FiddleAroundString.json")));
        }

        [TestMethod]
        public void 取り込むものが無ければ何も作らない()
        {
            Assert.AreEqual(0, Import());

            Assert.IsFalse(Directory.Exists(_dataFolder));
        }

        [TestMethod]
        public void 旧アプリの既定の保存先はLocalAppData直下のアプリ名フォルダ()
        {
            Assert.AreEqual(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TrimFileData"),
                LegacySettingImporter.GetLegacyDefaultFolder("TrimFileData"));
        }
    }
}
