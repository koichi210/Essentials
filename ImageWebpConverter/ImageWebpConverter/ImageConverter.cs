using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ImageMagick;
using StandardTemplate;

namespace ImageWebpConverter
{
    internal enum ConvertMode
    {
        // PNG / JPEG → WebP
        ToWebp,
        // WebP → PNG
        ToPng,
    }

    internal sealed class ConvertOptions
    {
        public ConvertMode Mode { get; set; } = ConvertMode.ToWebp;
        // 変換元(フォルダ・画像ファイル・zipが混在してよい)
        public List<string> Sources { get; set; } = new List<string>();
        public bool IncludeSubfolders { get; set; } = true;
        public bool Overwrite { get; set; }
        // 元を残すか。true のとき元には一切触らず、フォルダは「名前_webp」、zipは「名前_webp.zip」、画像は「名前_webp.webp」を作る
        // (PNGへの変換は _png)。false のときは、変換できた画像の元ファイルを消し、zipは変換後のzipで上書きする
        public bool KeepBackup { get; set; } = true;
        // 「名前_webp」を作る場所。null なら元と同じ場所。KeepBackup が false のときは使わない
        public string OutputFolder { get; set; }
        public bool KeepTimestamps { get; set; } = true;
        public int MaxParallelism { get; set; } = 1;
        // WebPの画質(1〜100)。PNGへの変換のときと、Lossless で変換する画像には使わない
        public int Quality { get; set; } = 85;
        public bool Lossless { get; set; }
        // Lossless でも JPEG は画質指定で変換する(JPEGをロスレスにすると元より大きくなりがちなため)
        public bool JpegAlwaysLossy { get; set; } = true;
        // WebPにしても小さくならない画像は、変換せず元のまま残す(PNGへの変換には使わない)
        public bool KeepOriginalIfNotSmaller { get; set; }
    }

    internal sealed class ConvertProgress
    {
        public bool Enumerating { get; set; }
        // 元を残すフォルダの変換で、新しいフォルダへコピー中
        public bool Copying { get; set; }
        public int Total { get; set; }
        public int Done { get; set; }
        public string CurrentPath { get; set; }
        // zipの中身の進み具合(いま処理中のzipがあるときだけ)。バーが1ファイルごとにしか動かないのを防ぐ
        public int SubDone { get; set; }
        public int SubTotal { get; set; }
    }

    internal sealed class ConvertResult
    {
        // 変換予定のファイル数(画像ファイル＋zip)
        public int Total { get; set; }
        public int Converted { get; set; }
        public int Skipped { get; set; }
        // 変換した画像の枚数(zipの中の分も含む)と、その変換前後の合計サイズ
        public int Images { get; set; }
        public long InputBytes { get; set; }
        public long OutputBytes { get; set; }
        // WebPにしても小さくならないので元のまま残した画像の枚数。そのサイズは InputBytes と OutputBytes の両方に入る
        public int KeptOriginals { get; set; }
        // 「パス: 理由」の形
        public List<string> Failures { get; } = new List<string>();
        // 失敗ではないが知らせたいこと(「名前_webp」がすでにあるので飛ばした、など)
        public List<string> Notes { get; } = new List<string>();
        public bool Cancelled { get; set; }
    }

    internal enum JobKind
    {
        Image,
        Zip,
    }

    // 1ファイル分の変換予定。出力先が他と重なるものは Conflict に理由を入れて変換しない
    internal sealed class ConvertJob
    {
        public string SourcePath { get; set; }
        public string OutputPath { get; set; }
        public JobKind Kind { get; set; }
        public string Conflict { get; set; }
    }

    internal enum JobOutcome
    {
        Converted,
        // 出力がすでにある
        SkippedExists,
        // zipに変換できる画像が1枚もない
        SkippedNoImages,
        // どの画像もWebPにすると小さくならないので、何も書かなかった
        KeptOriginal,
    }

    // 変換できない理由をそのまま利用者に見せたいときの例外
    internal sealed class ConvertFailedException : Exception
    {
        public ConvertFailedException(string message) : base(message)
        {
        }
    }

    /// <summary>
    /// PNG / JPEG を WebP に、または WebP を PNG に変換する(向きは ConvertOptions.Mode)。画像ファイルは同じフォルダに同名の .webp(.png) を作り、
    /// ConvertOptions.KeepBackup が true のときは元に一切触らず、「名前_webp」(PNGへの変換は「名前_png」)のフォルダ・zip・画像を新しく作る
    /// (フォルダは画像以外のファイルもコピーする)。false のときは変換できた元の画像を消し、zipは上書きする。
    /// zip は中の変換元の画像だけを .webp(.png) に差し替えた新しい zip にする(それ以外のファイルはそのまま入れる)。
    /// zip は解凍せず、メモリ上で1枚ずつ読んで変換した結果を一時ファイルの zip に書き、最後に名前を付けるので、
    /// 一時フォルダは要らず、途中で止めても元の zip は変わらない(変換結果が壊れた zip になって元を失うことがない)。
    /// 撮影位置などのメタデータ(EXIF・XMP)は変換後に残さず、色のプロファイル(ICC)だけ持っていく。
    /// </summary>
    internal static class ImageConverter
    {
        // PNG・JPEG → WebP のときの変換元
        public static readonly string[] ImageExtensions = { ".png", ".jpg", ".jpeg" };
        // WebP → PNG のときの変換元
        public static readonly string[] WebpExtensions = { ".webp" };
        public const string ZipExtension = ".zip";
        // 以前のバージョンが元のzipを残した名前。フォルダをまとめて変換するときは対象にしない
        private const string _oldBackupSuffix = "_org";

        // WebPの仕様上の最大の幅・高さ
        private const int _maxWebpDimension = 16383;

        // 進捗の通知は間引く(1件ごとに出すと数千件で画面が詰まる)
        private const int _progressIntervalMs = 100;

        // ウイルス対策ソフトやエクスプローラーが一瞬開いているだけで失敗する操作を、やり直すまでの待ち時間(合計約3秒)
        private static readonly int[] _retryDelaysMs = { 100, 200, 400, 800, 1600 };

        // 日本のzip(Windows標準の圧縮など)は名前が Shift_JIS のことがある。UTF-8 の印が付いていればそちらが優先される。
        // 書くときは文字コードを指定しない(英数字だけの名前はそのまま、日本語を含む名前は UTF-8 の印付きで書かれ、どのソフトでも読める。
        // UTF-8 を明示して指定すると .NET Framework は印を付けないので、指定してはいけない)
        private const int _shiftJisCodePage = 932;

        public static string[] SourceExtensions(ConvertMode mode)
        {
            return mode == ConvertMode.ToPng ? WebpExtensions : ImageExtensions;
        }

        /// <summary>この向きの変換元になる画像か(ToWebp なら PNG/JPEG、ToPng なら WebP)</summary>
        public static bool IsImage(string path, ConvertMode mode = ConvertMode.ToWebp)
        {
            return HasExtension(path, SourceExtensions(mode));
        }

        private static string OutputExtension(ConvertMode mode)
        {
            return mode == ConvertMode.ToPng ? ".png" : ".webp";
        }

        public static bool IsZip(string path)
        {
            return HasExtension(path, new[] { ZipExtension });
        }

        private static bool HasExtension(string path, string[] extensions)
        {
            string ext = Path.GetExtension(path);
            return extensions.Any(e => string.Equals(e, ext, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>元を残すときに、新しく作るものの名前に付ける文字</summary>
        public static string OutputSuffix(ConvertMode mode)
        {
            return mode == ConvertMode.ToPng ? "_png" : "_webp";
        }

        /// <summary>
        /// 画像ファイル・zip の変換結果の場所。keepSource なら「名前_webp」、そうでなければ元の名前(画像は拡張子だけ変える)。
        /// outputFolder は「名前_webp」を作る場所で、null なら元と同じ場所(keepSource のときだけ使う)
        /// </summary>
        public static string GetOutputPath(string sourcePath, ConvertMode mode = ConvertMode.ToWebp, bool keepSource = false, string outputFolder = null)
        {
            if (IsZip(sourcePath) && !keepSource)
            {
                return sourcePath;
            }
            string extension = IsZip(sourcePath) ? ZipExtension : OutputExtension(mode);
            string name = Path.GetFileNameWithoutExtension(sourcePath) + (keepSource ? OutputSuffix(mode) : "");
            string folder = keepSource && outputFolder != null ? outputFolder : Path.GetDirectoryName(sourcePath);
            return Path.Combine(folder, name + extension);
        }

        /// <summary>
        /// 画面に入力された出力先をフルパスにする。使えないときは null を返して error に理由を入れる。
        /// まだないフォルダは、変換結果を書くときに作るので、ここではエラーにしない
        /// </summary>
        public static string NormalizeOutputFolder(string text, out string error)
        {
            error = null;
            // エクスプローラーの「パスのコピー」は " で囲まれている
            string path = (text ?? "").Trim().Trim('"').Trim();
            if (path.Length == 0)
            {
                error = "出力先のフォルダを入力してください。";
                return null;
            }
            try
            {
                string root = Path.GetPathRoot(path);
                // 「abc」「\\abc」「D:abc」は、どこを指すかが作業フォルダで変わってしまう
                if (!(root.StartsWith(@"\\") || root.EndsWith(@":\") || root.EndsWith(":/")))
                {
                    error = "出力先は、D:\\〜 のようにドライブから書いてください。";
                    return null;
                }
                path = Path.GetFullPath(path);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                error = "出力先のフォルダの書き方が正しくありません。";
                return null;
            }
            if (File.Exists(path))
            {
                error = "出力先にはファイルではなくフォルダを指定してください。";
                return null;
            }
            if (!Directory.Exists(Path.GetPathRoot(path)))
            {
                error = "出力先のドライブが見つかりません。";
                return null;
            }
            return path;
        }

        // 前回作った zip(名前_webp.zip)や、残してある元の zip は、まとめて変換するときに拾わない
        private static bool IsGeneratedZip(string path, ConvertMode mode)
        {
            string name = Path.GetFileNameWithoutExtension(path);
            return name.EndsWith(OutputSuffix(mode), StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(_oldBackupSuffix, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>zip の中の名前(/ 区切り)の拡張子を .webp(PNGへの変換なら .png)にする。フォルダ名の「.」は拡張子と見なさない</summary>
        public static string GetEntryOutputName(string entryName, ConvertMode mode = ConvertMode.ToWebp)
        {
            int slash = entryName.LastIndexOf('/');
            int dot = entryName.LastIndexOf('.');
            string extension = OutputExtension(mode);
            return dot > slash ? entryName.Substring(0, dot) + extension : entryName + extension;
        }

        // *******************************************************************************
        // 変換予定の作成

        /// <summary>
        /// 変換元から画像と zip を集めて変換予定を作る。読めないフォルダは failures に積んで続ける。
        /// 同じファイルを2回指定しても1回だけにし、a.png と a.jpg のように出力先が重なるものは先の1つだけを変換する
        /// </summary>
        public static List<ConvertJob> PlanJobs(IEnumerable<string> sources, bool includeSubfolders, List<string> failures,
            Action<int, string> onFound, CancellationToken token, ConvertMode mode = ConvertMode.ToWebp, bool keepSource = false,
            string outputFolder = null)
        {
            var seenSources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var outputOwners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var jobs = new List<ConvertJob>();
            foreach (string source in sources)
            {
                token.ThrowIfCancellationRequested();
                IEnumerable<string> files;
                if (Directory.Exists(source))
                {
                    files = EnumerateTargetFiles(source, includeSubfolders, failures, token, mode);
                }
                else if (File.Exists(source))
                {
                    files = IsImage(source, mode) || IsZip(source) ? new[] { source } : new string[0];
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
                    var job = new ConvertJob
                    {
                        SourcePath = fullPath,
                        OutputPath = GetOutputPath(fullPath, mode, keepSource, outputFolder),
                        Kind = IsZip(fullPath) ? JobKind.Zip : JobKind.Image,
                    };
                    string owner;
                    if (outputOwners.TryGetValue(job.OutputPath, out owner))
                    {
                        // 出力先を指定すると、別のフォルダの同じ名前のファイルとも重なる
                        string ownerName = outputFolder == null ? Path.GetFileName(owner) : owner;
                        job.Conflict = "出力先 " + Path.GetFileName(job.OutputPath) + " が " + ownerName + " の変換結果と重なるため変換しません";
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
        private static IEnumerable<string> EnumerateTargetFiles(string root, bool includeSubfolders, List<string> failures, CancellationToken token, ConvertMode mode)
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
                foreach (string file in files.Where(f => IsImage(f, mode) || (IsZip(f) && !IsGeneratedZip(f, mode))))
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

        // *******************************************************************************
        // 1枚の変換

        // PNGの圧縮レベル(0〜9)。ImageMagickの既定(7相当)だと大きい画像の書き出しが何秒もかかる。1なら速く、サイズは2割増える程度
        private const string _pngCompressionLevel = "1";

        /// <summary>画像のバイト列を変換する(ToWebp: PNG/JPEG→WebP、ToPng: WebP→PNG)。失敗は例外で返す</summary>
        public static byte[] ConvertImageBytes(byte[] source, int quality, bool lossless, ConvertMode mode = ConvertMode.ToWebp, bool jpegAlwaysLossy = false)
        {
            using (var image = new MagickImage(source))
            {
                if (mode == ConvertMode.ToPng)
                {
                    RemoveMetadataExceptColor(image);
                    image.Settings.SetDefine(MagickFormat.Png, "compression-level", _pngCompressionLevel);
                    return image.ToByteArray(MagickFormat.Png);
                }

                if (image.Width > _maxWebpDimension || image.Height > _maxWebpDimension)
                {
                    throw new ConvertFailedException(string.Format("WebPの最大サイズ({0}px)を超えています({1}x{2})", _maxWebpDimension, image.Width, image.Height));
                }
                // 拡張子ではなく中身で判定する(名前が .png でも中身が JPEG のことがある)
                bool isJpeg = image.Format == MagickFormat.Jpeg || image.Format == MagickFormat.Jpg;
                // JPEG の向きはEXIFに入っていることがある。メタデータを消す前に画素そのものを回しておく
                image.AutoOrient();
                RemoveMetadataExceptColor(image);
                if (lossless && !(jpegAlwaysLossy && isJpeg))
                {
                    image.Settings.SetDefine(MagickFormat.WebP, "lossless", "true");
                }
                else
                {
                    image.Quality = (uint)Math.Max(1, Math.Min(100, quality));
                }
                return image.ToByteArray(MagickFormat.WebP);
            }
        }

        /// <summary>
        /// カラープロファイル(ICC)以外のメタデータを消す。写真のEXIFには撮影位置(GPS)が入っているので、
        /// 変換した画像を人に渡したとき場所まで伝わらないようにする。色はプロファイルごと持っていく
        /// </summary>
        private static void RemoveMetadataExceptColor(MagickImage image)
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
        }

        private static bool CanKeepOriginal(ConvertOptions options)
        {
            return options.KeepOriginalIfNotSmaller && options.Mode == ConvertMode.ToWebp;
        }

        // 元のまま残すか(同じサイズも、変換する意味がないので残す)。sourceSize は、元のまま残したときに占めるサイズ
        private static bool ShouldKeepOriginal(ConvertOptions options, long sourceSize, byte[] converted)
        {
            return CanKeepOriginal(options) && converted.Length >= sourceSize;
        }

        // zipに圧縮して入れたときのサイズ。JPEGはzipでさらに縮むことがあり、WebPはほとんど縮まないので、
        // zipの中では圧縮後のサイズで比べないと、WebPにしたほうが大きくなることがある
        private static long DeflatedLength(byte[] data)
        {
            using (var memory = new MemoryStream())
            {
                using (var deflate = new DeflateStream(memory, CompressionLevel.Optimal, true))
                {
                    deflate.Write(data, 0, data.Length);
                }
                return Math.Min(memory.Length, data.Length);
            }
        }

        /// <summary>
        /// 画像ファイル1つを変換する。出力先に変換後の画像があって上書きしないなら SkippedExists。
        /// 小さくならないので元のまま残すときは何も書かずに KeptOriginal(サイズは入力・出力とも元のサイズ)
        /// </summary>
        public static JobOutcome ConvertImageFile(string sourcePath, string outputPath, ConvertOptions options, out long inputBytes, out long outputBytes,
            List<string> notes = null)
        {
            inputBytes = 0;
            outputBytes = 0;
            if (!options.Overwrite && File.Exists(outputPath))
            {
                return JobOutcome.SkippedExists;
            }

            byte[] source = File.ReadAllBytes(sourcePath);
            byte[] webp = ConvertImageBytes(source, options.Quality, options.Lossless, options.Mode, options.JpegAlwaysLossy);
            if (ShouldKeepOriginal(options, source.Length, webp))
            {
                inputBytes = source.Length;
                outputBytes = source.Length;
                return JobOutcome.KeptOriginal;
            }
            // 指定された出力先は、まだないことがある
            Directory.CreateDirectory(Path.GetDirectoryName(outputPath));
            // 途中で中止・失敗しても書きかけの画像を残さない
            AtomicFile.Write(outputPath, tempPath => File.WriteAllBytes(tempPath, webp));
            if (options.KeepTimestamps)
            {
                CopyTimestamps(sourcePath, outputPath, notes);
            }
            // 変換後の画像を書き終えてから元を消す(途中で失敗したら元は残る)
            if (!options.KeepBackup)
            {
                File.Delete(sourcePath);
            }
            inputBytes = source.Length;
            outputBytes = webp.Length;
            return JobOutcome.Converted;
        }

        // 撮影順・作成順に並べたいとき日時で並べられるように、元ファイルの日時を写す
        private static void CopyTimestamps(string sourcePath, string outputPath, List<string> notes)
        {
            TrySetTimes(sourcePath, notes, () =>
            {
                File.SetCreationTimeUtc(outputPath, File.GetCreationTimeUtc(sourcePath));
                File.SetLastWriteTimeUtc(outputPath, File.GetLastWriteTimeUtc(sourcePath));
            });
        }

        // 日時は合わせられなくても中身には影響しないので、変換は止めずに注意を残す
        private static void TrySetTimes(string sourcePath, List<string> notes, Action setTimes)
        {
            try
            {
                Retry(setTimes);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                if (notes != null)
                {
                    lock (notes)
                    {
                        notes.Add(sourcePath + ": 日時を元に合わせられませんでした(中身には影響ありません。" + ex.Message + ")");
                    }
                }
            }
        }

        // 他のプロセスが開いていて失敗したときは、少し待ってやり直す。最後まで失敗したら例外をそのまま返す
        private static void Retry(Action action)
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    action();
                    return;
                }
                catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) && attempt < _retryDelaysMs.Length)
                {
                    Thread.Sleep(_retryDelaysMs[attempt]);
                }
            }
        }

        // *******************************************************************************
        // zip の変換

        private sealed class PendingImage
        {
            public ZipArchiveEntry Entry { get; set; }
            public string OutputName { get; set; }
            public byte[] Source { get; set; }
            public byte[] Webp { get; set; }
            // 元のままzipに入れたときのサイズ(比べないときは使わない)
            public long SourceZippedSize { get; set; }
            public Exception Error { get; set; }
        }

        // 1つのzipの中の画像の数え上げ
        private sealed class ZipCounts
        {
            public int Converted;
            public int Kept;
            public long InputBytes;
            public long OutputBytes;
        }

        /// <summary>
        /// zip の中の PNG / JPEG を WebP にした新しい zip を作る。options.KeepBackup なら元の zip には触らず「名前_webp.zip」にして、
        /// それがすでにあって上書きしないなら何もしない(SkippedExists)。false なら元の zip を上書きする。
        /// 変換できなかった画像と、名前が重なって変換しなかった画像は、元のままの形で新しい zip に入れて warnings に理由を積む。
        /// 小さくならないので元のまま入れた枚数は onKept で知らせる。全部がそうで上書きになるときは、zipを書き換えず KeptOriginal
        /// </summary>
        public static JobOutcome ConvertZipFile(string sourcePath, ConvertOptions options, List<string> warnings,
            Action<int, int> onEntryDone, CancellationToken token, out int images, out long inputBytes, out long outputBytes,
            List<string> notes = null, Action<int> onKept = null)
        {
            images = 0;
            inputBytes = 0;
            outputBytes = 0;
            string outputPath = GetOutputPath(sourcePath, options.Mode, options.KeepBackup, options.OutputFolder);
            if (options.KeepBackup && !options.Overwrite && File.Exists(outputPath))
            {
                return JobOutcome.SkippedExists;
            }
            string tempZip = outputPath + ".tmp";

            var counts = new ZipCounts();
            JobOutcome outcome = JobOutcome.SkippedNoImages;
            // ZipArchive のコンストラクターが zip として読めずに例外を投げるとストリームが開いたままになるので、先に自分で開いて閉じる
            using (FileStream inputStream = File.OpenRead(sourcePath))
            using (var input = new ZipArchive(inputStream, ZipArchiveMode.Read, false, Encoding.GetEncoding(_shiftJisCodePage)))
            {
                List<ZipArchiveEntry> entries = input.Entries.ToList();
                Dictionary<ZipArchiveEntry, string> targets = PlanEntries(entries, warnings, Path.GetFileName(sourcePath), options.Mode);
                if (targets.Count == 0)
                {
                    return JobOutcome.SkippedNoImages;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(outputPath));
                int doneEntries = 0;
                Action<string> writeNewZip = tempPath =>
                {
                    using (var fileStream = new FileStream(tempPath, FileMode.Create, FileAccess.Write))
                    using (var output = new ZipArchive(fileStream, ZipArchiveMode.Create, false))
                    {
                        int batchSize = Math.Max(2, options.MaxParallelism * 2);
                        var pending = new List<PendingImage>();
                        foreach (ZipArchiveEntry entry in entries)
                        {
                            token.ThrowIfCancellationRequested();
                            string outputName;
                            if (targets.TryGetValue(entry, out outputName))
                            {
                                pending.Add(new PendingImage { Entry = entry, OutputName = outputName, Source = ReadAll(entry) });
                                if (pending.Count >= batchSize)
                                {
                                    FlushImages(pending, output, options, token, sourcePath, warnings, counts);
                                    doneEntries += batchSize;
                                    onEntryDone?.Invoke(doneEntries, targets.Count);
                                }
                                continue;
                            }

                            // 画像以外はそのまま写す。順番が変わらないよう、先にたまっている画像を書き出してから
                            int flushed = pending.Count;
                            FlushImages(pending, output, options, token, sourcePath, warnings, counts);
                            doneEntries += flushed;
                            CopyEntry(entry, output);
                        }
                        int rest = pending.Count;
                        FlushImages(pending, output, options, token, sourcePath, warnings, counts);
                        doneEntries += rest;
                        onEntryDone?.Invoke(doneEntries, targets.Count);
                    }
                };
                try
                {
                    writeNewZip(tempZip);
                    if (options.KeepTimestamps)
                    {
                        CopyTimestamps(sourcePath, tempZip, notes);
                    }
                }
                catch
                {
                    // 途中で中止・失敗しても書きかけのzipを残さない(元のzipは触っていない)
                    AtomicFile.TryDelete(tempZip);
                    throw;
                }
                outcome = JobOutcome.Converted;
            }

            // 何も変わらないzipで元を上書きしない(ここで消すのは、今作った一時ファイルだけ)
            if (!options.KeepBackup && counts.Converted == 0 && counts.Kept > 0)
            {
                AtomicFile.TryDelete(tempZip);
                inputBytes = counts.InputBytes;
                outputBytes = counts.OutputBytes;
                onKept?.Invoke(counts.Kept);
                return JobOutcome.KeptOriginal;
            }

            // 元のzipを閉じてから名前を付ける。失敗しても作ったzipは残す
            try
            {
                Retry(() =>
                {
                    // 先に消してから移すと、移すのに失敗したときに何も残らないので、あるときは File.Replace を使う
                    if (File.Exists(outputPath))
                    {
                        File.Replace(tempZip, outputPath, null);
                    }
                    else
                    {
                        File.Move(tempZip, outputPath);
                    }
                });
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                throw new ConvertFailedException("作ったzipを " + Path.GetFileName(outputPath) + " にできませんでした。" + tempZip + " に残してあります(" + ex.Message + ")");
            }
            images = counts.Converted;
            inputBytes = counts.InputBytes;
            outputBytes = counts.OutputBytes;
            onKept?.Invoke(counts.Kept);
            return outcome;
        }

        /// <summary>変換する画像エントリと、その出力名を決める。同じ名前になってしまうものは変換せず元のまま入れる</summary>
        private static Dictionary<ZipArchiveEntry, string> PlanEntries(List<ZipArchiveEntry> entries, List<string> warnings, string zipName, ConvertMode mode)
        {
            var targets = new Dictionary<ZipArchiveEntry, string>();
            // 画像以外のエントリの名前は、そのまま新しい zip に入る
            var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (ZipArchiveEntry entry in entries.Where(e => !IsConvertibleEntry(e, mode)))
            {
                usedNames.Add(entry.FullName);
            }
            foreach (ZipArchiveEntry entry in entries.Where(e => IsConvertibleEntry(e, mode)))
            {
                string outputName = GetEntryOutputName(entry.FullName, mode);
                if (usedNames.Add(outputName))
                {
                    targets.Add(entry, outputName);
                }
                else
                {
                    usedNames.Add(entry.FullName);
                    warnings.Add(zipName + " の " + entry.FullName + ": 変換後の名前 " + outputName + " が他のファイルと重なるので、変換せず元のまま入れました");
                }
            }
            return targets;
        }

        private static bool IsConvertibleEntry(ZipArchiveEntry entry, ConvertMode mode)
        {
            // フォルダのエントリは名前が / で終わる
            return !entry.FullName.EndsWith("/") && IsImage(entry.FullName, mode);
        }

        private static byte[] ReadAll(ZipArchiveEntry entry)
        {
            using (Stream stream = entry.Open())
            using (var memory = new MemoryStream())
            {
                stream.CopyTo(memory);
                return memory.ToArray();
            }
        }

        // たまっている画像を並列で変換して、元の順番のまま書き出す
        private static void FlushImages(List<PendingImage> pending, ZipArchive output, ConvertOptions options, CancellationToken token,
            string sourcePath, List<string> warnings, ZipCounts counts)
        {
            if (pending.Count == 0)
            {
                return;
            }

            var parallelOptions = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, options.MaxParallelism), CancellationToken = token };
            Parallel.ForEach(pending, parallelOptions, item =>
            {
                try
                {
                    item.Webp = ConvertImageBytes(item.Source, options.Quality, options.Lossless, options.Mode, options.JpegAlwaysLossy);
                    if (CanKeepOriginal(options))
                    {
                        item.SourceZippedSize = DeflatedLength(item.Source);
                    }
                }
                catch (Exception ex) when (ex is MagickException || ex is ConvertFailedException)
                {
                    item.Error = ex;
                }
            });

            foreach (PendingImage item in pending)
            {
                if (item.Error != null)
                {
                    // 変換できなかった画像は元のまま入れる(zipの中身が欠けないように)
                    warnings.Add(Path.GetFileName(sourcePath) + " の " + item.Entry.FullName + ": " + DescribeFailure(item.Error) + "。元のまま入れました");
                    WriteEntry(output, item.Entry.FullName, item.Entry.LastWriteTime, item.Source, CompressionLevel.Fastest);
                    continue;
                }
                if (ShouldKeepOriginal(options, item.SourceZippedSize, item.Webp))
                {
                    // 比べたときと同じ圧縮で入れる
                    WriteEntry(output, item.Entry.FullName, item.Entry.LastWriteTime, item.Source, CompressionLevel.Optimal);
                    counts.Kept++;
                    counts.InputBytes += item.Source.Length;
                    counts.OutputBytes += item.Source.Length;
                    continue;
                }
                // WebP・PNGはすでに圧縮されているので、zipの圧縮はかけない(時間のむだ)
                WriteEntry(output, item.OutputName, item.Entry.LastWriteTime, item.Webp, CompressionLevel.NoCompression);
                counts.Converted++;
                counts.InputBytes += item.Source.Length;
                counts.OutputBytes += item.Webp.Length;
            }
            pending.Clear();
        }

        private static void WriteEntry(ZipArchive output, string name, DateTimeOffset lastWriteTime, byte[] data, CompressionLevel level)
        {
            ZipArchiveEntry newEntry = output.CreateEntry(name, level);
            newEntry.LastWriteTime = lastWriteTime;
            using (Stream stream = newEntry.Open())
            {
                stream.Write(data, 0, data.Length);
            }
        }

        // 画像以外のエントリ(フォルダ・テキストなど)を、日時も含めてそのまま写す
        private static void CopyEntry(ZipArchiveEntry entry, ZipArchive output)
        {
            ZipArchiveEntry newEntry = output.CreateEntry(entry.FullName, CompressionLevel.Fastest);
            newEntry.LastWriteTime = entry.LastWriteTime;
            if (entry.FullName.EndsWith("/"))
            {
                return;
            }
            using (Stream source = entry.Open())
            using (Stream destination = newEntry.Open())
            {
                source.CopyTo(destination);
            }
        }

        // *******************************************************************************
        // 全体の実行

        public static ConvertResult Run(ConvertOptions options, IProgress<ConvertProgress> progress, CancellationToken token)
        {
            if (!options.KeepBackup)
            {
                return RunInPlace(options, progress, token);
            }

            // 元を残すときは、フォルダは丸ごと「名前_webp」に作る。ファイルは「名前_webp.〜」を作る(場所は元の隣か、指定された出力先)
            var folders = new List<string>();
            var files = new List<string>();
            foreach (string source in options.Sources)
            {
                if (Directory.Exists(source))
                {
                    folders.Add(Path.GetFullPath(source).TrimEnd('\\'));
                }
                else
                {
                    files.Add(source);
                }
            }
            if (folders.Count == 0)
            {
                return RunInPlace(options, progress, token);
            }

            var result = new ConvertResult();
            // 別に指定したフォルダの中にあるものは、そのフォルダの変換に任せる(二重に作らないため)
            List<string> roots = folders.Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(f => !folders.Any(other => IsUnder(f, other))).ToList();
            foreach (string covered in folders.Concat(files).Where(p => roots.Any(root => IsUnder(Path.GetFullPath(p), root))))
            {
                result.Notes.Add(covered + ": 指定したフォルダの中にあるので、フォルダとまとめて扱いました");
            }
            files.RemoveAll(p => roots.Any(root => IsUnder(Path.GetFullPath(p), root)));

            if (files.Count > 0)
            {
                Merge(result, RunInPlace(CopyOptions(options, files, true), progress, token));
            }
            foreach (string root in roots)
            {
                if (token.IsCancellationRequested)
                {
                    result.Cancelled = true;
                    break;
                }
                Merge(result, ConvertFolderToNewFolder(root, options, progress, token));
            }
            return result;
        }

        /// <summary>元を残すときに、変換後のフォルダを作る場所(名前_webp)。outputFolder が null なら元の隣</summary>
        public static string GetOutputFolderPath(string folder, ConvertMode mode = ConvertMode.ToWebp, string outputFolder = null)
        {
            string path = folder.TrimEnd('\\') + OutputSuffix(mode);
            return outputFolder == null ? path : Path.Combine(outputFolder, Path.GetFileName(path));
        }

        private static bool IsUnder(string path, string folder)
        {
            return path.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase);
        }

        private static ConvertOptions CopyOptions(ConvertOptions options, List<string> sources, bool keepBackup)
        {
            return new ConvertOptions
            {
                Mode = options.Mode,
                Sources = sources,
                IncludeSubfolders = options.IncludeSubfolders,
                Overwrite = options.Overwrite,
                KeepBackup = keepBackup,
                OutputFolder = keepBackup ? options.OutputFolder : null,
                KeepTimestamps = options.KeepTimestamps,
                MaxParallelism = options.MaxParallelism,
                Quality = options.Quality,
                Lossless = options.Lossless,
                JpegAlwaysLossy = options.JpegAlwaysLossy,
                KeepOriginalIfNotSmaller = options.KeepOriginalIfNotSmaller,
            };
        }

        private static void Merge(ConvertResult total, ConvertResult part)
        {
            total.Total += part.Total;
            total.Converted += part.Converted;
            total.Skipped += part.Skipped;
            total.Images += part.Images;
            total.InputBytes += part.InputBytes;
            total.OutputBytes += part.OutputBytes;
            total.KeptOriginals += part.KeptOriginals;
            total.Failures.AddRange(part.Failures);
            total.Notes.AddRange(part.Notes);
            total.Cancelled |= part.Cancelled;
        }

        // 「名前_webp」に丸ごとコピーして、そのコピーの中を「元を残さない」変換にかける。
        // 元のフォルダは読むだけで、名前も中身も変えない(改名しないので、開かれていても失敗しない)
        private static ConvertResult ConvertFolderToNewFolder(string folder, ConvertOptions options, IProgress<ConvertProgress> progress, CancellationToken token)
        {
            var result = new ConvertResult();
            if (Path.GetDirectoryName(folder) == null || folder.EndsWith(":"))
            {
                result.Failures.Add(folder + ": ドライブ全体は隣にフォルダを作れないので変換できません(中のフォルダを指定してください)");
                return result;
            }
            string output = GetOutputFolderPath(folder, options.Mode, options.OutputFolder);
            if (IsUnder(output, folder))
            {
                result.Failures.Add(folder + ": 出力先が変換元のフォルダの中にあるので変換できません(変換元の外のフォルダを指定してください)");
                return result;
            }
            string outputName = options.OutputFolder == null ? Path.GetFileName(output) : output;
            if (Directory.Exists(output) || File.Exists(output))
            {
                result.Notes.Add(folder + ": " + outputName + " がすでにあるので変換しませんでした(作り直すなら消すか名前を変えてからもう一度)");
                return result;
            }

            // 今回作ったフォルダを消すのは、中止したときと、何も変換していない(ただのコピーの)ときだけ
            bool discard = false;
            bool finished = false;
            var copyNotes = new List<string>();
            try
            {
                var planFailures = new List<string>();
                int targets = PlanJobs(new[] { folder }, options.IncludeSubfolders, planFailures, null, token, options.Mode).Count;
                if (targets == 0)
                {
                    result.Failures.AddRange(planFailures);
                    return result;
                }

                // 作る前に中身を調べ終えておく。出力先が別の書き方(ネットワークドライブとUNCなど)で変換元の中を指していても、
                // 作ったばかりのフォルダを自分の中へ際限なくコピーしないように
                CopyFolder(ReadFolder(new DirectoryInfo(folder), token), output, options.KeepTimestamps, copyNotes, progress, token);
                var relay = new RelayProgress(progress, output, folder);
                result = RunInPlace(CopyOptions(options, new List<string> { output }, false), relay, token);
                // 失敗は元のパスで出す(理由の中の「残してある場所」は作った側のまま)
                for (int i = 0; i < result.Failures.Count; i++)
                {
                    if (result.Failures[i].StartsWith(output, StringComparison.OrdinalIgnoreCase))
                    {
                        result.Failures[i] = folder + result.Failures[i].Substring(output.Length);
                    }
                }
                discard = result.Cancelled || (result.Converted == 0 && !Directory.EnumerateFiles(output, "*.zip.tmp", SearchOption.AllDirectories).Any());
                if (discard && !result.Cancelled && result.KeptOriginals > 0)
                {
                    result.Notes.Add(folder + ": どの画像もWebPにすると小さくならないので、" + outputName + " は作りませんでした");
                }
                finished = true;
            }
            catch (OperationCanceledException)
            {
                discard = true;
                result.Cancelled = true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                string left = Directory.Exists(output) ? "作りかけが " + output + " に残っています(もう一度実行する前に消してください)。" : "";
                result.Failures.Add(folder + ": フォルダを変換できませんでした。" + left + "(" + ex.Message + ")");
            }
            finally
            {
                // result は途中で差し替わるので、コピー中の注意は最後に足す
                result.Notes.AddRange(copyNotes);
                if (discard || !finished)
                {
                    result.Converted = 0;
                    result.Images = 0;
                    result.InputBytes = 0;
                    result.OutputBytes = 0;
                }
                if (result.Cancelled)
                {
                    result.KeptOriginals = 0;
                }
                if (discard)
                {
                    DeleteWorkFolder(output, result.Notes);
                }
            }
            return result;
        }

        // コピーするフォルダの中身
        private sealed class FolderContents
        {
            public DirectoryInfo Info { get; set; }
            public FileInfo[] Files { get; set; }
            public List<FolderContents> Children { get; } = new List<FolderContents>();
        }

        private static FolderContents ReadFolder(DirectoryInfo info, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var contents = new FolderContents { Info = info, Files = info.GetFiles() };
            foreach (DirectoryInfo child in info.GetDirectories())
            {
                // リンクをたどると、フォルダの外の中身まで複製・変換してしまう
                if ((child.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    throw new IOException("リンク(ジャンクション等)が入っています: " + child.FullName);
                }
                contents.Children.Add(ReadFolder(child, token));
            }
            return contents;
        }

        private static void CopyFolder(FolderContents source, string destination, bool keepTimestamps, List<string> notes,
            IProgress<ConvertProgress> progress, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            DirectoryInfo info = source.Info;
            Directory.CreateDirectory(destination);
            foreach (FileInfo file in source.Files)
            {
                token.ThrowIfCancellationRequested();
                progress?.Report(new ConvertProgress { Copying = true, CurrentPath = file.FullName });
                string target = Path.Combine(destination, file.Name);
                file.CopyTo(target);
                // 読み取り専用が付いたままだと、コピー側の元画像を消せない
                if (file.IsReadOnly)
                {
                    File.SetAttributes(target, File.GetAttributes(target) & ~FileAttributes.ReadOnly);
                }
                else if (keepTimestamps)
                {
                    CopyTimestamps(file.FullName, target, notes);
                }
            }
            foreach (FolderContents child in source.Children)
            {
                CopyFolder(child, Path.Combine(destination, child.Info.Name), keepTimestamps, notes, progress, token);
            }
            if (keepTimestamps)
            {
                TrySetTimes(info.FullName, notes, () =>
                {
                    Directory.SetCreationTimeUtc(destination, info.CreationTimeUtc);
                    Directory.SetLastWriteTimeUtc(destination, info.LastWriteTimeUtc);
                });
            }
        }

        // このクラスが今回作ったフォルダの後始末
        private static void DeleteWorkFolder(string work, List<string> notes)
        {
            try
            {
                if (Directory.Exists(work))
                {
                    Directory.Delete(work, true);
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                notes.Add(work + ": 作りかけのフォルダが残りました。要らないので消して大丈夫です(" + ex.Message + ")");
            }
        }

        // コピー先のパスを、元のフォルダのパスに読み替えて通知する
        private sealed class RelayProgress : IProgress<ConvertProgress>
        {
            private readonly IProgress<ConvertProgress> _inner;
            private readonly string _work;
            private readonly string _folder;

            public RelayProgress(IProgress<ConvertProgress> inner, string work, string folder)
            {
                _inner = inner;
                _work = work;
                _folder = folder;
            }

            public void Report(ConvertProgress value)
            {
                value.CurrentPath = value.CurrentPath?.Replace(_work, _folder);
                _inner?.Report(value);
            }
        }

        private static ConvertResult RunInPlace(ConvertOptions options, IProgress<ConvertProgress> progress, CancellationToken token)
        {
            var result = new ConvertResult();
            List<ConvertJob> jobs;
            int lastReport = Environment.TickCount;
            try
            {
                jobs = PlanJobs(options.Sources, options.IncludeSubfolders, result.Failures, (count, path) =>
                {
                    if (unchecked(Environment.TickCount - lastReport) >= _progressIntervalMs)
                    {
                        lastReport = Environment.TickCount;
                        progress?.Report(new ConvertProgress { Enumerating = true, Total = count, CurrentPath = path });
                    }
                }, token, options.Mode, options.KeepBackup, options.OutputFolder);
            }
            catch (OperationCanceledException)
            {
                result.Cancelled = true;
                return result;
            }

            result.Total = jobs.Count;
            var failures = new List<string>();
            var notes = new List<string>();
            int done = 0;
            int converted = 0;
            int skipped = 0;
            int images = 0;
            int kept = 0;
            long inputBytes = 0;
            long outputBytes = 0;
            object reportLock = new object();

            Action<ConvertJob, int, int, bool> report = (job, subDone, subTotal, force) =>
            {
                lock (reportLock)
                {
                    if (force || unchecked(Environment.TickCount - lastReport) >= _progressIntervalMs)
                    {
                        lastReport = Environment.TickCount;
                        progress?.Report(new ConvertProgress { Total = jobs.Count, Done = done, CurrentPath = job.SourcePath, SubDone = subDone, SubTotal = subTotal });
                    }
                }
            };

            Action<ConvertJob, string> finishJob = (job, failure) =>
            {
                lock (reportLock)
                {
                    if (failure != null)
                    {
                        failures.Add(job.SourcePath + ": " + failure);
                    }
                    done++;
                }
                report(job, 0, 0, done == jobs.Count);
            };

            var parallelOptions = new ParallelOptions
            {
                MaxDegreeOfParallelism = Math.Max(1, options.MaxParallelism),
                CancellationToken = token,
            };
            try
            {
                // 画像ファイルは並列で変換する
                Parallel.ForEach(jobs.Where(j => j.Kind == JobKind.Image), parallelOptions, job =>
                {
                    string failure = null;
                    if (job.Conflict != null)
                    {
                        failure = job.Conflict;
                    }
                    else
                    {
                        try
                        {
                            long inBytes;
                            long outBytes;
                            JobOutcome outcome = ConvertImageFile(job.SourcePath, job.OutputPath, options, out inBytes, out outBytes, notes);
                            if (outcome == JobOutcome.SkippedExists)
                            {
                                Interlocked.Increment(ref skipped);
                            }
                            else
                            {
                                if (outcome == JobOutcome.Converted)
                                {
                                    Interlocked.Increment(ref converted);
                                    Interlocked.Increment(ref images);
                                }
                                else
                                {
                                    Interlocked.Increment(ref kept);
                                }
                                Interlocked.Add(ref inputBytes, inBytes);
                                Interlocked.Add(ref outputBytes, outBytes);
                            }
                        }
                        catch (Exception ex) when (IsExpectedFailure(ex))
                        {
                            failure = DescribeFailure(ex);
                        }
                    }
                    finishJob(job, failure);
                });

                // zip は1つずつ(中の画像を並列で変換する)。zip を並列にすると、巨大な zip を複数同時に開いてメモリを使い切るため
                foreach (ConvertJob job in jobs.Where(j => j.Kind == JobKind.Zip))
                {
                    token.ThrowIfCancellationRequested();
                    string failure = null;
                    if (job.Conflict != null)
                    {
                        failure = job.Conflict;
                    }
                    else
                    {
                        var warnings = new List<string>();
                        try
                        {
                            int zipImages;
                            long inBytes;
                            long outBytes;
                            ConvertJob current = job;
                            JobOutcome outcome = ConvertZipFile(job.SourcePath, options, warnings,
                                (subDone, subTotal) => report(current, subDone, subTotal, false), token, out zipImages, out inBytes, out outBytes, notes,
                                count => kept += count);
                            if (outcome == JobOutcome.SkippedExists)
                            {
                                notes.Add(Path.GetFileName(job.SourcePath) + ": " + Path.GetFileName(job.OutputPath) + " がすでにあるので変換しませんでした(作り直すなら消してからもう一度)");
                            }
                            if (outcome == JobOutcome.Converted)
                            {
                                converted++;
                                images += zipImages;
                            }
                            else if (outcome != JobOutcome.KeptOriginal)
                            {
                                skipped++;
                            }
                            inputBytes += inBytes;
                            outputBytes += outBytes;
                        }
                        catch (Exception ex) when (IsExpectedFailure(ex) || ex is InvalidDataException || ex is NotSupportedException)
                        {
                            failure = ex is InvalidDataException ? "zipとして読めません(壊れているか、パスワード付きの可能性があります)" : DescribeFailure(ex);
                        }
                        lock (reportLock)
                        {
                            failures.AddRange(warnings);
                        }
                    }
                    finishJob(job, failure);
                }
            }
            catch (OperationCanceledException)
            {
                result.Cancelled = true;
            }

            result.Converted = converted;
            result.Skipped = skipped;
            result.Notes.AddRange(notes);
            result.Images = images;
            result.KeptOriginals = kept;
            result.InputBytes = inputBytes;
            result.OutputBytes = outputBytes;
            // 並列で終わった順はバラバラなので、パス順に並べ直して出す
            result.Failures.AddRange(failures.OrderBy(f => f, StringComparer.OrdinalIgnoreCase));
            return result;
        }

        private static bool IsExpectedFailure(Exception ex)
        {
            return ex is IOException || ex is UnauthorizedAccessException || ex is MagickException || ex is ConvertFailedException;
        }

        // ImageMagickのエラー文は英語で長い(パスや内部の関数名まで入る)ので、何が起きたかわかる日本語にする
        private static string DescribeFailure(Exception ex)
        {
            if (ex is MagickException)
            {
                return "画像として読めません(ファイルが壊れているか、拡張子どおりの画像ではありません)";
            }
            return ex.Message;
        }
    }
}
