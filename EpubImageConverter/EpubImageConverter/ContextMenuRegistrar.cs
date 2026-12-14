using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace EpubImageConverter
{
    /// <summary>
    /// エクスプローラの右クリックメニュー(旧メニュー。Windows 11では「その他のオプションを確認」の中)への登録・解除。
    /// メニューは ShellMenu(Essentials\ShellMenu)のシェル拡張 DLL が出す。メニューの中身は exe と同じ場所の ShellMenu.json。
    /// (レジストリの verb 方式は、16個以上選ぶとメニューごと消える。シェル拡張にはその上限が無い)
    /// 登録・解除そのものも DLL がやる(DllRegisterServer / DllUnregisterServer。HKEY_CURRENT_USER だけに書くので管理者権限は要らない)。
    /// 手本は ZipTool の ContextMenuRegistrar(あちらは .NET 10 の NativeLibrary を使う。ここは .NET Framework なので LoadLibrary を直接呼ぶ)。
    /// </summary>
    internal static class ContextMenuRegistrar
    {
        internal const string DllName = "ShellMenu.dll";
        internal const string JsonName = "ShellMenu.json";

        private delegate int HResultFunction();

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibraryW(string fileName);

        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
        private static extern IntPtr GetProcAddress(IntPtr module, string procName);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool FreeLibrary(IntPtr module);

        public static string ExePath
        {
            get { return Process.GetCurrentProcess().MainModule.FileName; }
        }

        private static string ExeFolder
        {
            get { return Path.GetDirectoryName(ExePath) ?? ""; }
        }

        private static string DllPathNextToExe
        {
            get { return Path.Combine(ExeFolder, DllName); }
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

        public static bool IsRegistered()
        {
            return RegisteredDll() != null;
        }

        /// <summary>いま動いている exe の ShellMenu.json の番号で登録されている DLL のパス。登録が無ければ null</summary>
        public static string RegisteredDll()
        {
            string clsid = ReadClsid(Path.Combine(ExeFolder, JsonName));
            if (clsid == null)
            {
                return null;
            }
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Classes\CLSID\" + clsid + @"\InprocServer32"))
            {
                return key == null ? null : key.GetValue(null) as string;
            }
        }

        /// <summary>
        /// 登録しなおしが要るか。登録先の DLL が無くなった(移動・削除した)、
        /// ShellMenu.json の変更などでハンドラが足りなくなった、のとき。
        /// 別の場所にある同じツールを起動しただけでは、登録先を奪わない(登録先を変えたいときはチェックを入れ直す)。
        /// </summary>
        public static bool NeedsRefresh()
        {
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
                throw new FileNotFoundException("右クリックメニュー用の " + DllName + " が EpubImageConverter.exe と同じフォルダにありません。", dll);
            }
            int hr = Call(dll, "DllRegisterServer");
            if (hr < 0)
            {
                throw new IOException(JsonName + " を読めなかったか、登録に失敗しました(HRESULT 0x" + hr.ToString("X8") + ")。");
            }
        }

        public static void Unregister()
        {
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

        /// <summary>DLL を読み込んで、引数なしで HRESULT を返す関数(エクスポート)を呼ぶ</summary>
        private static int Call(string dll, string export)
        {
            IntPtr handle = LoadLibraryW(dll);
            if (handle == IntPtr.Zero)
            {
                throw new DllNotFoundException(dll + " を読み込めません(Win32 エラー " + Marshal.GetLastWin32Error() + ")");
            }
            try
            {
                IntPtr function = GetProcAddress(handle, export);
                if (function == IntPtr.Zero)
                {
                    throw new EntryPointNotFoundException(export + " が " + Path.GetFileName(dll) + " にありません");
                }
                return Marshal.GetDelegateForFunctionPointer<HResultFunction>(function)();
            }
            finally
            {
                FreeLibrary(handle);
            }
        }
    }
}
