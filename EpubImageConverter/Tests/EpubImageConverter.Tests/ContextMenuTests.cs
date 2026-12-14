using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;

namespace EpubImageConverter.Tests
{
    /// <summary>右クリックメニュー(ShellMenu.json)と、そこから渡される引数の決まり</summary>
    [TestClass]
    public class ContextMenuTests
    {
        // テストの実行フォルダから上へたどって、Essentials のルート(ShellMenu フォルダがある所)を探す
        private static string EssentialsRoot()
        {
            string folder = AppDomain.CurrentDomain.BaseDirectory;
            while (folder != null)
            {
                if (Directory.Exists(Path.Combine(folder, "ShellMenu")) && Directory.Exists(Path.Combine(folder, "EpubImageConverter")))
                {
                    return folder;
                }
                folder = Path.GetDirectoryName(folder);
            }
            throw new InvalidOperationException("Essentials のフォルダが見つかりません");
        }

        private static string MenuPath()
        {
            return Path.Combine(EssentialsRoot(), "EpubImageConverter", "EpubImageConverter", "ShellMenu.json");
        }

        private static JObject LoadMenu()
        {
            return JObject.Parse(File.ReadAllText(MenuPath()));
        }

        private static string[] ArgsFor(JObject menu, string target)
        {
            return menu["items"].Where(i => i["target"].Select(t => (string)t).Contains(target)).Select(i => (string)i["args"]).ToArray();
        }

        [TestMethod]
        public void Menu_ExeAndArgs_MatchWhatTheAppUnderstands()
        {
            JObject menu = LoadMenu();
            Assert.AreEqual("EpubImageConverter.exe", (string)menu["exe"]);
            foreach (JToken item in menu["items"])
            {
                Assert.IsTrue(LaunchArguments.IsVerb((string)item["args"]), "アプリが知らない引数: " + item["args"]);
                Assert.IsFalse(string.IsNullOrWhiteSpace((string)item["text"]));
            }
        }

        [TestMethod]
        public void Menu_Clsid_IsGuid_AndUniqueAmongAllTools()
        {
            string mine = (string)LoadMenu()["clsid"];
            Guid parsed;
            Assert.IsTrue(Guid.TryParse(mine, out parsed), mine);

            // 同じ番号だと別ツールの登録を上書きしてしまう
            var others = Directory.GetFiles(EssentialsRoot(), "ShellMenu.json", SearchOption.AllDirectories)
                .Where(p => !p.Contains(@"\bin\") && !p.Contains(@"\obj\") && !p.Contains(@"\EpubImageConverter\"))
                .Select(p => (string)JObject.Parse(File.ReadAllText(p))["clsid"])
                .ToList();
            CollectionAssert.DoesNotContain(others, mine);
        }

        [TestMethod]
        public void Menu_Epub_GetsOpenAndPng_NotToEpub()
        {
            CollectionAssert.AreEqual(new[] { "open", "topng" }, ArgsFor(LoadMenu(), ".epub"));
        }

        [TestMethod]
        public void Menu_ImageBooks_GetOpenAndToEpub()
        {
            JObject menu = LoadMenu();
            foreach (string target in new[] { ".zip", ".cbz", ".png", ".jpg", ".jpeg", ".gif", ".webp" })
            {
                CollectionAssert.AreEqual(new[] { "open", "toepub" }, ArgsFor(menu, target), target);
            }
        }

        [TestMethod]
        public void Menu_Folder_GetsAllThree()
        {
            CollectionAssert.AreEqual(new[] { "open", "topng", "toepub" }, ArgsFor(LoadMenu(), "folder"));
        }

        [TestMethod]
        public void Menu_TargetsAreExtensionsTheToolHandles()
        {
            // メニューを出す拡張子は、ツールが実際に変換できるものだけ
            foreach (JToken item in LoadMenu()["items"])
            {
                foreach (string target in item["target"].Select(t => (string)t).Where(t => t.StartsWith(".")))
                {
                    string file = "x" + target;
                    Assert.IsTrue(EpubConverter.IsEpub(file) || ImageEpubConverter.IsArchive(file) || ImageEpubConverter.IsImage(file), target);
                }
            }
        }

        [TestMethod]
        public void ReadClsid_ReadsTheJson_AndReturnsNullWhenUnreadable()
        {
            Assert.AreEqual((string)LoadMenu()["clsid"], ContextMenuRegistrar.ReadClsid(MenuPath()));
            Assert.IsNull(ContextMenuRegistrar.ReadClsid(Path.Combine(EssentialsRoot(), "none.json")));
        }

        // *******************************************************************************
        // 引数

        [TestMethod]
        public void Parse_NoArgs_IsNormalStart()
        {
            LaunchArguments launch = LaunchArguments.Parse(new string[0]);
            Assert.IsFalse(launch.FromContextMenu);
            Assert.IsFalse(launch.StartsImmediately);
            Assert.AreEqual(0, launch.Paths.Count);
        }

        [TestMethod]
        public void Parse_Verbs_CollectPaths_AndDecideWhetherToStart()
        {
            LaunchArguments open = LaunchArguments.Parse(new[] { "open", @"C:\a.epub", "", @"C:\b" });
            Assert.AreEqual("open", open.Verb);
            CollectionAssert.AreEqual(new[] { @"C:\a.epub", @"C:\b" }, open.Paths);
            Assert.IsFalse(open.StartsImmediately, "「開く」は画面を開くだけ");

            LaunchArguments toEpub = LaunchArguments.Parse(new[] { "toepub", @"C:\x" });
            Assert.IsTrue(toEpub.StartsImmediately);
            Assert.AreEqual(ConvertDirection.ImagesToEpub, toEpub.ResolveDirection());
            LaunchArguments toPng = LaunchArguments.Parse(new[] { "topng", @"C:\x" });
            Assert.IsTrue(toPng.StartsImmediately);
            Assert.AreEqual(ConvertDirection.EpubToImages, toPng.ResolveDirection());
        }

        [TestMethod]
        public void Parse_CommandLineSwitchesAndPlainPaths_AreNotAContextMenuStart()
        {
            // /toepub などのスイッチ・ただのパス・知らない引数は、右クリックからの起動とは見なさない(ApplyCommandLine が受け付ける)
            Assert.IsFalse(LaunchArguments.Parse(new[] { "/toepub", @"C:\a" }).FromContextMenu);
            Assert.IsFalse(LaunchArguments.Parse(new[] { "/autorun" }).FromContextMenu);
            Assert.IsFalse(LaunchArguments.Parse(new[] { @"C:\a.epub" }).FromContextMenu);
            Assert.IsFalse(LaunchArguments.Parse(new[] { "compress", @"C:\a" }).FromContextMenu);
        }

        [TestMethod]
        public void ResolveDirection_Open_DecidesFromFiles()
        {
            Assert.AreEqual(ConvertDirection.EpubToImages, LaunchArguments.Parse(new[] { "open", @"C:\a.epub", @"C:\b.EPUB" }).ResolveDirection());
            Assert.AreEqual(ConvertDirection.ImagesToEpub, LaunchArguments.Parse(new[] { "open", @"C:\a.png" }).ResolveDirection());
            Assert.AreEqual(ConvertDirection.ImagesToEpub, LaunchArguments.Parse(new[] { "open", @"C:\a.cbz" }).ResolveDirection());
            Assert.AreEqual(ConvertDirection.ImagesToEpub, LaunchArguments.Parse(new[] { "open", @"C:\a.zip", @"C:\b.webp" }).ResolveDirection());
            Assert.AreEqual(ConvertDirection.EpubToImages, LaunchArguments.Parse(new[] { "open", @"C:\a.epub", @"C:\b.png" }).ResolveDirection(), "EPUBが混ざっていればEPUB→PNG");
            // フォルダだけなら決められない(前回の向きのまま)
            Assert.IsNull(LaunchArguments.Parse(new[] { "open", Path.GetTempPath() }).ResolveDirection());
        }
    }
}
