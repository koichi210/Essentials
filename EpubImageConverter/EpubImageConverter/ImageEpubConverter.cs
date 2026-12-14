using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ImageMagick;

namespace EpubImageConverter
{
    internal sealed class ImageEpubOptions
    {
        // 変換元(画像の入ったフォルダ・zip・cbz。混在してよい)
        public List<string> Sources { get; set; } = new List<string>();
        public bool IncludeSubfolders { get; set; } = true;
        // この下に「本の名前.epub」を作る
        public string OutputFolder { get; set; }
        public bool Overwrite { get; set; }
        // 右から左に読む本(縦書き・漫画)か。false なら左から右
        public bool RightToLeft { get; set; } = true;
    }

    // 1冊分の変換予定。出力先が他と重なるものは Conflict に理由を入れて変換しない
    internal sealed class ImageBookJob
    {
        // 画像の入ったフォルダ、またはzip/cbz
        public string SourcePath { get; set; }
        public bool IsArchive { get; set; }
        public string OutputPath { get; set; }
        public string Conflict { get; set; }
    }

    /// <summary>1ページ分の画像(読み出しは変換するときまで遅らせる)</summary>
    internal sealed class PageSource
    {
        public string Name { get; set; }
        public Func<byte[]> Read { get; set; }
    }

    /// <summary>
    /// PNG/JPEG などの画像ページの本(フォルダ・zip・cbz)を、1ファイルの固定レイアウトEPUBにまとめる。
    /// 画像は作り直さずそのまま入れる(PNG・JPEG・GIF。WebPなどEPUBで使えない形式だけPNGにする)ので、画質は変わらない。
    /// 書き出しは「本の名前.epub.part」に作り、できあがってから「本の名前.epub」に改名するので、
    /// 途中で中止・失敗しても中途半端なEPUBは残らない
    /// </summary>
    internal static class ImageEpubConverter
    {
        public static readonly string[] ImageExtensions = { ".png", ".jpg", ".jpeg", ".gif", ".webp" };
        public static readonly string[] ArchiveExtensions = { ".zip", ".cbz" };
        public const string EpubExtension = ".epub";
        public const string PartSuffix = ".part";

        // 上書きのとき前のEPUBを片付ける方法(本物はごみ箱へ。テストでは普通に消す)
        internal static Action<string> RemoveOldOutput = SendToRecycleBin;

        public static bool IsImage(string path)
        {
            return HasExtension(path, ImageExtensions);
        }

        public static bool IsArchive(string path)
        {
            return HasExtension(path, ArchiveExtensions);
        }

        private static bool HasExtension(string path, string[] extensions)
        {
            string ext = Path.GetExtension(path);
            return extensions.Any(e => string.Equals(e, ext, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>本の名前(フォルダ名、またはzipの拡張子を除いた名前)</summary>
        public static string GetBookName(string sourcePath, bool isArchive)
        {
            string name = isArchive
                ? Path.GetFileNameWithoutExtension(sourcePath)
                : Path.GetFileName(sourcePath.TrimEnd('\\', '/'));
            name = (name ?? "").TrimEnd('.', ' ');
            // ドライブの直下(D:\)のようにフォルダ名がないときの名前
            return name.Length == 0 ? "images" : name;
        }

        public static string GetEpubPath(string outputFolder, string sourcePath, bool isArchive)
        {
            return Path.Combine(outputFolder, GetBookName(sourcePath, isArchive) + EpubExtension);
        }

        // *******************************************************************************
        // 変換元の集め方

        /// <summary>
        /// 変換元から「画像の本」を集めて変換予定を作る。画像の入ったフォルダ1つが1冊、zip・cbz1つが1冊。
        /// 画像ファイルを指定したときは、それが入っているフォルダ1冊として扱う。読めないフォルダは failures に積んで続ける。
        /// 同じものを2回指定しても1回だけにし、出力先のEPUB名が重なるものは先の1冊だけを変換する
        /// </summary>
        public static List<ImageBookJob> PlanJobs(IEnumerable<string> sources, bool includeSubfolders, string outputFolder,
            List<string> failures, Action<int, string> onFound, CancellationToken token)
        {
            var seenSources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var outputOwners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var jobs = new List<ImageBookJob>();
            foreach (string source in sources)
            {
                token.ThrowIfCancellationRequested();
                IEnumerable<Tuple<string, bool>> books;
                if (Directory.Exists(source))
                {
                    books = EnumerateBooks(source, includeSubfolders, failures, token);
                }
                else if (File.Exists(source))
                {
                    if (IsArchive(source))
                    {
                        books = new[] { Tuple.Create(source, true) };
                    }
                    else if (IsImage(source))
                    {
                        books = new[] { Tuple.Create(Path.GetDirectoryName(Path.GetFullPath(source)), false) };
                    }
                    else
                    {
                        books = new Tuple<string, bool>[0];
                    }
                }
                else
                {
                    failures.Add(source + ": 見つかりません");
                    continue;
                }

                foreach (Tuple<string, bool> book in books)
                {
                    string fullPath = Path.GetFullPath(book.Item1);
                    if (!seenSources.Add(fullPath))
                    {
                        continue;
                    }
                    var job = new ImageBookJob
                    {
                        SourcePath = fullPath,
                        IsArchive = book.Item2,
                        OutputPath = GetEpubPath(outputFolder, fullPath, book.Item2),
                    };
                    string owner;
                    if (outputOwners.TryGetValue(job.OutputPath, out owner))
                    {
                        job.Conflict = "出力先のEPUB " + Path.GetFileName(job.OutputPath) + " が " + owner + " の変換結果と重なるため変換しません";
                    }
                    else
                    {
                        outputOwners.Add(job.OutputPath, fullPath);
                    }
                    jobs.Add(job);
                    onFound?.Invoke(jobs.Count, fullPath);
                }
            }
            return jobs;
        }

        // サブフォルダは自前でたどる(Directory.EnumerateFilesのAllDirectoriesは、読めないフォルダが1つあるとそこで全体が止まる)
        private static IEnumerable<Tuple<string, bool>> EnumerateBooks(string root, bool includeSubfolders, List<string> failures, CancellationToken token)
        {
            var pending = new Stack<string>();
            pending.Push(root);
            while (pending.Count > 0)
            {
                token.ThrowIfCancellationRequested();
                string folder = pending.Pop();
                string[] files;
                string[] subfolders;
                try
                {
                    files = Directory.GetFiles(folder);
                    subfolders = includeSubfolders ? Directory.GetDirectories(folder) : new string[0];
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    failures.Add(folder + ": フォルダを読めません(" + ex.Message + ")");
                    continue;
                }

                Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                if (files.Any(IsImage))
                {
                    yield return Tuple.Create(folder, false);
                }
                foreach (string file in files.Where(IsArchive))
                {
                    yield return Tuple.Create(file, true);
                }
                // Stackなので逆順に積むと名前順にたどれる
                Array.Sort(subfolders, StringComparer.OrdinalIgnoreCase);
                for (int i = subfolders.Length - 1; i >= 0; i--)
                {
                    pending.Push(subfolders[i]);
                }
            }
        }

        // *******************************************************************************
        // 変換

        public static async Task<ConvertResult> RunAsync(ImageEpubOptions options, IProgress<ConvertProgress> progress, CancellationToken token)
        {
            var result = new ConvertResult();
            List<ImageBookJob> jobs;
            try
            {
                jobs = await Task.Run(() => PlanJobs(options.Sources, options.IncludeSubfolders, options.OutputFolder, result.Failures,
                    (count, path) => progress?.Report(new ConvertProgress { Enumerating = true, BookCount = count, CurrentPath = path }),
                    token)).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                result.Cancelled = true;
                return result;
            }

            result.Total = jobs.Count;
            for (int i = 0; i < jobs.Count; i++)
            {
                ImageBookJob job = jobs[i];
                if (token.IsCancellationRequested)
                {
                    result.Cancelled = true;
                    break;
                }
                if (job.Conflict != null)
                {
                    result.Failures.Add(job.SourcePath + ": " + job.Conflict);
                    continue;
                }

                int bookNumber = i + 1;
                try
                {
                    int pages = 0;
                    BookOutcome outcome = await ConvertBookAsync(job, options.Overwrite, options.RightToLeft,
                        (done, count) =>
                        {
                            pages = done;
                            progress?.Report(new ConvertProgress
                            {
                                BookCount = jobs.Count,
                                BookNumber = bookNumber,
                                ItemsDone = done,
                                ItemCount = count,
                                PagesWritten = done,
                                CurrentPath = job.SourcePath,
                            });
                        }, token).ConfigureAwait(true);
                    if (outcome == BookOutcome.Converted)
                    {
                        result.Converted++;
                        result.PagesWritten += pages;
                        result.Details.Add(job.SourcePath + ": " + pages.ToString("N0") + " ページ → " + job.OutputPath);
                    }
                    else
                    {
                        result.Skipped++;
                    }
                }
                catch (OperationCanceledException)
                {
                    result.Cancelled = true;
                    break;
                }
                catch (Exception ex) when (IsBookFailure(ex))
                {
                    result.Failures.Add(job.SourcePath + ": " + ex.Message);
                }
            }
            return result;
        }

        /// <summary>
        /// 1冊をEPUBにする。出力先のEPUBがあって上書きしないならSkipped。失敗は例外で返す。
        /// onPage は (入れたページ数, 全ページ数)
        /// </summary>
        public static async Task<BookOutcome> ConvertBookAsync(ImageBookJob job, bool overwrite, bool rightToLeft,
            Action<int, int> onPage, CancellationToken token)
        {
            string epubPath = job.OutputPath;
            if (File.Exists(epubPath) && !overwrite)
            {
                return BookOutcome.Skipped;
            }
            if (Directory.Exists(epubPath))
            {
                throw new IOException("出力先に同じ名前のフォルダ(" + epubPath + ")があります");
            }

            string partPath = epubPath + PartSuffix;
            try
            {
                int pages = await Task.Run(() => BuildEpub(job, partPath, rightToLeft, onPage, token), token).ConfigureAwait(true);
                if (pages == 0)
                {
                    throw new InvalidDataException("画像(PNG・JPEG・GIF・WebP)が入っていません");
                }

                if (File.Exists(epubPath))
                {
                    RemoveOldOutput(epubPath);
                }
                File.Move(partPath, epubPath);
                return BookOutcome.Converted;
            }
            catch
            {
                DeleteFile(partPath);
                throw;
            }
        }

        // 画像を集めてEPUBを書く。入れたページ数を返す
        private static int BuildEpub(ImageBookJob job, string partPath, bool rightToLeft, Action<int, int> onPage, CancellationToken token)
        {
            string title = GetBookName(job.SourcePath, job.IsArchive);
            if (job.IsArchive)
            {
                ZipArchive archive;
                try
                {
                    archive = ZipFile.OpenRead(job.SourcePath);
                }
                catch (InvalidDataException)
                {
                    throw new InvalidDataException("画像のzipとして開けません(ファイルが壊れているか、zipではありません)");
                }
                using (archive)
                {
                    return WriteEpub(partPath, title, ListArchivePages(archive), rightToLeft, onPage, token);
                }
            }
            return WriteEpub(partPath, title, ListFolderPages(job.SourcePath), rightToLeft, onPage, token);
        }

        public static List<PageSource> ListFolderPages(string folder)
        {
            string[] files = Directory.GetFiles(folder).Where(IsImage).ToArray();
            Array.Sort(files, (a, b) => NaturalComparer.Instance.Compare(Path.GetFileName(a), Path.GetFileName(b)));
            return files.Select(file => new PageSource { Name = Path.GetFileName(file), Read = () => File.ReadAllBytes(file) }).ToList();
        }

        public static List<PageSource> ListArchivePages(ZipArchive archive)
        {
            var entries = archive.Entries
                .Where(e => e.Name.Length > 0 && IsImage(e.Name)
                    && !e.FullName.StartsWith("__MACOSX/", StringComparison.OrdinalIgnoreCase) && !e.Name.StartsWith("._", StringComparison.Ordinal))
                .ToList();
            entries.Sort((a, b) => NaturalComparer.Instance.Compare(a.FullName, b.FullName));
            return entries.Select(entry => new PageSource { Name = entry.FullName, Read = () => ReadEntry(entry) }).ToList();
        }

        private static byte[] ReadEntry(ZipArchiveEntry entry)
        {
            using (Stream stream = entry.Open())
            using (var buffer = new MemoryStream(entry.Length > 0 && entry.Length < int.MaxValue ? (int)entry.Length : 0))
            {
                stream.CopyTo(buffer);
                return buffer.ToArray();
            }
        }

        /// <summary>ページの並びからEPUBを書く。ページがなければ何も書かず0を返す</summary>
        public static int WriteEpub(string path, string title, List<PageSource> pages, bool rightToLeft, Action<int, int> onPage, CancellationToken token)
        {
            if (pages.Count == 0)
            {
                return 0;
            }

            var manifest = new StringBuilder();
            var spine = new StringBuilder();
            string firstPageFile = null;
            string coverId = null;
            using (var writer = new ZipFileWriter(new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None)))
            {
                // OCFの決まり: 最初のファイルは無圧縮の mimetype
                writer.AddStored("mimetype", Encoding.ASCII.GetBytes("application/epub+zip"));
                writer.AddCompressed("META-INF/container.xml", Utf8(EpubXml.Container()));

                for (int i = 0; i < pages.Count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    PreparedImage image = PrepareImage(pages[i]);
                    string number = (i + 1).ToString("0000");
                    string imageFile = "images/i" + number + image.Extension;
                    string pageFile = "p" + number + ".xhtml";
                    string imageId = "i" + number;
                    string pageId = "p" + number;

                    writer.AddStored("OEBPS/" + imageFile, image.Data);
                    writer.AddCompressed("OEBPS/" + pageFile, Utf8(EpubXml.Page(title, imageFile, image.Width, image.Height)));

                    manifest.Append("    <item id=\"" + imageId + "\" href=\"" + imageFile + "\" media-type=\"" + image.MediaType + "\""
                        + (i == 0 ? " properties=\"cover-image\"" : "") + "/>\n");
                    manifest.Append("    <item id=\"" + pageId + "\" href=\"" + pageFile + "\" media-type=\"application/xhtml+xml\"/>\n");
                    spine.Append("    <itemref idref=\"" + pageId + "\"/>\n");
                    if (i == 0)
                    {
                        firstPageFile = pageFile;
                        coverId = imageId;
                    }
                    onPage?.Invoke(i + 1, pages.Count);
                }

                string identifier = "urn:uuid:" + Guid.NewGuid().ToString("D");
                writer.AddCompressed("OEBPS/nav.xhtml", Utf8(EpubXml.Nav(title, firstPageFile)));
                writer.AddCompressed("OEBPS/toc.ncx", Utf8(EpubXml.Ncx(title, firstPageFile, identifier)));
                writer.AddCompressed("OEBPS/content.opf", Utf8(EpubXml.Package(title, identifier, coverId, manifest.ToString(), spine.ToString(), rightToLeft)));
                writer.Finish();
            }
            return pages.Count;
        }

        private static byte[] Utf8(string text)
        {
            return new UTF8Encoding(false).GetBytes(text);
        }

        private sealed class PreparedImage
        {
            public byte[] Data;
            public string Extension;
            public string MediaType;
            public int Width;
            public int Height;
        }

        // 画像の形式と大きさを調べる。PNG・JPEG・GIFはそのまま入れ、EPUBで使えない形式(WebPなど)だけPNGにする
        private static PreparedImage PrepareImage(PageSource page)
        {
            byte[] data = page.Read();
            try
            {
                var info = new MagickImageInfo(data);
                int width = (int)info.Width;
                int height = (int)info.Height;
                if (width <= 0 || height <= 0)
                {
                    throw new InvalidDataException(page.Name + " の大きさが読めません");
                }

                switch (info.Format)
                {
                    case MagickFormat.Png:
                        return new PreparedImage { Data = data, Extension = ".png", MediaType = "image/png", Width = width, Height = height };
                    case MagickFormat.Jpeg:
                    case MagickFormat.Jpg:
                        // 撮影時の向き(EXIF)が横倒しのJPEGは、リーダーが回して表示するので縦横を入れ替えて申告する
                        if (IsTransposed(info.Orientation))
                        {
                            int swap = width;
                            width = height;
                            height = swap;
                        }
                        return new PreparedImage { Data = data, Extension = ".jpg", MediaType = "image/jpeg", Width = width, Height = height };
                    case MagickFormat.Gif:
                    case MagickFormat.Gif87:
                        return new PreparedImage { Data = data, Extension = ".gif", MediaType = "image/gif", Width = width, Height = height };
                    default:
                        using (var image = new MagickImage(data))
                        {
                            image.AutoOrient();
                            foreach (string attributeName in image.AttributeNames.ToList())
                            {
                                image.RemoveAttribute(attributeName);
                            }
                            return new PreparedImage
                            {
                                Data = image.ToByteArray(MagickFormat.Png),
                                Extension = ".png",
                                MediaType = "image/png",
                                Width = (int)image.Width,
                                Height = (int)image.Height,
                            };
                        }
                }
            }
            catch (MagickException)
            {
                throw new InvalidDataException(page.Name + " は画像として読めません(壊れているか、対応していない形式です)");
            }
        }

        private static bool IsTransposed(OrientationType orientation)
        {
            return orientation == OrientationType.LeftTop || orientation == OrientationType.RightTop
                || orientation == OrientationType.RightBottom || orientation == OrientationType.LeftBottom;
        }

        private static void DeleteFile(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // 片付けに失敗しても変換結果には関係ないので続ける
            }
        }

        private static void SendToRecycleBin(string path)
        {
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path,
                Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        }

        private static bool IsBookFailure(Exception ex)
        {
            return ex is IOException || ex is UnauthorizedAccessException || ex is InvalidDataException || ex is MagickException;
        }
    }

    /// <summary>EPUB(固定レイアウト)の中に入れるXMLを作る</summary>
    internal static class EpubXml
    {
        public static string Escape(string text)
        {
            // XMLで使えない制御文字は、フォルダ名には入らないが念のため落とす
            var clean = new StringBuilder();
            foreach (char c in text)
            {
                if (c >= 0x20 || c == '\t' || c == '\n' || c == '\r')
                {
                    clean.Append(c);
                }
            }
            return SecurityElement.Escape(clean.ToString());
        }

        public static string Container()
        {
            return "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
                + "<container version=\"1.0\" xmlns=\"urn:oasis:names:tc:opendocument:xmlns:container\">\n"
                + "  <rootfiles>\n"
                + "    <rootfile full-path=\"OEBPS/content.opf\" media-type=\"application/oebps-package+xml\"/>\n"
                + "  </rootfiles>\n"
                + "</container>\n";
        }

        // 画像1枚だけのページ。viewport(ページの大きさ)は画像のピクセル数に合わせる
        public static string Page(string title, string imageFile, int width, int height)
        {
            return "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
                + "<!DOCTYPE html>\n"
                + "<html xmlns=\"http://www.w3.org/1999/xhtml\" xml:lang=\"ja\" lang=\"ja\">\n"
                + "<head>\n"
                + "  <meta charset=\"UTF-8\"/>\n"
                + "  <title>" + Escape(title) + "</title>\n"
                + "  <meta name=\"viewport\" content=\"width=" + width + ", height=" + height + "\"/>\n"
                + "  <style type=\"text/css\">\n"
                + "    html, body { margin: 0; padding: 0; width: " + width + "px; height: " + height + "px; }\n"
                + "    img { display: block; margin: 0; padding: 0; width: " + width + "px; height: " + height + "px; }\n"
                + "  </style>\n"
                + "</head>\n"
                + "<body>\n"
                + "  <img src=\"" + imageFile + "\" alt=\"\"/>\n"
                + "</body>\n"
                + "</html>\n";
        }

        public static string Nav(string title, string firstPageFile)
        {
            return "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
                + "<!DOCTYPE html>\n"
                + "<html xmlns=\"http://www.w3.org/1999/xhtml\" xmlns:epub=\"http://www.idpf.org/2007/ops\" xml:lang=\"ja\" lang=\"ja\">\n"
                + "<head>\n"
                + "  <meta charset=\"UTF-8\"/>\n"
                + "  <title>" + Escape(title) + "</title>\n"
                + "</head>\n"
                + "<body>\n"
                + "  <nav epub:type=\"toc\" id=\"toc\">\n"
                + "    <ol>\n"
                + "      <li><a href=\"" + firstPageFile + "\">" + Escape(title) + "</a></li>\n"
                + "    </ol>\n"
                + "  </nav>\n"
                + "</body>\n"
                + "</html>\n";
        }

        // EPUB2系のリーダー向けの目次
        public static string Ncx(string title, string firstPageFile, string identifier)
        {
            return "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
                + "<ncx xmlns=\"http://www.daisy.org/z3986/2005/ncx/\" version=\"2005-1\" xml:lang=\"ja\">\n"
                + "  <head>\n"
                + "    <meta name=\"dtb:uid\" content=\"" + Escape(identifier) + "\"/>\n"
                + "    <meta name=\"dtb:depth\" content=\"1\"/>\n"
                + "    <meta name=\"dtb:totalPageCount\" content=\"0\"/>\n"
                + "    <meta name=\"dtb:maxPageNumber\" content=\"0\"/>\n"
                + "  </head>\n"
                + "  <docTitle><text>" + Escape(title) + "</text></docTitle>\n"
                + "  <navMap>\n"
                + "    <navPoint id=\"navPoint-1\" playOrder=\"1\">\n"
                + "      <navLabel><text>" + Escape(title) + "</text></navLabel>\n"
                + "      <content src=\"" + firstPageFile + "\"/>\n"
                + "    </navPoint>\n"
                + "  </navMap>\n"
                + "</ncx>\n";
        }

        public static string Package(string title, string identifier, string coverId, string manifestItems, string spineItems, bool rightToLeft)
        {
            string modified = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
            return "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
                + "<package xmlns=\"http://www.idpf.org/2007/opf\" version=\"3.0\" unique-identifier=\"bookid\" xml:lang=\"ja\""
                + " prefix=\"rendition: http://www.idpf.org/vocab/rendition/#\">\n"
                + "  <metadata xmlns:dc=\"http://purl.org/dc/elements/1.1/\">\n"
                + "    <dc:identifier id=\"bookid\">" + Escape(identifier) + "</dc:identifier>\n"
                + "    <dc:title>" + Escape(title) + "</dc:title>\n"
                + "    <dc:language>ja</dc:language>\n"
                + "    <meta property=\"dcterms:modified\">" + modified + "</meta>\n"
                + "    <meta property=\"rendition:layout\">pre-paginated</meta>\n"
                + "    <meta property=\"rendition:orientation\">auto</meta>\n"
                + "    <meta name=\"cover\" content=\"" + coverId + "\"/>\n"
                + "  </metadata>\n"
                + "  <manifest>\n"
                + "    <item id=\"nav\" href=\"nav.xhtml\" media-type=\"application/xhtml+xml\" properties=\"nav\"/>\n"
                + "    <item id=\"ncx\" href=\"toc.ncx\" media-type=\"application/x-dtbncx+xml\"/>\n"
                + manifestItems
                + "  </manifest>\n"
                + "  <spine toc=\"ncx\" page-progression-direction=\"" + (rightToLeft ? "rtl" : "ltr") + "\">\n"
                + spineItems
                + "  </spine>\n"
                + "</package>\n";
        }
    }

    /// <summary>ファイル名を「2」が「10」より前に来る並び(数字は数の大きさで比べる)にする</summary>
    internal sealed class NaturalComparer : IComparer<string>
    {
        public static readonly NaturalComparer Instance = new NaturalComparer();

        public int Compare(string x, string y)
        {
            int i = 0;
            int j = 0;
            while (i < x.Length && j < y.Length)
            {
                if (char.IsDigit(x[i]) && char.IsDigit(y[j]))
                {
                    int startX = i;
                    int startY = j;
                    while (i < x.Length && char.IsDigit(x[i]))
                    {
                        i++;
                    }
                    while (j < y.Length && char.IsDigit(y[j]))
                    {
                        j++;
                    }
                    // 先頭の0を除いた桁数が多いほど大きい。同じ桁数なら文字で比べる
                    string digitsX = x.Substring(startX, i - startX).TrimStart('0');
                    string digitsY = y.Substring(startY, j - startY).TrimStart('0');
                    int byLength = digitsX.Length.CompareTo(digitsY.Length);
                    if (byLength != 0)
                    {
                        return byLength;
                    }
                    int byDigits = string.CompareOrdinal(digitsX, digitsY);
                    if (byDigits != 0)
                    {
                        return byDigits;
                    }
                }
                else
                {
                    int byChar = char.ToUpperInvariant(x[i]).CompareTo(char.ToUpperInvariant(y[j]));
                    if (byChar != 0)
                    {
                        return byChar;
                    }
                    i++;
                    j++;
                }
            }
            int byRest = (x.Length - i).CompareTo(y.Length - j);
            // 数として同じ(001 と 1)ときは、元の文字列で順番を決める(並びが毎回同じになるように)
            return byRest != 0 ? byRest : string.CompareOrdinal(x, y);
        }
    }
}
