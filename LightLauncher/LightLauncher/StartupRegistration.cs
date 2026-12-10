using System;
using Microsoft.Win32;

namespace LightLauncher
{
    /// <summary>
    /// 「PC 起動時に自動で起動する」。Windows のスタートアップ(HKCU の Run キー)に、窓を出さずに常駐する形(--tray)で登録・解除する。
    /// 登録しているかどうかはレジストリが正(設定ファイルには二重に持たない)。
    /// </summary>
    internal static class StartupRegistration
    {
        public const string DefaultKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        public const string ValueName = "LightLauncher";

        /// <summary>Run キーに書く文字(exe のパスは空白があっても動くよう引用符で囲む)</summary>
        public static string Command(string exePath) => "\"" + exePath + "\" --tray";

        /// <summary>いま動いている exe のフルパス</summary>
        public static string CurrentExePath => Environment.ProcessPath ?? string.Empty;

        public static bool IsRegistered(string keyPath = DefaultKeyPath)
        {
            try
            {
                using RegistryKey key = Registry.CurrentUser.OpenSubKey(keyPath);
                return key?.GetValue(ValueName) is string;
            }
            catch (Exception ex) when (ex is System.Security.SecurityException || ex is UnauthorizedAccessException)
            {
                return false;
            }
        }

        /// <summary>登録する(すでにあれば、いまの exe の場所に書き直す)。できなければ false</summary>
        public static bool Register(string exePath, string keyPath = DefaultKeyPath)
        {
            if (string.IsNullOrEmpty(exePath))
            {
                return false;
            }
            try
            {
                using RegistryKey key = Registry.CurrentUser.CreateSubKey(keyPath);
                key.SetValue(ValueName, Command(exePath), RegistryValueKind.String);
                return true;
            }
            catch (Exception ex) when (ex is System.Security.SecurityException || ex is UnauthorizedAccessException)
            {
                return false;
            }
        }

        /// <summary>解除する(登録されていなくても成功)。できなければ false</summary>
        public static bool Unregister(string keyPath = DefaultKeyPath)
        {
            try
            {
                using RegistryKey key = Registry.CurrentUser.OpenSubKey(keyPath, true);
                key?.DeleteValue(ValueName, false);
                return true;
            }
            catch (Exception ex) when (ex is System.Security.SecurityException || ex is UnauthorizedAccessException)
            {
                return false;
            }
        }

        /// <summary>登録済みで exe の場所が変わっていたら書き直す(フォルダを移した・別の場所へビルドしたとき用)</summary>
        public static void RefreshIfRegistered(string exePath, string keyPath = DefaultKeyPath)
        {
            try
            {
                using RegistryKey key = Registry.CurrentUser.OpenSubKey(keyPath);
                if (key?.GetValue(ValueName) is string current && !string.Equals(current, Command(exePath), StringComparison.OrdinalIgnoreCase))
                {
                    Register(exePath, keyPath);
                }
            }
            catch (Exception ex) when (ex is System.Security.SecurityException || ex is UnauthorizedAccessException)
            {
                // 書き直せないだけ
            }
        }
    }
}
