using System;
using Microsoft.Win32;

namespace ZipTool
{
    /// <summary>
    /// エクスプローラの右クリックメニュー(旧メニュー。Windows 11では「その他のオプションを確認」の中)への登録・解除。
    /// HKEY_CURRENT_USER だけに書くので管理者権限は要らない。
    /// </summary>
    internal static class ContextMenuRegistrar
    {
        internal const string CompressKey = @"Software\Classes\Directory\shell\MiraiZip.Compress";
        internal const string ExtractKey = @"Software\Classes\SystemFileAssociations\.zip\shell\MiraiZip.Extract";

        public static string ExePath
        {
            get { return Environment.ProcessPath; }
        }

        public static bool IsRegistered()
        {
            return RegisteredCommand(CompressKey) != null && RegisteredCommand(ExtractKey) != null;
        }

        /// <summary>登録されているのに、いまのexeの場所と違う(exeを移動した)か</summary>
        public static bool IsRegisteredForOtherPath()
        {
            if (!IsRegistered())
            {
                return false;
            }
            return !string.Equals(RegisteredCommand(CompressKey), BuildCommand("compress", ExePath), StringComparison.OrdinalIgnoreCase)
                || !string.Equals(RegisteredCommand(ExtractKey), BuildCommand("extract", ExePath), StringComparison.OrdinalIgnoreCase);
        }

        public static void Register()
        {
            Write(CompressKey, "zipに圧縮…", BuildCommand("compress", ExePath));
            Write(ExtractKey, "zipを解凍…", BuildCommand("extract", ExePath));
        }

        public static void Unregister()
        {
            Registry.CurrentUser.DeleteSubKeyTree(CompressKey, false);
            Registry.CurrentUser.DeleteSubKeyTree(ExtractKey, false);
        }

        internal static string BuildCommand(string verb, string exePath)
        {
            return "\"" + exePath + "\" " + verb + " \"%1\"";
        }

        private static void Write(string keyPath, string menuText, string command)
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(keyPath))
            {
                key.SetValue(null, menuText);
                key.SetValue("Icon", ExePath + ",0");
            }
            using (RegistryKey cmd = Registry.CurrentUser.CreateSubKey(keyPath + @"\command"))
            {
                cmd.SetValue(null, command);
            }
        }

        private static string RegisteredCommand(string keyPath)
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(keyPath + @"\command"))
            {
                return key == null ? null : key.GetValue(null) as string;
            }
        }
    }
}
