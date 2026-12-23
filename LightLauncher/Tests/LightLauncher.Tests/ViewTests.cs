using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LightLauncher.Tests
{
    /// <summary>画面に並べる中身・ドラッグの組み合わせ・ショートカットキー・この PC の設定のテスト</summary>
    [TestClass]
    public class ViewTests
    {
        private static readonly string _testData = Path.Combine(AppContext.BaseDirectory, "TestData");

        private static JsonObject Messy() => (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(_testData, "messy.expected.json")));

        // ---------------------------------------------------------------- メニュー

        [TestMethod]
        public void AppMenu_GroupsSettingsAndConfigFileIntoSubmenus()
        {
            string dir = Path.Combine(Path.GetTempPath(), "LightLauncherTests-" + Guid.NewGuid().ToString("N"));
            using var form = new LauncherForm(new LocalSettings(Path.Combine(dir, "settings.json")));
            foreach (bool withShow in new[] { true, false })
            {
                using ContextMenuStrip menu = form.CreateAppMenu(withShow);
                AssertSubmenu(menu, "設定", "マウスジェスチャー", "ジェスチャーを記録", "ほかの窓を", "起動したら隠す", "ショートカットキー", "PC 起動時", "ダークモード");
                AssertSubmenu(menu, "設定ファイル", "再読み込み", "設定ファイルを開く", "設定ファイルの場所を変更", "この PC の設定を開く");
            }
        }

        // parent の子メニューが heads の順に並び、1段目には残っていないこと
        private static void AssertSubmenu(ContextMenuStrip menu, string parent, params string[] heads)
        {
            ToolStripMenuItem sub = menu.Items.OfType<ToolStripMenuItem>().Single(i => i.Text == parent);
            Assert.AreEqual(heads.Length, sub.DropDownItems.Count, parent);
            for (int i = 0; i < heads.Length; i++)
            {
                StringAssert.StartsWith(sub.DropDownItems[i].Text, heads[i]);
                Assert.IsFalse(menu.Items.Cast<ToolStripItem>().Any(m => m.Text.StartsWith(heads[i])), heads[i] + " は1段目に残っていない");
            }
        }

        // ---------------------------------------------------------------- 並べ方(WPF 版 Launcher・MagicLauncher と同じ)

        [TestMethod]
        public void Build_CirclesSectionsAndItems_LikeTheWpfLauncher()
        {
            List<CircleView> circles = ViewData.Build(Messy(), key => key != "未使用");

            CollectionAssert.AreEqual(new[] { "Main", "Games" }, circles.Select(c => c.Name).ToList());
            Assert.IsTrue(circles[0].IsFirst);
            // 数字だけのタグが先・置き場所が空欄のタグは最初の魔法陣・タグなしは最後
            CollectionAssert.AreEqual(new[] { "1", "ツール", "Web", "色なし", "タグなし" }, circles[0].Sections.Select(s => s.Name).ToList());
            CollectionAssert.AreEqual(new[] { "ゲーム", "未使用" }, circles[1].Sections.Select(s => s.Name).ToList());
            Assert.IsFalse(circles[1].Sections[1].IsExpanded);
            Assert.AreEqual(Color.FromArgb(0x3f, 0x7f, 0xe0).ToArgb(), circles[0].Sections[1].Color.ToArgb());

            // パスの無い項目・文字列の項目は出さない。項目は先頭のタグのセクションへ
            SectionView tools = circles[0].Sections[1];
            CollectionAssert.AreEqual(new[] { "メモ帳" }, tools.Items.Select(i => i.Title).ToList());
            SectionView web = circles[0].Sections[2];
            Assert.AreEqual("example.com", web.Items.Single().Title);
            Assert.AreEqual("🌐🎮", web.Items.Single().Emoji);
            Assert.AreSame(web, web.Items.Single().Section);
            Assert.AreSame(circles[0], web.Circle);
            Assert.AreEqual("Foo", circles[0].Sections[3].Items.Single().Title, "前後の \" を外し、末尾の名前");
            Assert.IsTrue(circles[0].Sections[4].IsUntagged);
            Assert.AreEqual(ViewData.UntaggedKey, circles[0].Sections[4].Key);
        }

        [TestMethod]
        public void Build_EmptyFile_HasOnlyTheFirstCircle()
        {
            List<CircleView> circles = ViewData.Build(new JsonObject { ["items"] = new JsonArray() }, _ => true);
            Assert.AreEqual(1, circles.Count);
            Assert.AreEqual("Launcher", circles[0].Name);
            Assert.AreEqual(0, circles[0].Sections.Count);
        }

        // ---------------------------------------------------------------- ドラッグで落としたときの操作

        [TestMethod]
        public void DropKind_MatchesMagicLauncher()
        {
            List<CircleView> circles = ViewData.Build(Messy(), _ => true);
            CircleView main = circles[0];
            CircleView games = circles[1];
            SectionView tools = main.Sections[1];
            SectionView web = main.Sections[2];
            SectionView untagged = main.Sections[4];
            SectionView game = games.Sections[0];

            Element C(CircleView c) => new Element { Kind = ElementKind.Circle, Circle = c };
            Element S(SectionView s) => new Element { Kind = ElementKind.Section, Circle = s.Circle, Section = s };
            Element I(ItemView i) => new Element { Kind = ElementKind.Item, Circle = i.Section.Circle, Section = i.Section, Item = i };

            Assert.AreEqual(DropKind.SwapCircles, LauncherView.DropKindFor(C(main), C(games)));
            Assert.AreEqual(DropKind.None, LauncherView.DropKindFor(C(main), C(main)));
            Assert.AreEqual(DropKind.SwapSections, LauncherView.DropKindFor(S(tools), S(web)));
            Assert.AreEqual(DropKind.SwapSections, LauncherView.DropKindFor(S(tools), S(game)), "別の魔法陣のセクションとも入れ替えられる");
            Assert.AreEqual(DropKind.None, LauncherView.DropKindFor(S(tools), S(untagged)), "タグなしは動かせない");
            Assert.AreEqual(DropKind.None, LauncherView.DropKindFor(S(untagged), S(tools)));
            Assert.AreEqual(DropKind.MoveSection, LauncherView.DropKindFor(S(tools), C(games)));
            Assert.AreEqual(DropKind.None, LauncherView.DropKindFor(S(tools), C(main)), "もうその魔法陣にいる");
            Assert.AreEqual(DropKind.None, LauncherView.DropKindFor(I(tools.Items[0]), I(web.Items[0])), "先頭のタグが違う項目どうしは入れ替えない");
            Assert.AreEqual(DropKind.None, LauncherView.DropKindFor(I(tools.Items[0]), S(web)));
            Assert.AreEqual(DropKind.None, LauncherView.DropKindFor(C(main), null));
        }

        [TestMethod]
        public void View_LaysOutEverything_AndEmptySpaceIsNotHittable()
        {
            using var view = new LauncherView { Size = new Size(420, 600), Font = new Font("Yu Gothic UI", 9.75F) };
            view.SetContent(ViewData.Build(Messy(), _ => true), "📄 launcher.json", @"C:\x\launcher.json", null);

            using var bmp = new Bitmap(view.Width, view.Height);
            view.DrawToBitmap(bmp, new Rectangle(Point.Empty, view.Size));
            string snapshotDir = Environment.GetEnvironmentVariable("LIGHTLAUNCHER_SNAPSHOT");
            if (!string.IsNullOrEmpty(snapshotDir))
            {
                Directory.CreateDirectory(snapshotDir);
                bmp.Save(Path.Combine(snapshotDir, "view.png"));
            }

            Assert.IsNull(view.HitTest(new Point(view.Width - 30, view.Height - 10)), "右下の余白は何もない所");
            Element menu = view.HitTest(new Point(view.Width - 20, 12));
            Assert.AreEqual(ElementKind.MenuButton, menu?.Kind);
        }

        [TestMethod]
        public void Search_MatchesAllWords_IgnoringCase()
        {
            var item = new ItemView { Title = "Yahoo ニュース", Name = "Yahoo ニュース", Note = "相模原", Path = "https://example.com" };
            Assert.IsTrue(LauncherView.Matches(item, ""));
            Assert.IsTrue(LauncherView.Matches(item, "yahoo"));
            Assert.IsTrue(LauncherView.Matches(item, "yahoo 相模原"), "空白で区切った言葉はすべて入っていれば合う");
            Assert.IsFalse(LauncherView.Matches(item, "yahoo google"));
        }

        [TestMethod]
        public void Search_PullDown_ListsMatches_AndArrowKeysChooseWhatToLaunch()
        {
            using var view = new LauncherView { Size = new Size(420, 600), Font = new Font("Yu Gothic UI", 9.75F) };
            view.SetContent(ViewData.Build(Messy(), _ => true), "📄 launcher.json", @"C:\x\launcher.json", null);
            var launched = new List<(ItemView Item, bool Keep)>();
            view.ItemActivated += (item, keep) => launched.Add((item, keep));

            Assert.AreEqual(0, view.Suggestions.Count, "検索欄が空ならプルダウンは出さない");
            Assert.IsFalse(view.ActivateSuggestion(false));

            view.SetSearchText("o");
            IReadOnlyList<ItemView> all = view.Suggestions;
            Assert.IsTrue(all.Count >= 2, "「o」に合う項目が複数ある");
            Assert.IsTrue(all.All(i => LauncherView.Matches(i, "o")));
            Assert.AreSame(all[0], view.SelectedSuggestion, "出した直後は先頭が選ばれている");

            view.MoveSuggestion(1);
            Assert.AreSame(all[1], view.SelectedSuggestion);
            view.MoveSuggestion(-5);
            Assert.AreSame(all[0], view.SelectedSuggestion, "上の端で止まる");
            view.MoveSuggestion(1000);
            Assert.AreSame(all[all.Count - 1], view.SelectedSuggestion, "下の端で止まる");

            view.MoveSuggestion(-(all.Count - 2));
            Assert.IsTrue(view.ActivateSuggestion(true));
            Assert.AreSame(all[1], launched[0].Item);
            Assert.IsTrue(launched[0].Keep);

            view.SetSearchText("zzzzzz-no-match");
            Assert.AreEqual(0, view.Suggestions.Count);
            view.SetSearchText("");
            Assert.AreEqual(0, view.Suggestions.Count);
        }

        // ---------------------------------------------------------------- ショートカットキー

        [TestMethod]
        public void Hotkey_PressedKeys_AreWrittenSoTheyCanBeParsed()
        {
            Assert.AreEqual("Ctrl+Alt+Space", HotkeyDialog.Format(Keys.Control | Keys.Alt | Keys.Space, false));
            Assert.AreEqual("Ctrl+Shift+F12", HotkeyDialog.Format(Keys.Shift | Keys.Control | Keys.F12, false));
            Assert.AreEqual("Win+L", HotkeyDialog.Format(Keys.L, true));
            Assert.AreEqual("Alt+1", HotkeyDialog.Format(Keys.Alt | Keys.D1, false));
            Assert.AreEqual("Ctrl+Alt+", HotkeyDialog.Format(Keys.Control | Keys.Alt | Keys.Menu, false), "修飾キーだけの間は途中の形");
            Assert.AreEqual("", HotkeyDialog.Format(Keys.A, false), "修飾キーなしは使わない");
            foreach (Keys keys in new[] { Keys.Control | Keys.Alt | Keys.Space, Keys.Control | Keys.OemSemicolon, Keys.Alt | Keys.Shift | Keys.NumPad5, Keys.Control | Keys.Oemcomma })
            {
                string text = HotkeyDialog.Format(keys, false);
                Assert.IsTrue(LauncherForm.TryParseHotkey(text, out _, out uint key), text);
                Assert.AreEqual((uint)(keys & Keys.KeyCode), key, text);
            }
        }

        [TestMethod]
        public void HotkeyDialog_TakesPressedKeys_AndAppliesOnOk()
        {
            string applied = null;
            using var dialog = new HotkeyDialog("Ctrl+Alt+Space", text =>
            {
                applied = text;
                return text == "Ctrl+Alt+B" ? "ほかのアプリが使っています" : null;
            });
            var box = (TextBox)typeof(HotkeyDialog).GetField("_box", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(dialog);
            System.Reflection.MethodInfo press = box.GetType().GetMethod("ProcessCmdKey", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            string Press(Keys keys)
            {
                var msg = new Message();
                Assert.IsTrue((bool)press.Invoke(box, new object[] { msg, keys }), "押したキーは欄が受け取る");
                return box.Text;
            }

            Assert.AreEqual("Ctrl+Alt+Space", box.Text);
            Assert.AreEqual("Ctrl+Shift+", Press(Keys.Control | Keys.Shift | Keys.ShiftKey), "修飾キーだけの間は途中の形");
            Assert.AreEqual("Ctrl+Shift+K", Press(Keys.Control | Keys.Shift | Keys.K));
            Assert.AreEqual("Ctrl+Shift+K", Press(Keys.K), "修飾キーなしでは変わらない");
            Assert.IsNull(dialog.Result);
        }

        [TestMethod]
        public void Hotkey_IsParsed()
        {
            Assert.IsTrue(LauncherForm.TryParseHotkey("Ctrl+Alt+Space", out uint mods, out uint key));
            Assert.AreEqual(Native.MOD_CONTROL | Native.MOD_ALT, mods);
            Assert.AreEqual((uint)Keys.Space, key);
            Assert.IsTrue(LauncherForm.TryParseHotkey(" win + shift + L ", out mods, out key));
            Assert.AreEqual(Native.MOD_WIN | Native.MOD_SHIFT, mods);
            Assert.AreEqual((uint)Keys.L, key);

            Assert.IsFalse(LauncherForm.TryParseHotkey("", out _, out _));
            Assert.IsFalse(LauncherForm.TryParseHotkey("Space", out _, out _), "修飾キーなしは使わない");
            Assert.IsFalse(LauncherForm.TryParseHotkey("Ctrl+Alt", out _, out _));
            Assert.IsFalse(LauncherForm.TryParseHotkey("Ctrl+A+B", out _, out _));
            Assert.IsFalse(LauncherForm.TryParseHotkey("Ctrl+NoSuchKey", out _, out _));
        }

        // ---------------------------------------------------------------- この PC の設定

        [TestMethod]
        public void LocalSettings_DefaultsAreWritten_UnknownValuesKept_AndCollapsedRemembered()
        {
            string dir = Path.Combine(Path.GetTempPath(), "LightLauncherTests_" + Guid.NewGuid().ToString("N"));
            string file = Path.Combine(dir, "settings.json");
            try
            {
                var settings = new LocalSettings(file);
                Assert.IsTrue(settings.Gesture);
                Assert.AreEqual(LocalSettings.DefaultHotkey, settings.Hotkey);
                settings.WriteDefaultsIfMissing();
                Assert.IsTrue(File.Exists(file));

                // 手で書き足した値・除外するアプリ
                JsonObject json = (JsonObject)JsonNode.Parse(File.ReadAllText(file));
                json["mine"] = "残す";
                json["gestureExcludeProcesses"] = new JsonArray("game.exe", " ", "game.exe");
                json["hotkey"] = "";
                File.WriteAllText(file, json.ToJsonString());

                settings = new LocalSettings(file);
                CollectionAssert.AreEqual(new[] { "game.exe" }, settings.GestureExcludeProcesses);
                Assert.AreEqual("", settings.Hotkey, "空ならショートカットキーを使わない");
                settings.SetExpanded("Web", false);
                settings.SetExpanded(ViewData.UntaggedKey, false);
                settings.Rename("Web", "ウェブ");
                settings.Gesture = false;

                settings = new LocalSettings(file);
                Assert.IsTrue(settings.IsExpanded("Web"));
                Assert.IsFalse(settings.IsExpanded("ウェブ"));
                Assert.IsFalse(settings.IsExpanded(ViewData.UntaggedKey));
                Assert.IsFalse(settings.Gesture);
                Assert.AreEqual("残す", (string)JsonNode.Parse(File.ReadAllText(file))["mine"]);
            }
            finally
            {
                if (Directory.Exists(dir))
                {
                    Directory.Delete(dir, true);
                }
            }
        }
    }
}
