using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ImageMagick;

namespace EpubImageConverter
{
    /// <summary>文字のページの組版(ページの大きさはピクセル)</summary>
    internal sealed class RenderOptions
    {
        public int PageWidth { get; set; } = 1200;
        public int PageHeight { get; set; } = 1700;
        public int FontSize { get; set; } = 36;
        public int Margin { get; set; } = 72;
    }

    internal sealed class ConvertOptions
    {
        // 変換元(フォルダとファイルが混在してよい)
        public List<string> Sources { get; set; } = new List<string>();
        public bool IncludeSubfolders { get; set; } = true;
        // この下に本ごとのフォルダ(EPUBのファイル名)を作る
        public string OutputFolder { get; set; }
        public bool Overwrite { get; set; }
        public RenderOptions Render { get; set; } = new RenderOptions();
    }

    internal sealed class ConvertProgress
    {
        public bool Enumerating { get; set; }
        public int BookCount { get; set; }
        // 1から数える
        public int BookNumber { get; set; }
        public int ItemCount { get; set; }
        public int ItemsDone { get; set; }
        // この本で書き出したPNGの枚数
        public int PagesWritten { get; set; }
        public string CurrentPath { get; set; }
    }

    internal sealed class ConvertResult
    {
        public int Total { get; set; }
        public int Converted { get; set; }
        public int Skipped { get; set; }
        public int PagesWritten { get; set; }
        // 「パス: 理由」の形
        public List<string> Failures { get; } = new List<string>();
        // 変換できた本ごとの「パス: 何枚」
        public List<string> Details { get; } = new List<string>();
        public bool Cancelled { get; set; }
    }

    // 1冊分の変換予定。出力先が他と重なるものは Conflict に理由を入れて変換しない
    internal sealed class BookJob
    {
        public string SourcePath { get; set; }
        public string OutputFolder { get; set; }
        public string Conflict { get; set; }
    }

    internal enum BookOutcome
    {
        Converted,
        Skipped,
    }

    /// <summary>文字・固定レイアウトのページを描いてPNGにする部品(本物はWebView2、テストでは偽物に差し替える)</summary>
    internal interface IPageRenderer
    {
        // 展開した本のフォルダを、このあと描くページの置き場として登録する
        Task OpenBookAsync(string bookFolder);

        // 1ページ分(spineの1項目)を描き、できたPNGを順に onPage へ渡す。文字のページは何枚にもなる
        Task RenderAsync(EpubPage page, RenderOptions options, Func<byte[], Task> onPage, CancellationToken token);

        Task CloseBookAsync();
    }

    /// <summary>
    /// EPUBを本ごとのフォルダにページ順のPNG(0001.png, 0002.png …)として書き出す。
    /// 画像だけのページは中の画像を取り出して(元の解像度のまま)PNGにし、文字のページはブラウザで組版して撮る。
    /// 書き出しは「出力先\本の名前.part」に作り、1冊ぜんぶ終わってから「本の名前」に改名するので、
    /// 途中で中止・失敗しても中途半端なフォルダは残らない(.part は片付ける)
    /// </summary>
    internal static class EpubConverter
    {
        public static readonly string[] Extensions = { ".epub" };
        public const string PartSuffix = ".part";

        // 画像ページの書き出しを同時に何枚まで走らせるか(描画は1枚ずつなので、その裏で進める)
        private const int _imageParallelism = 4;

        // PNGの圧縮レベル(0〜9)。HeifToPngと同じく、既定の7だと遅いので1にする
        private const string _pngCompressionLevel = "1";

        // 上書きのとき前の出力フォルダを片付ける方法(本物はごみ箱へ。テストでは普通に消す)
        internal static Action<string> RemoveOldOutput = SendToRecycleBin;

        public static bool IsEpub(string path)
        {
            string ext = Path.GetExtension(path);
            return Extensions.Any(e => string.Equals(e, ext, StringComparison.OrdinalIgnoreCase));
        }

        public static string GetBookFolder(string outputFolder, string sourcePath)
        {
            return Path.Combine(outputFolder, Path.GetFileNameWithoutExtension(sourcePath).TrimEnd('.', ' '));
        }

        public static string GetPageFileName(int pageNumber)
        {
            return pageNumber.ToString("0000") + ".png";
        }

        /// <summary>
        /// 変換元からEPUBを集めて変換予定を作る。読めないフォルダは failures に積んで続ける。
        /// 同じファイルを2回指定しても1回だけにし、別のフォルダにある同じ名前の本のように出力先が重なるものは先の1冊だけを変換する
        /// </summary>
        public static List<BookJob> PlanJobs(IEnumerable<string> sources, bool includeSubfolders, string outputFolder,
            List<string> failures, Action<int, string> onFound, CancellationToken token)
        {
            var seenSources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var outputOwners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var jobs = new List<BookJob>();
            foreach (string source in sources)
            {
                token.ThrowIfCancellationRequested();
                IEnumerable<string> files;
                if (Directory.Exists(source))
                {
                    files = EnumerateEpubFiles(source, includeSubfolders, failures, token);
                }
                else if (File.Exists(source))
                {
                    files = IsEpub(source) ? new[] { source } : new string[0];
                }
                else
                {
                    failures.Add(source + ": 見つかりません");
                    continue;
                }

                foreach (string file in files)
                {
                    string fullPath = Path.GetFullPath(file);
                    if (!seenSources.Add(fullPath))
                    {
                        continue;
                    }
                    var job = new BookJob { SourcePath = fullPath, OutputFolder = GetBookFolder(outputFolder, fullPath) };
                    string owner;
                    if (outputOwners.TryGetValue(job.OutputFolder, out owner))
                    {
                        job.Conflict = "出力先のフォルダ " + Path.GetFileName(job.OutputFolder) + " が " + owner + " の変換結果と重なるため変換しません";
                    }
                    else
                    {
                        outputOwners.Add(job.OutputFolder, fullPath);
                    }
                    jobs.Add(job);
                    onFound?.Invoke(jobs.Count, fullPath);
                }
            }
            return jobs;
        }

        // サブフォルダは自前でたどる(Directory.EnumerateFilesのAllDirectoriesは、読めないフォルダが1つあるとそこで全体が止まる)
        private static IEnumerable<string> EnumerateEpubFiles(string root, bool includeSubfolders, List<string> failures, CancellationToken token)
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
                foreach (string file in files.Where(IsEpub))
                {
                    yield return file;
                }
                // Stackなので逆順に積むと名前順にたどれる
                Array.Sort(subfolders, StringComparer.OrdinalIgnoreCase);
                for (int i = subfolders.Length - 1; i >= 0; i--)
                {
                    pending.Push(subfolders[i]);
                }
            }
        }

        public static async Task<ConvertResult> RunAsync(ConvertOptions options, IPageRenderer renderer,
            IProgress<ConvertProgress> progress, CancellationToken token)
        {
            var result = new ConvertResult();
            List<BookJob> jobs;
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
                BookJob job = jobs[i];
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
                    BookOutcome outcome = await ConvertBookAsync(job.SourcePath, job.OutputFolder, options.Overwrite, options.Render, renderer,
                        (done, count, written) =>
                        {
                            pages = written;
                            progress?.Report(new ConvertProgress
                            {
                                BookCount = jobs.Count,
                                BookNumber = bookNumber,
                                ItemsDone = done,
                                ItemCount = count,
                                PagesWritten = written,
                                CurrentPath = job.SourcePath,
                            });
                        }, token).ConfigureAwait(true);
                    if (outcome == BookOutcome.Converted)
                    {
                        result.Converted++;
                        result.PagesWritten += pages;
                        result.Details.Add(job.SourcePath + ": " + pages.ToString("N0") + " 枚 → " + job.OutputFolder);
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
                    result.Failures.Add(job.SourcePath + ": " + DescribeFailure(ex));
                }
            }
            return result;
        }

        /// <summary>
        /// 1冊を変換する。出力先のフォルダがあって上書きしないならSkipped。失敗は例外で返す。
        /// onPage は (spineの何項目目まで済んだか, spineの項目数, 書き出したPNGの枚数)
        /// </summary>
        public static async Task<BookOutcome> ConvertBookAsync(string epubPath, string bookFolder, bool overwrite, RenderOptions render,
            IPageRenderer renderer, Action<int, int, int> onPage, CancellationToken token)
        {
            if (Directory.Exists(bookFolder) && !overwrite)
            {
                return BookOutcome.Skipped;
            }
            if (File.Exists(bookFolder))
            {
                throw new IOException("出力先に同じ名前のファイル(" + bookFolder + ")があります");
            }

            string partFolder = bookFolder + PartSuffix;
            string workFolder = Path.Combine(Path.GetTempPath(), "EpubImageConverter", Guid.NewGuid().ToString("N"));
            bool opened = false;
            try
            {
                EpubBook book = await Task.Run(() => ExtractBook(epubPath, workFolder, token), token).ConfigureAwait(true);

                // 前回落ちたときの書きかけ(.part)は、このツールが作ったものなので消してから作り直す
                await Task.Run(() => DeleteFolder(partFolder)).ConfigureAwait(true);
                Directory.CreateDirectory(partFolder);

                await renderer.OpenBookAsync(workFolder).ConfigureAwait(true);
                opened = true;

                int written = 0;
                var imageTasks = new List<Task>();
                using (var throttle = new SemaphoreSlim(_imageParallelism))
                {
                    try
                    {
                        for (int i = 0; i < book.Pages.Count; i++)
                        {
                            token.ThrowIfCancellationRequested();
                            EpubPage page = book.Pages[i];
                            if (page.Kind == PageKind.Image)
                            {
                                string source = ToLocalPath(workFolder, page.ImagePath);
                                string output = Path.Combine(partFolder, GetPageFileName(++written));
                                await throttle.WaitAsync(token).ConfigureAwait(true);
                                imageTasks.Add(Task.Run(() =>
                                {
                                    try
                                    {
                                        WriteImageAsPng(source, output);
                                    }
                                    finally
                                    {
                                        throttle.Release();
                                    }
                                }));
                            }
                            else
                            {
                                await renderer.RenderAsync(page, render, async png =>
                                {
                                    string output = Path.Combine(partFolder, GetPageFileName(++written));
                                    await Task.Run(() => File.WriteAllBytes(output, png)).ConfigureAwait(true);
                                    onPage?.Invoke(i, book.Pages.Count, written);
                                }, token).ConfigureAwait(true);
                            }
                            onPage?.Invoke(i + 1, book.Pages.Count, written);
                        }
                    }
                    finally
                    {
                        // 中止・失敗のときも、走っている画像の書き出しが終わってから片付ける(書いている途中のファイルは消せない)
                        try
                        {
                            await Task.WhenAll(imageTasks).ConfigureAwait(true);
                        }
                        catch (Exception) when (token.IsCancellationRequested)
                        {
                            // 中止のときは画像の失敗は報告しない
                        }
                    }
                }

                if (Directory.Exists(bookFolder))
                {
                    RemoveOldOutput(bookFolder);
                }
                Directory.Move(partFolder, bookFolder);
                return BookOutcome.Converted;
            }
            catch
            {
                await Task.Run(() => DeleteFolder(partFolder)).ConfigureAwait(true);
                throw;
            }
            finally
            {
                if (opened)
                {
                    await renderer.CloseBookAsync().ConfigureAwait(true);
                }
                await Task.Run(() => DeleteFolder(workFolder)).ConfigureAwait(true);
            }
        }

        private const string NotZipMessage = "EPUB(zip)として開けません(ファイルが壊れているか、中身がEPUBではありません)";

        /// <summary>
        /// EPUB(zip)を開く。zipとして読めないときは、.NETの英語/OS言語のメッセージではなく日本語で固定の文言にする
        /// (日本語Windowsだと「中央ディレクトリの終わりレコードが見つかりません。」のような zip の語が無い文が出るため)
        /// </summary>
        private static ZipArchive OpenEpubZip(string epubPath)
        {
            try
            {
                return ZipFile.OpenRead(epubPath);
            }
            catch (InvalidDataException ex)
            {
                throw new InvalidDataException(NotZipMessage, ex);
            }
        }

        /// <summary>EPUBを作業フォルダに展開して、ページの並びを読む</summary>
        public static EpubBook ExtractBook(string epubPath, string workFolder, CancellationToken token)
        {
            using (ZipArchive zip = OpenEpubZip(epubPath))
            {
                EpubBook book = EpubBook.Read(zip);
                string root = Path.GetFullPath(workFolder).TrimEnd('\\') + "\\";
                Directory.CreateDirectory(root);
                foreach (ZipArchiveEntry entry in zip.Entries)
                {
                    token.ThrowIfCancellationRequested();
                    if (entry.FullName.EndsWith("/") || entry.FullName.EndsWith("\\"))
                    {
                        continue;
                    }
                    string destination;
                    try
                    {
                        destination = Path.GetFullPath(Path.Combine(root, entry.FullName.Replace('/', '\\')));
                    }
                    catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
                    {
                        // Windowsで使えない文字の入った名前は、ページから参照されていなければ要らないので飛ばす
                        continue;
                    }
                    // 「../../」で作業フォルダの外へ書かせるzipは受け付けない
                    if (!destination.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException("作業フォルダの外を指すファイル名が入っています(" + entry.FullName + ")");
                    }
                    Directory.CreateDirectory(Path.GetDirectoryName(destination));
                    try
                    {
                        entry.ExtractToFile(destination, true);
                    }
                    catch (InvalidDataException ex)
                    {
                        // 目次は読めても中身だけ壊れているとき、.NETの分かりにくい文がそのまま出ないようにする
                        throw new InvalidDataException("中のファイル(" + entry.FullName + ")が壊れていて取り出せません", ex);
                    }
                }
                return book;
            }
        }

        public static string ToLocalPath(string workFolder, string zipPath)
        {
            return Path.Combine(workFolder, zipPath.Replace('/', '\\'));
        }

        /// <summary>画像1枚をPNGにする。撮影情報などのメタデータは持っていかない(カラープロファイルだけ残す)</summary>
        public static void WriteImageAsPng(string sourcePath, string outputPath)
        {
            using (var image = new MagickImage(sourcePath))
            {
                foreach (string profileName in image.ProfileNames.ToList())
                {
                    if (!string.Equals(profileName, "icc", StringComparison.OrdinalIgnoreCase))
                    {
                        image.RemoveProfile(profileName);
                    }
                }
                foreach (string attributeName in image.AttributeNames.ToList())
                {
                    image.RemoveAttribute(attributeName);
                }
                image.Settings.SetDefine(MagickFormat.Png, "compression-level", _pngCompressionLevel);
                image.Write(outputPath, MagickFormat.Png);
            }
        }

        private static void DeleteFolder(string folder)
        {
            try
            {
                if (Directory.Exists(folder))
                {
                    Directory.Delete(folder, true);
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // 片付けに失敗しても変換結果には関係ないので続ける(作業フォルダはTEMPの中)
            }
        }

        private static void SendToRecycleBin(string folder)
        {
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(folder,
                Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        }

        private static bool IsBookFailure(Exception ex)
        {
            return ex is IOException || ex is UnauthorizedAccessException || ex is InvalidDataException
                || ex is MagickException || ex is RenderException || ex is System.Xml.XmlException;
        }

        // 英語で長いエラー文は、何が起きたかわかる日本語にする
        private static string DescribeFailure(Exception ex)
        {
            if (ex is MagickException)
            {
                return "中の画像が読めません(EPUBが壊れているか、対応していない画像形式です)";
            }
            return ex.Message;
        }
    }

    /// <summary>ページの描画に失敗した(その本は失敗として次の本へ進む)</summary>
    internal sealed class RenderException : Exception
    {
        public RenderException(string message) : base(message)
        {
        }

        public RenderException(string message, Exception inner) : base(message, inner)
        {
        }
    }
}
