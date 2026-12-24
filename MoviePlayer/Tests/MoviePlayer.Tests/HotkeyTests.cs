using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Input;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MoviePlayer.Tests
{
    [TestClass]
    public class HotkeyTests
    {
        private static PlayerAction? Find(HotkeyMap map, ModifierKeys modifiers, Key key)
        {
            return map.TryFind(new Hotkey(modifiers, key), out PlayerAction action) ? action : (PlayerAction?)null;
        }

        [TestMethod]
        public void 初期値は依頼どおりのキー()
        {
            var map = new HotkeyMap();
            Assert.AreEqual(PlayerAction.SeekForwardShort, Find(map, ModifierKeys.None, Key.Right));
            Assert.AreEqual(PlayerAction.SeekBackShort, Find(map, ModifierKeys.None, Key.Left));
            Assert.AreEqual(PlayerAction.SeekForwardMiddle, Find(map, ModifierKeys.Control, Key.Right));
            Assert.AreEqual(PlayerAction.SeekBackMiddle, Find(map, ModifierKeys.Control, Key.Left));
            Assert.AreEqual(PlayerAction.SeekForwardLong, Find(map, ModifierKeys.Alt, Key.Right));
            Assert.AreEqual(PlayerAction.SeekBackLong, Find(map, ModifierKeys.Alt, Key.Left));
            Assert.AreEqual(PlayerAction.SpeedReset, Find(map, ModifierKeys.None, Key.Z));
            Assert.AreEqual(PlayerAction.SpeedDown, Find(map, ModifierKeys.None, Key.X));
            Assert.AreEqual(PlayerAction.SpeedUp, Find(map, ModifierKeys.None, Key.C));
            Assert.AreEqual(PlayerAction.SaveSnapshot, Find(map, ModifierKeys.Control | ModifierKeys.Shift, Key.C));
            Assert.IsTrue(map.TryFind(Hotkey.FromWheel(ModifierKeys.None, true), out PlayerAction up) && up == PlayerAction.VolumeUp);
            Assert.IsTrue(map.TryFind(Hotkey.FromWheel(ModifierKeys.None, false), out PlayerAction down) && down == PlayerAction.VolumeDown);
        }

        [TestMethod]
        public void 初期値の一覧はすべての操作を含み_同じキーが重なっていない()
        {
            var map = new HotkeyMap();
            CollectionAssert.AreEquivalent(Enum.GetValues(typeof(PlayerAction)).Cast<PlayerAction>().ToList(), HotkeyMap.Actions.ToList());
            List<string> all = map.ToSettings().SelectMany(p => p.Value).ToList();
            Assert.AreEqual(all.Count, all.Distinct().Count(), "重なり: " + string.Join(",", all.GroupBy(x => x).Where(g => g.Count() > 1).Select(g => g.Key)));
            Assert.IsTrue(all.All(x => Hotkey.TryParse(x, out Hotkey key) && key.ToSetting() == x));
            foreach (PlayerAction action in HotkeyMap.Actions)
            {
                Assert.AreNotEqual(action.ToString(), ActionText.Get(action, 10, 30, 300), "日本語の名前がない");
            }
        }

        [TestMethod]
        public void 使用中のキーを割り当てると元の操作からは外れる()
        {
            var map = new HotkeyMap();
            PlayerAction? taken = map.Set(PlayerAction.Mute, 0, new Hotkey(ModifierKeys.None, Key.Space));
            Assert.AreEqual(PlayerAction.PlayPause, taken);
            Assert.AreEqual(PlayerAction.Mute, Find(map, ModifierKeys.None, Key.Space));
            Assert.IsNull(map.Get(PlayerAction.PlayPause, 0));
            Assert.IsNull(Find(map, ModifierKeys.None, Key.M));
        }

        [TestMethod]
        public void 設定を書いて読み直すと同じになり_外したキーは外れたまま()
        {
            string path = Path.Combine(Path.GetTempPath(), "MoviePlayerSettings_" + Guid.NewGuid().ToString("N"), AppSettings.FileName);
            try
            {
                var map = new HotkeyMap();
                map.Set(PlayerAction.Reverse, 0, null);
                map.Set(PlayerAction.Loop, 1, Hotkey.FromWheel(ModifierKeys.Alt, true));
                new AppSettings { SeekShortSeconds = 7, SnapshotFolder = @"C:\画像", Volume = 150, Hotkeys = map.ToSettings() }.Save(path);

                AppSettings loaded = AppSettings.Load(path);
                Assert.AreEqual(7, loaded.SeekShortSeconds);
                Assert.AreEqual(@"C:\画像", loaded.SnapshotFolder);
                Assert.AreEqual(150, loaded.Volume);
                HotkeyMap again = HotkeyMap.FromSettings(loaded.Hotkeys);
                Assert.IsNull(again.Get(PlayerAction.Reverse, 0));
                Assert.AreEqual("Alt+" + Hotkey.WheelUpName, again.Get(PlayerAction.Loop, 1).ToString());
            }
            finally
            {
                Directory.Delete(Path.GetDirectoryName(path), true);
            }
        }

        [TestMethod]
        public void 前の版の設定にはホットキーがないので初期値になる()
        {
            string path = Path.Combine(Path.GetTempPath(), "MoviePlayerOld_" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                File.WriteAllText(path, "{\"Loop\":true,\"Speed\":2.0,\"Volume\":80.0,\"LastFolder\":\"\"}");
                AppSettings loaded = AppSettings.Load(path);
                Assert.AreEqual(10, loaded.SeekShortSeconds);
                Assert.AreEqual(300, loaded.SeekLongSeconds);
                Assert.AreEqual(PlayerAction.PlayPause, Find(HotkeyMap.FromSettings(loaded.Hotkeys), ModifierKeys.None, Key.Space));
            }
            finally
            {
                File.Delete(path);
            }
        }

        [TestMethod]
        public void 設定にない操作の初期値が使用中のキーと重なったら_設定のほうを残す()
        {
            HotkeyMap map = HotkeyMap.FromSettings(new Dictionary<string, List<string>>
            {
                { "Mute", new List<string> { "Z" } },
                { "知らない操作", new List<string> { "Q" } },
                { "Loop", new List<string> { "こわれた文字" } },
            });
            Assert.AreEqual(PlayerAction.Mute, Find(map, ModifierKeys.None, Key.Z));
            Assert.IsNull(map.Get(PlayerAction.SpeedReset, 0));
            Assert.IsNull(map.Get(PlayerAction.Loop, 0));
        }

        [TestMethod]
        public void 秒数の表示と読み取り()
        {
            Assert.AreEqual("10秒", ActionText.Duration(10));
            Assert.AreEqual("5分", ActionText.Duration(300));
            Assert.AreEqual("1分30秒", ActionText.Duration(90));
            Assert.IsTrue(ActionText.TryReadSeconds(" ３０ ", out int s) && s == 30);
            foreach (string bad in new[] { "", "0", "-5", "1.5", "10801", "あ" })
            {
                Assert.IsFalse(ActionText.TryReadSeconds(bad, out s), bad);
            }
        }
    }
}
