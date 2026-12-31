using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;

namespace ImageWebpConverter.Tests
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
                if (Directory.Exists(Path.Combine(folder, "ShellMenu")) && Directory.Exists(Path.Combine(folder, "ImageWebpConverter")))
                {
                    return folder;
                }
                folder = Path.GetDirectoryName(folder);
            }
            throw new InvalidOperationException("Essentials のフォルダが見つかりません");
        }

        private static JObject LoadMenu()
        {
            return JObject.Parse(File.ReadAllText(Path.Combine(EssentialsRoot(), "ImageWebpConverter", "ImageWebpConverter", "ShellMenu.json")));
        }

        private static List<JToken> ItemsFor(JObject menu, string target)
        {
            return menu["items"].Where(i => i["target"].Select(t => (string)t).Contains(target)).ToList();
        }

        private static string[] ArgsFor(JObject menu, string target)
        {
            return ItemsFor(menu, target).Select(i => (string)i["args"]).ToArray();
        }

        [TestMethod]
        public void Menu_ExeAndArgs_MatchWhatTheAppUnderstands()
        {
            JObject menu = LoadMenu();
            Assert.AreEqual("ImageWebpConverter.exe", (string)menu["exe"]);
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
                .Where(p => !p.Contains(@"\bin\") && !p.Contains(@"\obj\") && !p.Contains(@"\ImageWebpConverter\"))
                .Select(p => (string)JObject.Parse(File.ReadAllText(p))["clsid"])
                .ToList();
            CollectionAssert.DoesNotContain(others, mine);
        }

        [TestMethod]
        public void Menu_Clsid_SortsBetweenZipToolAndEpubImageConverter()
        {
            // エクスプローラは登録キー名(clsid)の順にメニューを並べる
            Func<string, string> clsidOf = tool =>
                (string)JObject.Parse(File.ReadAllText(Path.Combine(EssentialsRoot(), tool, tool, "ShellMenu.json")))["clsid"];
            string mine = (string)LoadMenu()["clsid"];
            Assert.IsTrue(string.CompareOrdinal(clsidOf("ZipTool"), mine) < 0, mine);
            Assert.IsTrue(string.CompareOrdinal(mine, clsidOf("EpubImageConverter")) < 0, mine);
        }

        [TestMethod]
        public void LegacyKeys_CoverEveryTargetOfTheMenu_AndNotTheCurrentClsid()
        {
            JObject menu = LoadMenu();
            string current = ((string)menu["clsid"]).Trim('{', '}');
            foreach (string target in menu["items"].SelectMany(i => i["target"]).Select(t => (string)t).Distinct())
            {
                string place = target == "folder" ? @"\Directory\" : @"\" + target + @"\";
                Assert.IsTrue(ContextMenuRegistrar.LegacyKeys.Any(k => k.Contains(place)), target);
            }
            Assert.IsFalse(ContextMenuRegistrar.LegacyKeys.Any(k => k.Contains(current)));
        }

        [TestMethod]
        public void Menu_FolderAndZip_GetOpenWebpAndPng()
        {
            JObject menu = LoadMenu();
            foreach (string target in new[] { "folder", ".zip" })
            {
                CollectionAssert.AreEqual(new[] { "open", "towebp", "topng" }, ArgsFor(menu, target), target);
            }
        }

        [TestMethod]
        public void Menu_Images_GetOnlyTheDirectionThatMakesSense()
        {
            JObject menu = LoadMenu();
            foreach (string target in new[] { ".png", ".jpg", ".jpeg" })
            {
                CollectionAssert.AreEqual(new[] { "open", "towebp" }, ArgsFor(menu, target), target);
            }
            CollectionAssert.AreEqual(new[] { "open", "topng" }, ArgsFor(menu, ".webp"));
        }

        [TestMethod]
        public void ReadClsid_ReadsTheJson_AndReturnsNullWhenUnreadable()
        {
            string jsonPath = Path.Combine(EssentialsRoot(), "ImageWebpConverter", "ImageWebpConverter", "ShellMenu.json");
            Assert.AreEqual((string)LoadMenu()["clsid"], ContextMenuRegistrar.ReadClsid(jsonPath));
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
            LaunchArguments open = LaunchArguments.Parse(new[] { "open", @"C:\a.png", "", @"C:\b" });
            Assert.AreEqual("open", open.Verb);
            CollectionAssert.AreEqual(new[] { @"C:\a.png", @"C:\b" }, open.Paths);
            Assert.IsFalse(open.StartsImmediately, "「開く」は画面を開くだけ");

            LaunchArguments toWebp = LaunchArguments.Parse(new[] { "towebp", @"C:\x" });
            Assert.IsTrue(toWebp.StartsImmediately);
            Assert.AreEqual(ConvertMode.ToWebp, toWebp.ResolveMode());
            Assert.AreEqual(ConvertMode.ToPng, LaunchArguments.Parse(new[] { "topng", @"C:\x" }).ResolveMode());
        }

        [TestMethod]
        public void Parse_UnknownFirstArg_IsNotAContextMenuStart()
        {
            // 知らない引数・ただのパスは、右クリックからの起動とは見なさない
            Assert.IsFalse(LaunchArguments.Parse(new[] { @"C:\a.png" }).FromContextMenu);
            Assert.IsFalse(LaunchArguments.Parse(new[] { "compress", @"C:\a" }).FromContextMenu);
        }

        [TestMethod]
        public void ResolveMode_Open_DecidesFromFiles()
        {
            Assert.AreEqual(ConvertMode.ToPng, LaunchArguments.Parse(new[] { "open", @"C:\a.webp", @"C:\b.WEBP" }).ResolveMode());
            Assert.AreEqual(ConvertMode.ToWebp, LaunchArguments.Parse(new[] { "open", @"C:\a.png" }).ResolveMode());
            Assert.AreEqual(ConvertMode.ToWebp, LaunchArguments.Parse(new[] { "open", @"C:\a.webp", @"C:\b.jpg" }).ResolveMode(), "PNG/JPEGが混ざっていればWebPへ");
            // フォルダ・zip だけなら決められない(前回の設定のまま)
            Assert.IsNull(LaunchArguments.Parse(new[] { "open", @"C:\book.zip", Path.GetTempPath() }).ResolveMode());
        }
    }
}
