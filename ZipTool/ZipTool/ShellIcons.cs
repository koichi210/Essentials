using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ZipTool
{
    /// <summary>
    /// エクスプローラと同じ、Windows が拡張子・フォルダに割り当てているアイコン(16px)を取り出す。
    /// 拡張子だけで引くので、アーカイブの中のファイルの実体は要らない。同じ種類は1回だけ取り出して使い回す。
    /// </summary>
    internal static class ShellIcons
    {
        private const uint FileAttributeNormal = 0x80;
        private const uint FileAttributeDirectory = 0x10;
        private const uint ShgfiIcon = 0x100;
        private const uint ShgfiSmallIcon = 0x1;
        private const uint ShgfiUseFileAttributes = 0x10;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct ShFileInfo
        {
            public IntPtr hIcon;
            public int iIcon;
            public uint dwAttributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szDisplayName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
            public string szTypeName;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SHGetFileInfo(string path, uint attributes, ref ShFileInfo info, uint size, uint flags);

        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr icon);

        private static readonly Dictionary<string, ImageSource> Cache = new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);

        /// <summary>フォルダのアイコン</summary>
        public static ImageSource Folder()
        {
            return Lookup("\u0001folder", "folder", FileAttributeDirectory, true);
        }

        /// <summary>ファイル名(拡張子)に対応するアイコン。取れなければ null</summary>
        public static ImageSource ForFileName(string fileName)
        {
            string ext = Path.GetExtension(fileName ?? "");
            // 拡張子が無いファイルは、まとめて「ファイル」のアイコン
            return Lookup(ext.Length == 0 ? "\u0001nofile" : ext, "file" + ext, FileAttributeNormal, true);
        }

        /// <summary>実在するファイル(アーカイブ自身)のアイコン</summary>
        public static ImageSource ForExistingFile(string path)
        {
            return Lookup(Path.GetExtension(path), path, FileAttributeNormal, false);
        }

        private static ImageSource Lookup(string cacheKey, string query, uint attributes, bool byAttributesOnly)
        {
            lock (Cache)
            {
                ImageSource cached;
                if (Cache.TryGetValue(cacheKey, out cached))
                {
                    return cached;
                }
                ImageSource icon = Load(query, attributes, byAttributesOnly);
                Cache[cacheKey] = icon;
                return icon;
            }
        }

        private static ImageSource Load(string query, uint attributes, bool byAttributesOnly)
        {
            var info = new ShFileInfo();
            uint flags = ShgfiIcon | ShgfiSmallIcon | (byAttributesOnly ? ShgfiUseFileAttributes : 0);
            IntPtr result = SHGetFileInfo(query, attributes, ref info, (uint)Marshal.SizeOf(typeof(ShFileInfo)), flags);
            if (result == IntPtr.Zero || info.hIcon == IntPtr.Zero)
            {
                return null;
            }
            try
            {
                BitmapSource source = Imaging.CreateBitmapSourceFromHIcon(info.hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                source.Freeze(); // 画面のスレッド以外からも使えるようにする
                return source;
            }
            finally
            {
                DestroyIcon(info.hIcon);
            }
        }
    }
}
