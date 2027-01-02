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
        /// <summary>ログ1行ぶん(背景スレッドから呼ばれる)</summary>
        public Action<string> Log = s => { };
        /// <summary>(処理済みのファイル数, 全体)(背景スレッドから呼ばれる。進捗バー用)</summary>
        public Action<int, int> Progress = (a, b) => { };
        /// <summary>(完了した項目数, 全体の項目数)(背景スレッドから呼ばれる)。圧縮はzip1つ、解凍はアーカイブ1つが1項目</summary>
        public Action<int, int> JobProgress = (a, b) => { };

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
            // zipは作る前に名前を決めるので、同じ回の中で決めた名前もふさがっているものとして数える
            var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (bundle)
            {
                string dir = outputDir ?? ParentOf(items[0]);
                string name = SanitizeFileName(string.IsNullOrWhiteSpace(bundleName) ? DefaultBundleName(items) : bundleName.Trim());
                jobs.Add(new KeyValuePair<string, List<string>>(UniquePath(Path.Combine(dir, name + ".zip"), reserved), items.ToList()));
            }
            else
            {
                foreach (string item in items)
                {
                    string dir = outputDir ?? ParentOf(item);
                    jobs.Add(new KeyValuePair<string, List<string>>(
                        UniquePath(Path.Combine(dir, SanitizeFileName(ItemName(item)) + ".zip"), reserved), new List<string> { item }));
                }
            }

            _done = 0;
            _total = jobs.Sum(j => j.Value.Sum(CountFiles));
            Progress(0, _total);

            JobProgress(0, jobs.Count);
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
                    Log("失敗: " + job.Key + " … " + FailureText.Describe(ex));
                }
                JobProgress(result.Succeeded, jobs.Count);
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
                Log("読めないフォルダを飛ばしました: " + dir + " … " + FailureText.Describe(ex));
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
                Log("入れられなかったファイルを飛ばしました: " + path + " … " + FailureText.Describe(ex));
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
        /// アーカイブ(zip・rar)を解凍する。outputDir が null なら各zipと同じ場所。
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
                    using (ArchiveFile archive = ArchiveFile.Open(zip))
                    {
                        _total += archive.Items.Count;
                    }
                }
                catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException || ex is NotSupportedException || ex is SharpCompress.Common.SharpCompressException)
                {
                    // 開けないzipは、あとで失敗として報告する
                }
            }
            Progress(0, _total);

            JobProgress(0, zips.Count);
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
                catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException || ex is NotSupportedException || ex is ArgumentException || ex is SharpCompress.Common.SharpCompressException)
                {
                    result.Failed++;
                    Log("失敗: " + zip + " … " + FailureText.Describe(ex));
                }
                JobProgress(result.Succeeded, zips.Count);
            }
            return result;
        }

        private string ExtractOne(string archivePath, bool intoNamedFolder, string outputDir, CancellationToken ct)
        {
            using (ArchiveFile archive = ArchiveFile.Open(archivePath))
            {
                string dest = outputDir;
                string singleTop = ArchiveFile.SingleTopFolder(archive.Items);
                if (intoNamedFolder)
                {
                    if (singleTop != null && !Directory.Exists(Path.Combine(outputDir, singleTop)) && !File.Exists(Path.Combine(outputDir, singleTop)))
                    {
                        dest = outputDir; // アーカイブの中のフォルダがそのまま「アーカイブ名のフォルダ」の役をする
                    }
                    else
                    {
                        dest = UniquePath(Path.Combine(outputDir, SanitizeFileName(Path.GetFileNameWithoutExtension(archivePath))));
                    }
                }
                Directory.CreateDirectory(dest);

                foreach (ArchiveItem item in archive.Items)
                {
                    ct.ThrowIfCancellationRequested();
                    ExtractItem(archive, item, dest, ct);
                    _done++;
                    Progress(_done, _total);
                }
                return intoNamedFolder && dest == outputDir && singleTop != null ? Path.Combine(outputDir, singleTop) : dest;
            }
        }

        /// <summary>1項目を destRoot の下へ書き出す(ビューアの「取り出し」からも使う)。書き出したパスを返す(飛ばしたらnull)</summary>
        internal string ExtractItem(ArchiveFile archive, ArchiveItem item, string destRoot, CancellationToken ct)
        {
            string root = Path.GetFullPath(destRoot).TrimEnd('\\') + "\\";
            string full = Path.GetFullPath(Path.Combine(destRoot, item.Path.Replace('/', '\\')));
            // 「..\」で展開先の外に書かせない(zip slip対策)
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                Log("展開先の外を指すため飛ばしました: " + item.Path);
                return null;
            }
            if (item.IsDirectory)
            {
                Directory.CreateDirectory(full);
                return full;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(full));
            lock (archive) // ビューアのプレビューと同じアーカイブを同時に読まないように
            {
                using (Stream src = archive.OpenItem(item))
                using (var dst = new FileStream(full, FileMode.Create, FileAccess.Write))
                {
                    CopyWithCancel(src, dst, ct);
                }
            }
            if (item.LastWriteTime.HasValue)
            {
                try
                {
                    File.SetLastWriteTime(full, item.LastWriteTime.Value);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentOutOfRangeException)
                {
                    // 日時が入れられなくても中身は出せている
                }
            }
            return full;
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

        /// <summary>まとめて圧縮するときのzip名の既定(先頭の対象の名前。ファイルなら拡張子を除く)</summary>
        internal static string DefaultBundleName(IList<string> items)
        {
            if (items.Count == 0)
            {
                return "archive";
            }
            string name = ItemName(items[0]);
            return File.Exists(items[0]) ? Path.GetFileNameWithoutExtension(name) : name;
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
            return UniquePath(path, null);
        }

        /// <summary>reserved(この回で既に決めた名前)も、ふさがっているものとして数える。返した名前は reserved に足す</summary>
        internal static string UniquePath(string path, ISet<string> reserved)
        {
            Func<string, bool> taken = p => File.Exists(p) || Directory.Exists(p) || (reserved != null && reserved.Contains(p));
            string result = path;
            if (taken(path))
            {
                string dir = Path.GetDirectoryName(path);
                string stem = Path.GetFileNameWithoutExtension(path);
                string ext = Path.GetExtension(path);
                for (int i = 2; ; i++)
                {
                    result = Path.Combine(dir, stem + " (" + i + ")" + ext);
                    if (!taken(result))
                    {
                        break;
                    }
                }
            }
            if (reserved != null)
            {
                reserved.Add(result);
            }
            return result;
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
