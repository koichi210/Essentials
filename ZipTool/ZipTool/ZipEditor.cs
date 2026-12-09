using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace ZipTool
{
    /// <summary>
    /// zip の名前変更・削除。zip は項目の名前をその場で変えられないので、
    /// 新しい zip を同じフォルダの一時ファイルに書き出し、最後に元のファイルと入れ替える。
    /// (途中で失敗しても元の zip は触らない。圧縮は標準で入れ直す＝中身は変わらない)
    /// </summary>
    internal static class ZipEditor
    {
        /// <summary>name に使えない文字が入っていないか。使えるなら null、だめなら理由</summary>
        public static string ValidateName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return "名前が空です。";
            }
            if (name.IndexOfAny(new[] { '/', '\\', ':', '*', '?', '"', '<', '>', '|' }) >= 0)
            {
                return "名前に使えない文字(/ \\ : * ? \" < > |)が入っています。";
            }
            if (name.Trim() != name || name.EndsWith(".", StringComparison.Ordinal))
            {
                return "名前の前後の空白や、末尾のピリオドは使えません。";
            }
            return null;
        }

        /// <summary>
        /// itemPath(ファイル、またはフォルダ。フォルダなら中身も)の名前を newName に変える。
        /// 同じ場所に同じ名前があれば InvalidOperationException。
        /// </summary>
        public static void Rename(string zipPath, string itemPath, string newName)
        {
            string error = ValidateName(newName);
            if (error != null)
            {
                throw new InvalidOperationException(error);
            }

            int slash = itemPath.LastIndexOf('/');
            string parent = slash < 0 ? "" : itemPath.Substring(0, slash + 1);
            string newPath = parent + newName;

            Rewrite(zipPath, (path, isDir) =>
            {
                if (path == itemPath)
                {
                    return newPath;
                }
                if (path.StartsWith(itemPath + "/", StringComparison.Ordinal))
                {
                    return newPath + path.Substring(itemPath.Length);
                }
                return path;
            }, existing =>
            {
                if (!string.Equals(itemPath, newPath, StringComparison.Ordinal) && existing.Contains(newPath))
                {
                    throw new InvalidOperationException("同じ場所に「" + newName + "」がもうあります。");
                }
            });
        }

        /// <summary>paths(ファイル・フォルダ。フォルダなら中身も)を zip から消す</summary>
        public static void Delete(string zipPath, IEnumerable<string> paths)
        {
            List<string> targets = paths.ToList();
            Rewrite(zipPath, (path, isDir) =>
            {
                foreach (string t in targets)
                {
                    if (path == t || path.StartsWith(t + "/", StringComparison.Ordinal))
                    {
                        return null;
                    }
                }
                return path;
            }, existing => { });
        }

        /// <summary>全項目の名前を map で付け替えながら書き出し直す(map が null を返した項目は入れない)</summary>
        private static void Rewrite(string zipPath, Func<string, bool, string> map, Action<HashSet<string>> check)
        {
            string tempPath = Path.Combine(Path.GetDirectoryName(zipPath), ".ziptool-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (ArchiveFile source = ArchiveFile.Open(zipPath))
                {
                    // 名前を付け替えたあとの一覧で、重なりがないか先に確かめる
                    var newNames = new List<KeyValuePair<ArchiveItem, string>>();
                    foreach (ArchiveItem item in source.Items)
                    {
                        string mapped = map(item.Path, item.IsDirectory);
                        if (mapped != null)
                        {
                            newNames.Add(new KeyValuePair<ArchiveItem, string>(item, mapped));
                        }
                    }
                    var unchanged = new HashSet<string>(newNames.Where(p => p.Key.Path == p.Value).Select(p => p.Value), StringComparer.Ordinal);
                    check(unchanged);
                    if (newNames.GroupBy(p => p.Value, StringComparer.Ordinal).Any(g => g.Count() > 1))
                    {
                        throw new InvalidOperationException("名前が重なる項目ができるため、変更できません。");
                    }

                    using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write))
                    using (var target = new ZipArchive(fs, ZipArchiveMode.Create))
                    {
                        foreach (var pair in newNames)
                        {
                            ArchiveItem item = pair.Key;
                            ZipArchiveEntry entry = target.CreateEntry(pair.Value + (item.IsDirectory ? "/" : ""),
                                item.IsDirectory ? CompressionLevel.NoCompression : CompressionLevel.Optimal);
                            if (item.LastWriteTime.HasValue && item.LastWriteTime.Value.Year >= 1980)
                            {
                                entry.LastWriteTime = item.LastWriteTime.Value;
                            }
                            if (!item.IsDirectory)
                            {
                                using (Stream src = source.OpenItem(item))
                                using (Stream dst = entry.Open())
                                {
                                    src.CopyTo(dst);
                                }
                            }
                        }
                    }
                }

                File.Replace(tempPath, zipPath, null);
            }
            finally
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    // 一時ファイルが消せなくても、本来のエラーのほうを伝えたい
                }
            }
        }
    }
}
