using System;
using System.IO;
using Microsoft.Win32;

namespace ZipTool
{
    /// <summary>
    /// エクスプローラの右クリックメニュー(旧メニュー。Windows 11では「その他のオプションを確認」の中)への登録・解除。
    /// HKEY_CURRENT_USER だけに書くので管理者権限は要らない。
    /// (zip・rar のダブルクリックで開くアプリの指定は、Windows の「既定のアプリ」「プログラムから開く」で行う)
    /// </summary>
    internal static class ContextMenuRegistrar
    {
        internal const string CompressKey = @"Software\Classes\Directory\shell\MiraiZip.Compress";
        internal const string ExtractZipKey = @"Software\Classes\SystemFileAssociations\.zip\shell\MiraiZip.Extract";
        internal const string ExtractRarKey = @"Software\Classes\SystemFileAssociations\.rar\shell\MiraiZip.Extract";
        // 「ここに解凍」。メニューは項目名(キー名)の順に並ぶので、MiraiZip.Extract の次(下)に出る
        internal const string ExtractHereZipKey = @"Software\Classes\SystemFileAssociations\.zip\shell\MiraiZip.ExtractHere";
        internal const string ExtractHereRarKey = @"Software\Classes\SystemFileAssociations\.rar\shell\MiraiZip.ExtractHere";

        // 「個別に圧縮」「まとめて1ファイルに圧縮」。設定画面を挟まず、保存済みの圧縮率・場所で、すぐ圧縮する。
        // 項目名の順に並ぶので、MiraiZip.Compress の次(下)に、個別→まとめての順で出る
        internal const string CompressEachKey = @"Software\Classes\Directory\shell\MiraiZip.Compress1Each";
        internal const string CompressBundleKey = @"Software\Classes\Directory\shell\MiraiZip.Compress2Bundle";
        internal const string CompressEachText = "個別に圧縮";
        internal const string CompressBundleText = "まとめて1ファイルに圧縮";

        // どのツールのメニューか分かるように、名前に ZipTool を入れる
        internal const string CompressText = "ZipToolを使って圧縮";
        internal const string ExtractText = "ZipToolを使って解凍";
        internal const string ExtractHereText = "ここに解凍";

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
                || RegisteredText(ExtractRarKey) != ExtractText
                || !string.Equals(RegisteredCommand(ExtractHereZipKey), BuildCommand("extracthere", exe), StringComparison.OrdinalIgnoreCase)
                || !string.Equals(RegisteredCommand(ExtractHereRarKey), BuildCommand("extracthere", exe), StringComparison.OrdinalIgnoreCase)
                || RegisteredText(ExtractHereZipKey) != ExtractHereText
                || RegisteredText(ExtractHereRarKey) != ExtractHereText
                || !string.Equals(RegisteredCommand(CompressEachKey), BuildCommand("compresseach", exe), StringComparison.OrdinalIgnoreCase)
                || !string.Equals(RegisteredCommand(CompressBundleKey), BuildCommand("compressbundle", exe), StringComparison.OrdinalIgnoreCase)
                || RegisteredText(CompressEachKey) != CompressEachText
                || RegisteredText(CompressBundleKey) != CompressBundleText;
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
            Write(ExtractHereZipKey, ExtractHereText, BuildCommand("extracthere", exePath), exePath);
            Write(ExtractHereRarKey, ExtractHereText, BuildCommand("extracthere", exePath), exePath);
            Write(CompressEachKey, CompressEachText, BuildCommand("compresseach", exePath), exePath);
            Write(CompressBundleKey, CompressBundleText, BuildCommand("compressbundle", exePath), exePath);
        }

        public static void Unregister()
        {
            Registry.CurrentUser.DeleteSubKeyTree(CompressKey, false);
            Registry.CurrentUser.DeleteSubKeyTree(ExtractZipKey, false);
            Registry.CurrentUser.DeleteSubKeyTree(ExtractRarKey, false);
            Registry.CurrentUser.DeleteSubKeyTree(ExtractHereZipKey, false);
            Registry.CurrentUser.DeleteSubKeyTree(ExtractHereRarKey, false);
            Registry.CurrentUser.DeleteSubKeyTree(CompressEachKey, false);
            Registry.CurrentUser.DeleteSubKeyTree(CompressBundleKey, false);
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
    }
}
