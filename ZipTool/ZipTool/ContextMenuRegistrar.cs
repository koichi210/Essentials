using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ZipTool
{
    /// <summary>
    /// エクスプローラの右クリックメニュー(旧メニュー。Windows 11では「その他のオプションを確認」の中)への登録・解除。
    /// メニューは ShellMenu(Essentials\ShellMenu)のシェル拡張 DLL が出す。メニューの中身は exe と同じ場所の ShellMenu.json。
    /// (レジストリの verb 方式は、16個以上選ぶとメニューごと消える。シェル拡張にはその上限が無い)
    /// 登録・解除そのものも DLL がやる(DllRegisterServer / DllUnregisterServer。HKEY_CURRENT_USER だけに書くので管理者権限は要らない)。
    /// (zip・rar のダブルクリックで開くアプリの指定は、Windows の「既定のアプリ」「プログラムから開く」で行う)
    /// </summary>
    internal static class ContextMenuRegistrar
    {
        internal const string DllName = "ShellMenu.dll";
        internal const string JsonName = "ShellMenu.json";

        // 旧方式(レジストリの verb)と、ZipTool 専用だった DLL の登録。移行のため、見つけたら消す
        private const string LegacyClsid = "{5C0E7A1D-4B2F-4E6A-9D3B-7A1F2C8E5B41}";
        internal static readonly string[] LegacyKeys =
        {
            @"Software\Classes\Directory\shell\MiraiZip.Compress",
            @"Software\Classes\SystemFileAssociations\.zip\shell\MiraiZip.Extract",
            @"Software\Classes\SystemFileAssociations\.rar\shell\MiraiZip.Extract",
            @"Software\Classes\SystemFileAssociations\.zip\shell\MiraiZip.ExtractHere",
            @"Software\Classes\SystemFileAssociations\.rar\shell\MiraiZip.ExtractHere",
            @"Software\Classes\Directory\shell\MiraiZip.Compress1Each",
            @"Software\Classes\Directory\shell\MiraiZip.Compress2Bundle",
            @"Software\Classes\Directory\shellex\ContextMenuHandlers\MiraiZip",
            @"Software\Classes\SystemFileAssociations\.zip\shellex\ContextMenuHandlers\MiraiZip",
            @"Software\Classes\SystemFileAssociations\.rar\shellex\ContextMenuHandlers\MiraiZip",
            @"Software\Classes\CLSID\" + LegacyClsid,
            // 番号を変える前の登録。エクスプローラは登録キー名の順にメニューを並べるので、
            // ZipTool が EpubImageConverter より上に来るように clsid を「01…」に変えた
            @"Software\Classes\Directory\shellex\ContextMenuHandlers\ShellMenu.91BE0F3D-E6A7-4D43-AEEC-71544910AA88",
            @"Software\Classes\SystemFileAssociations\.zip\shellex\ContextMenuHandlers\ShellMenu.91BE0F3D-E6A7-4D43-AEEC-71544910AA88",
            @"Software\Classes\SystemFileAssociations\.rar\shellex\ContextMenuHandlers\ShellMenu.91BE0F3D-E6A7-4D43-AEEC-71544910AA88",
            @"Software\Classes\CLSID\{91BE0F3D-E6A7-4D43-AEEC-71544910AA88}",
        };

        private delegate int HResultFunction();

        public static string ExePath
        {
            get { return Environment.ProcessPath; }
        }

        private static string DllPathNextToExe
        {
            get { return Path.Combine(Path.GetDirectoryName(ExePath) ?? "", DllName); }
        }

        /// <summary>ShellMenu.json の clsid(読めなければ null)</summary>
        internal static string ReadClsid(string jsonPath)
        {
            try
            {
                return (string)JObject.Parse(File.ReadAllText(jsonPath))["clsid"];
            }
            catch (Exception ex) when (ex is IOException || ex is JsonException || ex is UnauthorizedAccessException)
            {
                return null;
            }
        }

        // *******************************************************************************
        // 右クリックメニュー

        public static bool IsRegistered()
        {
            return RegisteredDll() != null;
        }

        /// <summary>いま動いている exe の ShellMenu.json の番号で登録されている DLL のパス。登録が無ければ null</summary>
        public static string RegisteredDll()
        {
            string clsid = ReadClsid(Path.Combine(Path.GetDirectoryName(ExePath) ?? "", JsonName));
            if (clsid == null)
            {
                return null;
            }
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Classes\CLSID\" + clsid + @"\InprocServer32"))
            {
                return key == null ? null : key.GetValue(null) as string;
            }
        }

        private static bool HasLegacy()
        {
            foreach (string path in LegacyKeys)
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(path))
                {
                    if (key != null)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        /// <summary>
        /// 登録しなおしが要るか。旧方式が残っている、登録先の DLL が無くなった(移動・削除した)、
        /// ShellMenu.json の変更などでハンドラが足りなくなった、のとき。
        /// 別の場所にある同じツールを起動しただけでは、登録先を奪わない(登録先を変えたいときはチェックを入れ直す)。
        /// </summary>
        public static bool NeedsRefresh()
        {
            if (HasLegacy())
            {
                return true;
            }
            string dll = RegisteredDll();
            if (dll == null)
            {
                return false;
            }
            if (!File.Exists(dll))
            {
                return true;
            }
            try
            {
                return Call(dll, "ShellMenuIsRegistered") != 0;
            }
            catch (Exception ex) when (ex is DllNotFoundException || ex is BadImageFormatException || ex is EntryPointNotFoundException)
            {
                return true;
            }
        }

        /// <summary>NeedsRefresh のときの登録しなおし。登録先の DLL がまだあればそのまま、無ければいま動いている exe の隣へ</summary>
        public static void Refresh()
        {
            string dll = RegisteredDll();
            Register(dll != null && File.Exists(dll) ? dll : DllPathNextToExe);
        }

        /// <summary>いま動いている exe のメニューを右クリックに登録する</summary>
        public static void Register()
        {
            Register(DllPathNextToExe);
        }

        private static void Register(string dll)
        {
            if (!File.Exists(dll))
            {
                throw new FileNotFoundException("右クリックメニュー用の " + DllName + " が ZipTool.exe と同じフォルダにありません。", dll);
            }
            DeleteLegacy();
            int hr = Call(dll, "DllRegisterServer");
            if (hr < 0)
            {
                throw new IOException(JsonName + " を読めなかったか、登録に失敗しました(HRESULT 0x" + hr.ToString("X8") + ")。");
            }
        }

        public static void Unregister()
        {
            DeleteLegacy();
            string dll = RegisteredDll();
            if (dll == null || !File.Exists(dll))
            {
                dll = DllPathNextToExe;
            }
            if (File.Exists(dll))
            {
                Call(dll, "DllUnregisterServer");
            }
        }

        private static void DeleteLegacy()
        {
            foreach (string path in LegacyKeys)
            {
                Registry.CurrentUser.DeleteSubKeyTree(path, false);
            }
        }

        /// <summary>DLL を読み込んで、引数なしで HRESULT を返す関数(エクスポート)を呼ぶ</summary>
        private static int Call(string dll, string export)
        {
            IntPtr handle = NativeLibrary.Load(dll);
            try
            {
                IntPtr function = NativeLibrary.GetExport(handle, export);
                return Marshal.GetDelegateForFunctionPointer<HResultFunction>(function)();
            }
            finally
            {
                NativeLibrary.Free(handle);
            }
        }
    }
}
