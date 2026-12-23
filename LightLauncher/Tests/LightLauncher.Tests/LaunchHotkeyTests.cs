using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LightLauncher.Tests
{
    /// <summary>ホットキー(キーで exe・bat を起動する)のテスト。ふだん使わない F21〜F23 で本当に登録する</summary>
    [TestClass]
    public class LaunchHotkeyTests
    {
        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

        [TestMethod]
        public void DigitKeys_AreShownAndReadAsDigits()
        {
            Assert.AreEqual("Ctrl+Alt+1", HotkeyDialog.Format(Keys.Control | Keys.Alt | Keys.D1, false));
            Assert.IsTrue(LauncherForm.TryParseHotkey("Ctrl+Alt+1", out _, out uint key));
            Assert.AreEqual((uint)Keys.D1, key);
            Assert.IsTrue(LaunchHotkeys.SameKey("Ctrl+Alt+D1", "Ctrl+Alt+1"), "前の書き方も読める");
            Assert.IsFalse(LauncherForm.TryParseHotkey("Ctrl+Alt+12", out _, out _));
        }

        [TestMethod]
        public void SavedHotkeys_AreRegistered_AndRunTheBatInItsFolder()
        {
            string dir = Path.Combine(Path.GetTempPath(), "LightLauncherTests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string file = Path.Combine(dir, "settings.json");
                string bat = Path.Combine(dir, "test 1.bat");
                File.WriteAllText(bat, "@echo ok> done.txt\r\n@exit\r\n");
                var items = new[]
                {
                    new LaunchHotkey("Ctrl+Alt+Shift+F23", bat),
                    new LaunchHotkey("Ctrl+Alt+Shift+F22", Path.Combine(dir, "無い.exe")),
                    new LaunchHotkey("読めない", "a.exe"),
                };
                new LocalSettings(file) { Hotkey = "" }.LaunchHotkeys = items;
                var settings = new LocalSettings(file);
                CollectionAssert.AreEqual(items, settings.LaunchHotkeys.ToArray());

                using var form = new LauncherForm(settings);
                string failed = null;
                form.LaunchHotkeyFailed += text => failed = text;
                IntPtr handle = form.Handle;
                CollectionAssert.AreEqual(new[] { items[2] }, form.UnavailableLaunchHotkeys.ToArray());

                SendMessage(handle, Native.WM_HOTKEY, (IntPtr)100, IntPtr.Zero);
                string done = Path.Combine(dir, "done.txt");
                for (int i = 0; i < 100 && !File.Exists(done); i++)
                {
                    Thread.Sleep(100);
                }
                Assert.IsTrue(File.Exists(done), "bat が自分のフォルダで動いた");
                Assert.IsNull(failed);

                SendMessage(handle, Native.WM_HOTKEY, (IntPtr)101, IntPtr.Zero);
                StringAssert.Contains(failed, "Ctrl+Alt+Shift+F22 で起動できませんでした");

                // 登録中のキーは、ほかからは取れない = システム全体で効いている
                using var other = new Form();
                var none = Array.Empty<LaunchHotkey>();
                StringAssert.Contains(LaunchHotkeys.Check(other.Handle, "Shift+Ctrl+Alt+F23", none, ""), "ほかのアプリか Windows");
                Assert.IsNull(LaunchHotkeys.Check(other.Handle, "Ctrl+Alt+Shift+F21", items, ""));
                StringAssert.Contains(LaunchHotkeys.Check(other.Handle, "Shift+Ctrl+Alt+F23", items, ""), "test 1.bat");
                StringAssert.Contains(LaunchHotkeys.Check(other.Handle, "Ctrl+Alt+Space", items, "Ctrl+Alt+Space"), "出すショートカットキー");
                Assert.IsNotNull(LaunchHotkeys.Check(other.Handle, "", items, ""));
            }
            finally
            {
                for (int i = 0; i < 20 && Directory.Exists(dir); i++)
                {
                    try
                    {
                        Directory.Delete(dir, true);
                    }
                    catch (IOException)
                    {
                        Thread.Sleep(100); // cmd.exe がまだ作業フォルダを使っている
                    }
                }
            }
        }
    }
}
