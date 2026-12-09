using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;

namespace ZipTool
{
    internal sealed class ZipResult
    {
        public int Succeeded;
        public int Failed;
        /// <summary>作ったzip(圧縮)／展開先フォルダ(解凍)</summary>
        public List<string> Outputs = new List<string>();
    }

    /// <summary>圧縮・解凍の本体(画面に依存しない)</summary>
    internal sealed class ZipService
    {
        // 日本語のzip(Windows標準・古いツールで作ったもの)はUTF-8の印が無く、ファイル名がShift_JISで入っている
        private const int ShiftJisCodePage = 932;

        /// <summary>ログ1行ぶん(背景スレッドから呼ばれる)</summary>
        public Action<string> Log = s => { };
        /// <summary>(処理済み, 全体)(背景スレッドから呼ばれる)</summary>
        public Action<int, int> Progress = (a, b) => { };

        static ZipService()
        {
            // .NET(Framework以外)でShift_JISを使うための登録
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        }

        private int _done;
        private int _total;

        public static CompressionLevel ToCompressionLevel(ZipLevel level)
        {
            switch (level)
            {
                case ZipLevel.Fast: return CompressionLevel.Fastest;
                case ZipLevel.Max: return CompressionLevel.SmallestSize;
                default: return CompressionLevel.Optimal;
            }
        }

        // *******************************************************************************
        // 圧縮

        /// <summary>
        /// items を圧縮する。bundle=true なら1つのzip(名前は bundleName)、false なら1項目1zip。
        /// outputDir が null なら、zipは元(bundleのときは最初の項目)と同じ場所に作る。既にあるzipは上書きせず「 (2)」を付ける。
        /// </summary>
        public ZipResult Compress(IList<string> items, bool bundle, string bundleName, string outputDir, ZipLevel level, CancellationToken ct)
        {
            var result = new ZipResult();
            var jobs = new List<KeyValuePair<string, List<string>>>();
            if (bundle && items.Count > 1)
            {
                string dir = outputDir ?? ParentOf(items[0]);
                string name = SanitizeFileName(string.IsNullOrWhiteSpace(bundleName) ? DefaultBundleName(items) : bundleName.Trim());
                jobs.Add(new KeyValuePair<string, List<string>>(UniquePath(Path.Combine(dir, name + ".zip")), items.ToList()));
            }
            else
            {
                foreach (string item in items)
                {
                    string dir = outputDir ?? ParentOf(item);
                    jobs.Add(new KeyValuePair<string, List<string>>(
                        UniquePath(Path.Combine(dir, SanitizeFileName(ItemName(item)) + ".zip")), new List<string> { item }));
                }
            }

            _done = 0;
            _total = jobs.Sum(j => j.Value.Sum(CountFiles));
            Progress(0, _total);

            foreach (var job in jobs)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    CompressJob(job.Key, job.Value, ToCompressionLevel(level), ct);
                    result.Succeeded++;
                    result.Outputs.Add(job.Key);
                }
                catch (OperationCanceledException)
                {
                    TryDelete(job.Key);
                    throw;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
                {
                    TryDelete(job.Key);
                    result.Failed++;
                    Log("失敗: " + job.Key + " … " + ex.Message);
                }
            }
            return result;
        }

        private void CompressJob(string zipPath, List<string> sources, CompressionLevel level, CancellationToken ct)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(zipPath));
            string self = Path.GetFullPath(zipPath);
            using (var fs = new FileStream(zipPath, FileMode.CreateNew, FileAccess.Write))
            using (var archive = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                foreach (string src in sources)
                {
                    string name = ItemName(src);
                    if (Directory.Exists(src))
                    {
                        AddDirectory(archive, src, name, level, self, ct);
                    }
                    else
                    {
                        AddFile(archive, src, name, level, self, ct);
                    }
                }
            }
        }

        private void AddDirectory(ZipArchive archive, string dir, string entryPrefix, CompressionLevel level, string selfZip, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            bool any = false;
            IEnumerable<string> children;
            try
            {
                children = Directory.EnumerateFileSystemEntries(dir).ToList();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Log("読めないフォルダを飛ばしました: " + dir + " … " + ex.Message);
                return;
            }

            foreach (string child in children)
            {
                any = true;
                string childName = entryPrefix + "/" + Path.GetFileName(child);
                if (Directory.Exists(child))
                {
                    // ジャンクション・シンボリックリンクは辿らない(無限ループ・別ドライブの巻き込み防止)
                    if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) != 0)
                    {
                        Log("リンクのフォルダを飛ばしました: " + child);
                        continue;
                    }
                    AddDirectory(archive, child, childName, level, selfZip, ct);
                }
                else
                {
                    AddFile(archive, child, childName, level, selfZip, ct);
                }
            }

            if (!any)
            {
                // 空フォルダも残す
                archive.CreateEntry(entryPrefix + "/");
            }
        }

        private void AddFile(ZipArchive archive, string path, string entryName, CompressionLevel level, string selfZip, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (string.Equals(Path.GetFullPath(path), selfZip, StringComparison.OrdinalIgnoreCase))
            {
                return; // 作っている最中のzip自身は入れない
            }

            try
            {
                // 先に開く(開けなかったときに空のエントリだけ残さないため)
                using (var src = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    ZipArchiveEntry entry = archive.CreateEntry(entryName, level);
                    DateTime written = File.GetLastWriteTime(path);
                    entry.LastWriteTime = written.Year < 1980 ? new DateTime(1980, 1, 1) : written;
                    using (Stream dst = entry.Open())
                    {
                        CopyWithCancel(src, dst, ct);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Log("入れられなかったファイルを飛ばしました: " + path + " … " + ex.Message);
            }

            _done++;
            Progress(_done, _total);
        }

        private static void CopyWithCancel(Stream src, Stream dst, CancellationToken ct)
        {
            var buffer = new byte[81920];
            int read;
            while ((read = src.Read(buffer, 0, buffer.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                dst.Write(buffer, 0, read);
            }
        }

        private static int CountFiles(string item)
        {
            if (!Directory.Exists(item))
            {
                return 1;
            }
            try
            {
                return Directory.EnumerateFiles(item, "*", SearchOption.AllDirectories).Count();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return 1; // 数えられなくても進捗の目安が狂うだけ
            }
        }

        // *******************************************************************************
        // 解凍

        /// <summary>
        /// zips を解凍する。outputDir が null なら各zipと同じ場所。
        /// intoNamedFolder=true なら「zip名のフォルダ」を作って展開する(zipの中身が最初から1つのフォルダだけなら、二重にならないようそのまま展開)。
        /// 既にあるフォルダには上書きせず「 (2)」を付ける。
        /// </summary>
        public ZipResult Extract(IList<string> zips, bool intoNamedFolder, string outputDir, CancellationToken ct)
        {
            var result = new ZipResult();
            _done = 0;
            _total = 0;
            foreach (string zip in zips)
            {
                try
                {
                    using (ZipArchive archive = OpenForRead(zip))
                    {
                        _total += archive.Entries.Count;
                    }
                }
                catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException)
                {
                    // 開けないzipは、あとで失敗として報告する
                }
            }
            Progress(0, _total);

            foreach (string zip in zips)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    string dest = ExtractOne(zip, intoNamedFolder, outputDir ?? ParentOf(zip), ct);
                    result.Succeeded++;
                    result.Outputs.Add(dest);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException || ex is NotSupportedException || ex is ArgumentException)
                {
                    result.Failed++;
                    Log("失敗: " + zip + " … " + ex.Message);
                }
            }
            return result;
        }

        private static ZipArchive OpenForRead(string zipPath)
        {
            return ZipFile.Open(zipPath, ZipArchiveMode.Read, Encoding.GetEncoding(ShiftJisCodePage));
        }

        private string ExtractOne(string zipPath, bool intoNamedFolder, string outputDir, CancellationToken ct)
        {
            using (ZipArchive archive = OpenForRead(zipPath))
            {
                string dest = outputDir;
                if (intoNamedFolder)
                {
                    string name = Path.GetFileNameWithoutExtension(zipPath);
                    string top = SingleTopFolder(archive);
                    if (top != null && !Directory.Exists(Path.Combine(outputDir, top)) && !File.Exists(Path.Combine(outputDir, top)))
                    {
                        dest = outputDir; // zipの中のフォルダがそのまま「zip名のフォルダ」の役をする
                    }
                    else
                    {
                        dest = UniquePath(Path.Combine(outputDir, SanitizeFileName(name)));
                    }
                }
                Directory.CreateDirectory(dest);
                string destRoot = Path.GetFullPath(dest).TrimEnd('\\') + "\\";

                foreach (ZipArchiveEntry entry in archive.Entries)
                {
                    ct.ThrowIfCancellationRequested();
                    string relative = entry.FullName.Replace('/', '\\');
                    string full = Path.GetFullPath(Path.Combine(dest, relative));
                    // 「..\」で展開先の外に書かせない(zip slip対策)
                    if (!full.StartsWith(destRoot, StringComparison.OrdinalIgnoreCase))
                    {
                        Log("展開先の外を指すため飛ばしました: " + entry.FullName);
                    }
                    else if (entry.FullName.EndsWith("/", StringComparison.Ordinal) || entry.FullName.EndsWith("\\", StringComparison.Ordinal))
                    {
                        Directory.CreateDirectory(full);
                    }
                    else
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(full));
                        entry.ExtractToFile(full, true);
                    }
                    _done++;
                    Progress(_done, _total);
                }
                return intoNamedFolder && dest == outputDir && SingleTopFolder(archive) != null
                    ? Path.Combine(outputDir, SingleTopFolder(archive))
                    : dest;
            }
        }

        /// <summary>zipの全項目が1つのフォルダの中だけにあるとき、そのフォルダ名。そうでなければnull</summary>
        internal static string SingleTopFolder(ZipArchive archive)
        {
            string top = null;
            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                string name = entry.FullName.Replace('\\', '/');
                int slash = name.IndexOf('/');
                if (slash <= 0)
                {
                    return null; // ルート直下にファイルがある
                }
                string first = name.Substring(0, slash);
                if (top == null)
                {
                    top = first;
                }
                else if (!string.Equals(top, first, StringComparison.Ordinal))
                {
                    return null;
                }
            }
            return top;
        }

        // *******************************************************************************
        // 名前まわり

        internal static string ParentOf(string path)
        {
            string trimmed = path.TrimEnd('\\', '/');
            string parent = Path.GetDirectoryName(trimmed);
            return string.IsNullOrEmpty(parent) ? trimmed + "\\" : parent;
        }

        /// <summary>zipの中の先頭に付ける名前(ドライブ直下 "D:\" は "D_drive")</summary>
        internal static string ItemName(string path)
        {
            string trimmed = path.TrimEnd('\\', '/');
            string name = Path.GetFileName(trimmed);
            if (string.IsNullOrEmpty(name))
            {
                return trimmed.Substring(0, 1) + "_drive";
            }
            return name;
        }

        /// <summary>まとめて圧縮するときのzip名の既定(最初の項目がいるフォルダの名前)</summary>
        internal static string DefaultBundleName(IList<string> items)
        {
            if (items.Count == 0)
            {
                return "archive";
            }
            return ItemName(ParentOf(items[0]));
        }

        internal static string SanitizeFileName(string name)
        {
            foreach (char c in Path.GetInvalidFileNameChars())
            {
                name = name.Replace(c, '_');
            }
            name = name.Trim().TrimEnd('.');
            return name.Length == 0 ? "archive" : name;
        }

        /// <summary>既にある名前なら「name (2).ext」「name (3).ext」…にして返す</summary>
        internal static string UniquePath(string path)
        {
            if (!File.Exists(path) && !Directory.Exists(path))
            {
                return path;
            }
            string dir = Path.GetDirectoryName(path);
            string stem = Path.GetFileNameWithoutExtension(path);
            string ext = Path.GetExtension(path);
            for (int i = 2; ; i++)
            {
                string candidate = Path.Combine(dir, stem + " (" + i + ")" + ext);
                if (!File.Exists(candidate) && !Directory.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        private static void TryDelete(string path)
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // 途中のzipを消せなくても、本来のエラーのほうを伝えたい
            }
        }
    }
}
