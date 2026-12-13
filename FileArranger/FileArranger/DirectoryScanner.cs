using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace FileArranger
{
    // フォルダ移動タブ(md)のリストアップ用。「直下にファイルがあるフォルダ」を速く集める。
    // 以前は Directory.EnumerateDirectories(AllDirectories) でフォルダを列挙したあと、フォルダごとに
    // EnumerateFiles(dir).Any() をもう一度呼んでいたので、1フォルダにつき2回ディスク(NAS)へ問い合わせていた。
    // ここでは1フォルダにつき1回だけ中身を読み(サブフォルダとファイルの有無を同時に分かる)、
    // 同じ深さのフォルダは並列に読む(NASは1回の問い合わせの待ち時間が長いので、並列にすると大きく効く)
    internal static class DirectoryScanner
    {
        // NASでも詰まらない程度の並列数
        private const int _maxParallel = 16;

        // rootPath以下(サブフォルダも含む。rootPath自身は含まない)で、直下にファイルが1つでもあるフォルダのフルパス。
        // 読めないフォルダ(アクセス拒否など)は飛ばす。順番はばらばらなので、使う側で並べ替えること
        public static List<String> GetFoldersWithFiles(String rootPath)
        {
            List<String> result = new List<String>();
            Object resultLock = new Object();

            bool rootHasFile;
            List<String> level = ReadFolder(rootPath, out rootHasFile);
            ParallelOptions options = new ParallelOptions { MaxDegreeOfParallelism = _maxParallel };

            while (level.Count > 0)
            {
                List<String> nextLevel = new List<String>();
                Parallel.ForEach(level, options, folder =>
                {
                    bool hasFile;
                    List<String> subFolders = ReadFolder(folder, out hasFile);
                    lock (resultLock)
                    {
                        if (hasFile)
                        {
                            result.Add(folder);
                        }
                        nextLevel.AddRange(subFolders);
                    }
                });
                level = nextLevel;
            }
            return result;
        }

        // folderPath直下を1回だけ読み、サブフォルダのフルパスを返す。直下にファイルがあればhasFile=true。
        // ジャンクション・シンボリックリンクのフォルダは、ループ(自分の親を指している等)で終わらなくなるので中へ入らない
        private static List<String> ReadFolder(String folderPath, out bool hasFile)
        {
            hasFile = false;
            List<String> subFolders = new List<String>();

            WIN32_FIND_DATA data;
            IntPtr handle = FindFirstFileEx(ToSearchPattern(folderPath), FINDEX_INFO_LEVELS.FindExInfoBasic, out data,
                FINDEX_SEARCH_OPS.FindExSearchNameMatch, IntPtr.Zero, FIND_FIRST_EX_LARGE_FETCH);
            if (handle == INVALID_HANDLE_VALUE)
            {
                return subFolders;
            }

            try
            {
                do
                {
                    if ((data.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) == 0)
                    {
                        hasFile = true;
                        continue;
                    }
                    if (data.cFileName == "." || data.cFileName == ".." || IsLinkToOtherFolder(data))
                    {
                        continue;
                    }
                    subFolders.Add(folderPath.TrimEnd('\\', '/') + "\\" + data.cFileName);
                }
                while (FindNextFile(handle, out data));
            }
            finally
            {
                FindClose(handle);
            }
            return subFolders;
        }

        // ジャンクション・シンボリックリンクか(OneDrive等のクラウドのフォルダも再解析ポイントだが、こちらは普通に中へ入る)
        private static bool IsLinkToOtherFolder(WIN32_FIND_DATA data)
        {
            if ((data.dwFileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) == 0)
            {
                return false;
            }
            return data.dwReserved0 == IO_REPARSE_TAG_MOUNT_POINT || data.dwReserved0 == IO_REPARSE_TAG_SYMLINK;
        }

        // 260文字を超える深いパスも読めるよう、\\?\ を付けた検索パターンにする
        private static String ToSearchPattern(String folderPath)
        {
            String path = folderPath.TrimEnd('\\', '/');
            if (path.StartsWith(@"\\?\"))
            {
                // そのまま
            }
            else if (path.StartsWith(@"\\"))
            {
                path = @"\\?\UNC\" + path.Substring(2);
            }
            else
            {
                path = @"\\?\" + path;
            }
            return path + @"\*";
        }

        private const uint FILE_ATTRIBUTE_DIRECTORY = 0x10;
        private const uint FILE_ATTRIBUTE_REPARSE_POINT = 0x400;
        private const uint IO_REPARSE_TAG_MOUNT_POINT = 0xA0000003;
        private const uint IO_REPARSE_TAG_SYMLINK = 0xA000000C;
        private const int FIND_FIRST_EX_LARGE_FETCH = 2;
        private static readonly IntPtr INVALID_HANDLE_VALUE = new IntPtr(-1);

        private enum FINDEX_INFO_LEVELS
        {
            FindExInfoStandard = 0,
            FindExInfoBasic = 1,
        }

        private enum FINDEX_SEARCH_OPS
        {
            FindExSearchNameMatch = 0,
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WIN32_FIND_DATA
        {
            public uint dwFileAttributes;
            public System.Runtime.InteropServices.ComTypes.FILETIME ftCreationTime;
            public System.Runtime.InteropServices.ComTypes.FILETIME ftLastAccessTime;
            public System.Runtime.InteropServices.ComTypes.FILETIME ftLastWriteTime;
            public uint nFileSizeHigh;
            public uint nFileSizeLow;
            public uint dwReserved0;
            public uint dwReserved1;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public String cFileName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)]
            public String cAlternateFileName;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr FindFirstFileEx(String lpFileName, FINDEX_INFO_LEVELS fInfoLevelId,
            out WIN32_FIND_DATA lpFindFileData, FINDEX_SEARCH_OPS fSearchOp, IntPtr lpSearchFilter, int dwAdditionalFlags);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool FindNextFile(IntPtr hFindFile, out WIN32_FIND_DATA lpFindFileData);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool FindClose(IntPtr hFindFile);
    }
}
