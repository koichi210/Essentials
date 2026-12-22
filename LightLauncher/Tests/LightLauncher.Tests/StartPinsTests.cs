using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using Launcher.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LightLauncher.Tests
{
    /// <summary>スタートメニューのピン留めの読み取りと、一括登録の画面</summary>
    [TestClass]
    public class StartPinsTests
    {
        [TestMethod]
        public void Parse_KeepsOrder_SkipsUnknownAndDuplicates()
        {
            List<string> paths = StartPins.Parse(@"{""pinnedList"":[
                {""desktopAppLink"":""%APPDATA%\\Programs\\A.lnk""},
                {""packagedAppId"":""Calc_8wekyb3d8bbwe!App""},
                {""desktopAppId"":""Microsoft.Windows.Explorer""},
                {""secondaryTile"":{""tileId"":""x""}},
                {""folder"":{""pinnedList"":[{""packagedAppId"":""InFolder!App""}]}},
                {""desktopAppLink"":""%appdata%\\Programs\\a.lnk""}]}");

            CollectionAssert.AreEqual(new[]
            {
                @"%APPDATA%\Programs\A.lnk",
                @"shell:AppsFolder\Calc_8wekyb3d8bbwe!App",
                @"shell:AppsFolder\Microsoft.Windows.Explorer",
                @"shell:AppsFolder\InFolder!App",
            }, paths);
        }

        [TestMethod]
        public void Parse_Windows10Xml_ThrowsWithReason()
        {
            Assert.ThrowsException<ConfigException>(() => StartPins.Parse("<LayoutModificationTemplate />"));
        }

        [TestMethod]
        public void Resolve_FindsNames_AndMarksMissing()
        {
            StartPin explorer = StartPins.Resolve(@"shell:AppsFolder\Microsoft.Windows.Explorer");
            Assert.IsFalse(explorer.IsMissing);
            Assert.AreNotEqual("Microsoft.Windows.Explorer", explorer.Name);
            StartPin missing = StartPins.Resolve(@"%APPDATA%\ありません.lnk");
            Assert.IsTrue(missing.IsMissing);
            Assert.AreEqual("ありません", missing.Name);
        }

        [TestMethod]
        public void Normalize_SamePathWrittenDifferently()
        {
            string full = "\"" + Path.Combine(Environment.GetEnvironmentVariable("APPDATA"), "A.lnk") + "\"";
            Assert.AreEqual(StartPins.Normalize(full), StartPins.Normalize(@"%appdata%\a.LNK"));
        }

        [TestMethod]
        public void Dialog_ChecksOnlyNewAndExistingPins()
        {
            Exception failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    ShowDialogAndCheck();
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            Assert.IsNull(failure, failure?.ToString());
        }

        private static void ShowDialogAndCheck()
        {
            var pins = new List<StartPin>
            {
                new StartPin { Name = "新しいアプリ", Path = @"C:\new.lnk" },
                new StartPin { Name = "前に登録したアプリ", Path = @"C:\OLD.lnk" },
                new StartPin { Name = "なくなったアプリ", Path = @"C:\gone.lnk", IsMissing = true },
                new StartPin { Name = "電卓", Path = @"shell:AppsFolder\Calc!App" },
            };
            using var dialog = new StartPinsDialog(() => pins, new[] { @"c:\old.lnk" }, new[] { "ツール" })
            {
                StartPosition = FormStartPosition.Manual,
                Location = new System.Drawing.Point(-5000, -5000),
            };
            dialog.Show();
            DateTime limit = DateTime.UtcNow.AddSeconds(10);
            while (dialog.SelectedPins.Count == 0 && DateTime.UtcNow < limit)
            {
                Application.DoEvents();
                Thread.Sleep(10);
            }
            // 説明用の画面写真(環境変数があるときだけ)
            string shot = Environment.GetEnvironmentVariable("LIGHTLAUNCHER_DOCSHOTS");
            if (!string.IsNullOrEmpty(shot))
            {
                using var bmp = new System.Drawing.Bitmap(dialog.Width, dialog.Height);
                dialog.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, dialog.Width, dialog.Height));
                bmp.Save(Path.Combine(shot, "startpins.png"));
            }
            CollectionAssert.AreEqual(new[] { "新しいアプリ", "電卓" }, dialog.SelectedPins.Select(p => p.Name).ToList());
            Assert.AreEqual("スタートメニュー", dialog.SectionName);
        }
    }
}
