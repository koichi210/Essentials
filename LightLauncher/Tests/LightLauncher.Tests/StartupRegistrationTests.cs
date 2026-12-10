using System;
using Microsoft.Win32;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LightLauncher.Tests
{
    /// <summary>PC 起動時の自動起動(Run キー)。本物の Run キーは触らず、テスト用のキーで確かめる</summary>
    [TestClass]
    public class StartupRegistrationTests
    {
        private static readonly string _key = @"Software\LightLauncherTests\" + Guid.NewGuid().ToString("N");

        [TestCleanup]
        public void Cleanup()
        {
            Registry.CurrentUser.DeleteSubKeyTree(@"Software\LightLauncherTests", false);
        }

        [TestMethod]
        public void Command_QuotesPathAndAddsTrayOption()
        {
            Assert.AreEqual("\"C:\\Program Files\\L\\LightLauncher.exe\" --tray", StartupRegistration.Command(@"C:\Program Files\L\LightLauncher.exe"));
        }

        [TestMethod]
        public void RegisterAndUnregister_RoundTrip()
        {
            Assert.IsFalse(StartupRegistration.IsRegistered(_key));
            Assert.IsTrue(StartupRegistration.Register(@"D:\a\LightLauncher.exe", _key));
            Assert.IsTrue(StartupRegistration.IsRegistered(_key));
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(_key))
            {
                Assert.AreEqual("\"D:\\a\\LightLauncher.exe\" --tray", key.GetValue(StartupRegistration.ValueName));
            }
            Assert.IsTrue(StartupRegistration.Unregister(_key));
            Assert.IsFalse(StartupRegistration.IsRegistered(_key));
            Assert.IsTrue(StartupRegistration.Unregister(_key)); // 登録されていなくても成功
        }

        [TestMethod]
        public void Refresh_RewritesOnlyWhenRegisteredAndMoved()
        {
            StartupRegistration.RefreshIfRegistered(@"D:\b\LightLauncher.exe", _key);
            Assert.IsFalse(StartupRegistration.IsRegistered(_key), "登録していないなら勝手に登録しない");

            StartupRegistration.Register(@"D:\a\LightLauncher.exe", _key);
            StartupRegistration.RefreshIfRegistered(@"D:\b\LightLauncher.exe", _key);
            using RegistryKey key = Registry.CurrentUser.OpenSubKey(_key);
            Assert.AreEqual("\"D:\\b\\LightLauncher.exe\" --tray", key.GetValue(StartupRegistration.ValueName));
        }
    }
}
