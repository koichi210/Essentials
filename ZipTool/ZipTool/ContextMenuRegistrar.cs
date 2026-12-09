using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace ZipTool
{
    /// <summary>
    /// エクスプローラへの登録(どちらも HKEY_CURRENT_USER だけに書くので管理者権限は要らない)。
    /// ①右クリックメニュー(旧メニュー。Windows 11では「その他のオプションを確認」の中)
    /// ②zip・rar をダブルクリックしたときに ZipTool のビューアで開く関連付けの候補
    /// </summary>
    internal static class ContextMenuRegistrar
    {
        internal const string CompressKey = @"Software\Classes\Directory\shell\MiraiZip.Compress";
        internal const string ExtractZipKey = @"Software\Classes\SystemFileAssociations\.zip\shell\MiraiZip.Extract";
        internal const string ExtractRarKey = @"Software\Classes\SystemFileAssociations\.rar\shell\MiraiZip.Extract";

        // どのツールのメニューか分かるように、名前に ZipTool を入れる
        internal const string CompressText = "ZipToolを使って圧縮";
        internal const string ExtractText = "ZipToolを使って解凍";

        internal const string ProgId = "ZipTool.Archive";
        private const string ProgIdKey = @"Software\Classes\" + ProgId;
        private const string CapabilitiesKey = @"Software\ZipTool\Capabilities";
        private const string RegisteredAppsKey = @"Software\RegisteredApplications";
        private static readonly string[] ArchiveExtensions = { ".zip", ".rar" };

        public static string ExePath
        {
            get { return Environment.ProcessPath; }
        }

        // *******************************************************************************
        // 右クリックメニュー

        public static bool IsRegistered()
        {
            return RegisteredCommand(CompressKey) != null && RegisteredCommand(ExtractZipKey) != null;
        }

        /// <summary>登録されているexe(右クリックで起動するもの)。登録が無ければ null</summary>
        public static string RegisteredExe()
        {
            string command = RegisteredCommand(CompressKey);
            if (string.IsNullOrEmpty(command) || command[0] != '"')
            {
                return null;
            }
            int end = command.IndexOf('"', 1);
            return end < 0 ? null : command.Substring(1, end - 1);
        }

        /// <summary>
        /// 登録しなおしが要るか。登録先のexeが無くなった(移動・削除した)、メニューの名前が古い、後から増えた項目(rar)が足りない、のとき。
        /// 別の場所にある同じツールのexeを起動しただけでは、登録先を奪わない(登録先を変えたいときはチェックを入れ直す)。
        /// </summary>
        public static bool NeedsRefresh()
        {
            string exe = RegisteredExe();
            if (exe == null)
            {
                return false;
            }
            return !File.Exists(exe)
                || !string.Equals(RegisteredCommand(CompressKey), BuildCommand("compress", exe), StringComparison.OrdinalIgnoreCase)
                || !string.Equals(RegisteredCommand(ExtractZipKey), BuildCommand("extract", exe), StringComparison.OrdinalIgnoreCase)
                || !string.Equals(RegisteredCommand(ExtractRarKey), BuildCommand("extract", exe), StringComparison.OrdinalIgnoreCase)
                || RegisteredText(CompressKey) != CompressText
                || RegisteredText(ExtractZipKey) != ExtractText
                || RegisteredText(ExtractRarKey) != ExtractText;
        }

        /// <summary>NeedsRefresh のときの登録しなおし。登録先のexeがまだあればそのまま、無ければいま動いているexeへ</summary>
        public static void Refresh()
        {
            string exe = RegisteredExe();
            Register(exe != null && File.Exists(exe) ? exe : ExePath);
        }

        /// <summary>いま動いているexeを右クリックメニューに登録する</summary>
        public static void Register()
        {
            Register(ExePath);
        }

        private static void Register(string exePath)
        {
            Write(CompressKey, CompressText, BuildCommand("compress", exePath), exePath);
            Write(ExtractZipKey, ExtractText, BuildCommand("extract", exePath), exePath);
            Write(ExtractRarKey, ExtractText, BuildCommand("extract", exePath), exePath);
        }

        public static void Unregister()
        {
            Registry.CurrentUser.DeleteSubKeyTree(CompressKey, false);
            Registry.CurrentUser.DeleteSubKeyTree(ExtractZipKey, false);
            Registry.CurrentUser.DeleteSubKeyTree(ExtractRarKey, false);
        }

        internal static string BuildCommand(string verb, string exePath)
        {
            return "\"" + exePath + "\" " + verb + " \"%1\"";
        }

        private static void Write(string keyPath, string menuText, string command, string exePath)
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(keyPath))
            {
                key.SetValue(null, menuText);
                key.SetValue("Icon", exePath + ",0");
            }
            using (RegistryKey cmd = Registry.CurrentUser.CreateSubKey(keyPath + @"\command"))
            {
                cmd.SetValue(null, command);
            }
        }

        private static string RegisteredText(string keyPath)
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(keyPath))
            {
                return key == null ? null : key.GetValue(null) as string;
            }
        }

        private static string RegisteredCommand(string keyPath)
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(keyPath + @"\command"))
            {
                return key == null ? null : key.GetValue(null) as string;
            }
        }

        // *******************************************************************************
        // zip・rar のダブルクリック(ビューアで開く)
        //
        // Windows は「どのアプリで開くか」の最終決定をユーザー本人の操作に限っていて、プログラムから既定のアプリを
        // 勝手に書き換えることはできない(書き換えても無効にされる)。そこで、ここでは
        // 「ZipTool を候補として登録する」までを行い、既定にする操作は「既定のアプリ」の設定画面で1回だけしてもらう。

        public static bool IsAssociationRegistered()
        {
            return AssociationCommand() != null;
        }

        /// <summary>関連付けの登録先exeが無くなったときだけ、登録しなおす(右クリックと同じ考え方)</summary>
        public static bool AssociationNeedsRefresh()
        {
            string exe = AssociationExe();
            return exe != null && !File.Exists(exe);
        }

        private static string AssociationExe()
        {
            string command = AssociationCommand();
            if (string.IsNullOrEmpty(command) || command[0] != '"')
            {
                return null;
            }
            int end = command.IndexOf('"', 1);
            return end < 0 ? null : command.Substring(1, end - 1);
        }

        public static void RegisterAssociation()
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(ProgIdKey))
            {
                key.SetValue(null, "ZipTool アーカイブ");
            }
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(ProgIdKey + @"\DefaultIcon"))
            {
                key.SetValue(null, ExePath + ",0");
            }
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(ProgIdKey + @"\shell\open\command"))
            {
                key.SetValue(null, BuildOpenCommand(ExePath));
            }

            // 「このアプリで開く」の候補に並べる
            foreach (string ext in ArchiveExtensions)
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + ext + @"\OpenWithProgids"))
                {
                    key.SetValue(ProgId, new byte[0], RegistryValueKind.None);
                }
            }

            // 「設定 > アプリ > 既定のアプリ」の一覧に ZipTool を出す
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(CapabilitiesKey))
            {
                key.SetValue("ApplicationName", "ZipTool");
                key.SetValue("ApplicationDescription", "zip・rar の中身を見る、取り出す、zip の名前を変える");
            }
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(CapabilitiesKey + @"\FileAssociations"))
            {
                foreach (string ext in ArchiveExtensions)
                {
                    key.SetValue(ext, ProgId);
                }
            }
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RegisteredAppsKey))
            {
                key.SetValue("ZipTool", CapabilitiesKey);
            }
            NotifyAssociationChanged();
        }

        public static void UnregisterAssociation()
        {
            foreach (string ext in ArchiveExtensions)
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Classes\" + ext + @"\OpenWithProgids", true))
                {
                    if (key != null)
                    {
                        key.DeleteValue(ProgId, false);
                    }
                }
            }
            Registry.CurrentUser.DeleteSubKeyTree(ProgIdKey, false);
            Registry.CurrentUser.DeleteSubKeyTree(@"Software\ZipTool", false);
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RegisteredAppsKey, true))
            {
                if (key != null)
                {
                    key.DeleteValue("ZipTool", false);
                }
            }
            NotifyAssociationChanged();
        }

        /// <summary>Windowsの「既定のアプリ」設定画面を開く(ZipToolを既定にする操作はここで本人にしてもらう)</summary>
        public static void OpenDefaultAppsSettings()
        {
            Process.Start(new ProcessStartInfo("ms-settings:defaultapps") { UseShellExecute = true });
        }

        internal static string BuildOpenCommand(string exePath)
        {
            return "\"" + exePath + "\" \"%1\"";
        }

        private static string AssociationCommand()
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(ProgIdKey + @"\shell\open\command"))
            {
                return key == null ? null : key.GetValue(null) as string;
            }
        }

        [DllImport("shell32.dll")]
        private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

        private static void NotifyAssociationChanged()
        {
            const int AssocChanged = 0x08000000;
            SHChangeNotify(AssocChanged, 0, IntPtr.Zero, IntPtr.Zero);
        }
    }
}
