using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using SharpCompress.Archives.Rar;

namespace ZipTool
{
    /// <summary>アーカイブの中の1項目(フォルダも1項目)</summary>
    internal sealed class ArchiveItem
    {
        /// <summary>アーカイブ内の位置。区切りは "/"、末尾に "/" は付けない(例: "a/b/c.txt")</summary>
        public string Path;
        public bool IsDirectory;
        public long Size;
        public long CompressedSize;
        public DateTime? LastWriteTime;
        /// <summary>元の項目(実装ごとの型)</summary>
        internal object Tag;

        public string Name
        {
            get
            {
                int slash = Path.LastIndexOf('/');
                return slash < 0 ? Path : Path.Substring(slash + 1);
            }
        }

        public string ParentPath
        {
            get
            {
                int slash = Path.LastIndexOf('/');
                return slash < 0 ? "" : Path.Substring(0, slash);
            }
        }
    }

    /// <summary>zip・rar を同じ形で読むための入れ物(読み取り専用)</summary>
    internal abstract class ArchiveFile : IDisposable
    {
        // 日本語のzip(Windows標準・古いツールで作ったもの)はUTF-8の印が無く、ファイル名がShift_JISで入っている
        internal const int ShiftJisCodePage = 932;

        static ArchiveFile()
        {
            // .NET(Framework以外)でShift_JISを使うための登録。zipを開くより前に済ませておく必要がある
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        }

        public abstract IReadOnlyList<ArchiveItem> Items { get; }
        public abstract Stream OpenItem(ArchiveItem item);
        public abstract void Dispose();

        public static readonly string[] SupportedExtensions = { ".zip", ".rar" };

        public static bool IsSupported(string path)
        {
            string ext = System.IO.Path.GetExtension(path);
            return File.Exists(path) && SupportedExtensions.Any(e => string.Equals(e, ext, StringComparison.OrdinalIgnoreCase));
        }

        public static ArchiveFile Open(string path)
        {
            string ext = System.IO.Path.GetExtension(path);
            if (string.Equals(ext, ".rar", StringComparison.OrdinalIgnoreCase))
            {
                return new RarArchiveFile(path);
            }
            return new ZipArchiveFile(path);
        }

        /// <summary>全項目が1つのフォルダの中だけにあるとき、そのフォルダ名。そうでなければnull</summary>
        public static string SingleTopFolder(IEnumerable<ArchiveItem> items)
        {
            string top = null;
            foreach (ArchiveItem item in items)
            {
                int slash = item.Path.IndexOf('/');
                if (slash < 0)
                {
                    if (!item.IsDirectory)
                    {
                        return null; // ルート直下にファイルがある
                    }
                    slash = item.Path.Length;
                }
                string first = item.Path.Substring(0, slash);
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

        internal static string NormalizePath(string raw)
        {
            return raw.Replace('\\', '/').Trim('/');
        }
    }

    internal sealed class ZipArchiveFile : ArchiveFile
    {
        private readonly ZipArchive _archive;
        private readonly List<ArchiveItem> _items = new List<ArchiveItem>();

        public ZipArchiveFile(string path)
        {
            _archive = ZipFile.Open(path, ZipArchiveMode.Read, Encoding.GetEncoding(ShiftJisCodePage));
            foreach (ZipArchiveEntry entry in _archive.Entries)
            {
                bool isDir = entry.FullName.EndsWith("/", StringComparison.Ordinal) || entry.FullName.EndsWith("\\", StringComparison.Ordinal);
                string normalized = NormalizePath(entry.FullName);
                if (normalized.Length == 0)
                {
                    continue;
                }
                _items.Add(new ArchiveItem
                {
                    Path = normalized,
                    IsDirectory = isDir,
                    Size = isDir ? 0 : entry.Length,
                    CompressedSize = isDir ? 0 : entry.CompressedLength,
                    LastWriteTime = entry.LastWriteTime.DateTime,
                    Tag = entry,
                });
            }
        }

        public override IReadOnlyList<ArchiveItem> Items { get { return _items; } }

        public override Stream OpenItem(ArchiveItem item)
        {
            return ((ZipArchiveEntry)item.Tag).Open();
        }

        public override void Dispose()
        {
            _archive.Dispose();
        }
    }

    /// <summary>rar(RAR4・RAR5)の読み取り。作る・書き換えはしない</summary>
    internal sealed class RarArchiveFile : ArchiveFile
    {
        private readonly IRarArchive _archive;
        private readonly List<ArchiveItem> _items = new List<ArchiveItem>();

        public RarArchiveFile(string path)
        {
            _archive = RarArchive.OpenArchive(path);
            foreach (var entry in _archive.Entries)
            {
                string normalized = NormalizePath(entry.Key ?? "");
                if (normalized.Length == 0)
                {
                    continue;
                }
                _items.Add(new ArchiveItem
                {
                    Path = normalized,
                    IsDirectory = entry.IsDirectory,
                    Size = entry.IsDirectory ? 0 : entry.Size,
                    CompressedSize = entry.IsDirectory ? 0 : entry.CompressedSize,
                    LastWriteTime = entry.LastModifiedTime,
                    Tag = entry,
                });
            }
        }

        public override IReadOnlyList<ArchiveItem> Items { get { return _items; } }

        public override Stream OpenItem(ArchiveItem item)
        {
            return ((SharpCompress.Archives.IArchiveEntry)item.Tag).OpenEntryStream();
        }

        public override void Dispose()
        {
            _archive.Dispose();
        }
    }
}
