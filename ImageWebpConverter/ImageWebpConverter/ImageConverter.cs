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
        // 元を残すか。true のとき、フォルダは「名前_org」、zipは「名前_org.zip」に元を残し、画像ファイルは元を消さない。
        // false のときは、変換できた画像の元ファイルを消し、zipは変換後のzipで上書きする
        public bool KeepBackup { get; set; } = true;
        public bool KeepTimestamps { get; set; } = true;
        public int MaxParallelism { get; set; } = 1;
        // WebPの画質(1〜100)。PNGへの変換のときと、Lossless で変換する画像には使わない
        public int Quality { get; set; } = 85;
        public bool Lossless { get; set; }
        // Lossless でも JPEG は画質指定で変換する(JPEGをロスレスにすると元より大きくなりがちなため)
        public bool JpegAlwaysLossy { get; set; } = true;
    }

    internal sealed class ConvertProgress
    {
        public bool Enumerating { get; set; }
        // バックアップありのフォルダの変換で、作業用フォルダへコピー中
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
        // 「パス: 理由」の形
        public List<string> Failures { get; } = new List<string>();
        // 失敗ではないが知らせたいこと(「名前_org.zip」があるのでzipを飛ばした、など)
        public List<string> Notes { get; } = new List<string>();
        public bool Cancelled { get; set; }
        // 変換はできたのに名前の入れ替えだけ失敗したもの。入れ替えだけやり直せる
        public List<PendingSwap> PendingSwaps { get; } = new List<PendingSwap>();
    }

    // 変換結果(Work)は残っていて、元(Target)との入れ替えが終わっていないもの
    internal sealed class PendingSwap
    {
        public string Target { get; set; }
        public string Work { get; set; }
        // 元を改名して残す名前。null なら Target を上書きする(zipだけ)
        public string Backup { get; set; }
        public bool IsFolder { get; set; }
        // この入れ替えに対応する失敗の文章(やり直せたら取り下げる)
        public string Failure { get; set; }
        // 入れ替えできたときに結果へ足す数
        public int Converted { get; set; }
        public int Images { get; set; }
        public long InputBytes { get; set; }
        public long OutputBytes { get; set; }
    }

    internal sealed class SwapFailedException : Exception
    {
        public PendingSwap Swap { get; }

        public SwapFailedException(PendingSwap swap, Exception inner)
            : base("名前の入れ替えに失敗しました。変換した結果は " + swap.Work + " に残してあります(" + inner.Message + ")", inner)
        {
            Swap = swap;
        }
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
    /// ConvertOptions.KeepBackup が false のときは変換できた元の画像を消す。true でフォルダを指定したときは、元のフォルダを「名前_org」にして、
    /// 変換後のフォルダを元の名前で作る(画像以外のファイルもコピーする)。
    /// zip は中の変換元の画像だけを .webp(.png) に差し替えた新しい zip を、元と同じ名前で作る(それ以外のファイルはそのまま入れる)。
    /// 元の zip は「名前_org.zip」に名前を変えて残す(ConvertOptions.KeepBackup が false のときは残さず上書きする)。
    /// zip は解凍せず、メモリ上で1枚ずつ読んで変換した結果を一時ファイルの zip に書き、最後に名前を入れ替えるので、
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
        // 変換前の元のzipは「名前_org.zip」、元のフォルダは「名前_org」に名前を変えて残す
        public const string BackupSuffix = "_org";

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

        public static string GetOutputPath(string sourcePath, ConvertMode mode = ConvertMode.ToWebp)
        {
            // zip は変換結果が元と同じ名前になる(元のzipは GetBackupPath の名前に変わる)
            return IsZip(sourcePath) ? sourcePath : Path.ChangeExtension(sourcePath, OutputExtension(mode));
        }

        /// <summary>zip の変換後に、元のzipが改名されて残る場所(名前_org.zip)</summary>
        public static string GetBackupPath(string zipPath)
        {
            return Path.Combine(Path.GetDirectoryName(zipPath), Path.GetFileNameWithoutExtension(zipPath) + BackupSuffix + ZipExtension);
        }

        private static bool IsBackupZip(string path)
        {
            return Path.GetFileNameWithoutExtension(path).EndsWith(BackupSuffix, StringComparison.OrdinalIgnoreCase);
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
            Action<int, string> onFound, CancellationToken token, ConvertMode mode = ConvertMode.ToWebp)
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
                        OutputPath = GetOutputPath(fullPath, mode),
                        Kind = IsZip(fullPath) ? JobKind.Zip : JobKind.Image,
                    };
                    string owner;
                    if (outputOwners.TryGetValue(job.OutputPath, out owner))
                    {
                        job.Conflict = "出力先 " + Path.GetFileName(job.OutputPath) + " が " + Path.GetFileName(owner) + " の変換結果と重なるため変換しません";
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
                // 「名前_org.zip」は変換前の元のzip(残してあるもの)なので、フォルダをまとめて変換するときは対象にしない
                foreach (string file in files.Where(f => IsImage(f, mode) || (IsZip(f) && !IsBackupZip(f))))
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

        /// <summary>画像ファイル1つを変換する。出力先に変換後の画像があって上書きしないなら SkippedExists</summary>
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
            public Exception Error { get; set; }
        }

        /// <summary>
        /// zip の中の PNG / JPEG を WebP にした新しい zip を作り、元の名前(名前.zip)にする。元の zip は「名前_org.zip」に改名して残す。
        /// 「名前_org.zip」がすでにあるときは、前回の元のzipを消してしまわないよう何もしない(SkippedExists)。
        /// options.KeepBackup が false のときは元の zip を新しい zip で上書きし、「名前_org.zip」には一切触らない。
        /// 変換できなかった画像と、名前が重なって変換しなかった画像は、元のままの形で新しい zip に入れて warnings に理由を積む
        /// </summary>
        public static JobOutcome ConvertZipFile(string sourcePath, ConvertOptions options, List<string> warnings,
            Action<int, int> onEntryDone, CancellationToken token, out int images, out long inputBytes, out long outputBytes,
            List<string> notes = null)
        {
            images = 0;
            inputBytes = 0;
            outputBytes = 0;
            string backupPath = GetBackupPath(sourcePath);
            if (options.KeepBackup && File.Exists(backupPath))
            {
                return JobOutcome.SkippedExists;
            }
            string tempZip = sourcePath + ".tmp";

            int imageCount = 0;
            long inputTotal = 0;
            long outputTotal = 0;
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
                                    FlushImages(pending, output, options, token, sourcePath, warnings, ref imageCount, ref inputTotal, ref outputTotal);
                                    doneEntries += batchSize;
                                    onEntryDone?.Invoke(doneEntries, targets.Count);
                                }
                                continue;
                            }

                            // 画像以外はそのまま写す。順番が変わらないよう、先にたまっている画像を書き出してから
                            int flushed = pending.Count;
                            FlushImages(pending, output, options, token, sourcePath, warnings, ref imageCount, ref inputTotal, ref outputTotal);
                            doneEntries += flushed;
                            CopyEntry(entry, output);
                        }
                        int rest = pending.Count;
                        FlushImages(pending, output, options, token, sourcePath, warnings, ref imageCount, ref inputTotal, ref outputTotal);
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

            // 元のzipを閉じてから入れ替える。失敗しても作ったzipは消さない
            var swap = new PendingSwap
            {
                Target = sourcePath,
                Work = tempZip,
                Backup = options.KeepBackup ? backupPath : null,
                Converted = 1,
                Images = imageCount,
                InputBytes = inputTotal,
                OutputBytes = outputTotal,
            };
            try
            {
                Swap(swap);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                throw new SwapFailedException(swap, ex);
            }
            images = imageCount;
            inputBytes = inputTotal;
            outputBytes = outputTotal;
            return outcome;
        }

        // 元 → バックアップ名、変換結果 → 元の名前。バックアップ名が無ければ上書きする
        private static void Swap(PendingSwap swap)
        {
            if (swap.Backup == null)
            {
                // 先に消してから移すと、移すのに失敗したときに何も残らないので File.Replace を使う
                Retry(() => File.Replace(swap.Work, swap.Target, null));
                return;
            }

            Action<string, string> move = (from, to) => Retry(() =>
            {
                if (swap.IsFolder)
                {
                    Directory.Move(from, to);
                }
                else
                {
                    File.Move(from, to);
                }
            });
            // 前回、元を戻せなかったときは、元はもうバックアップ名になっている
            bool alreadyMoved = !File.Exists(swap.Target) && !Directory.Exists(swap.Target)
                && (File.Exists(swap.Backup) || Directory.Exists(swap.Backup));
            if (!alreadyMoved)
            {
                move(swap.Target, swap.Backup);
            }
            try
            {
                move(swap.Work, swap.Target);
            }
            catch
            {
                // 元の名前に戻す
                move(swap.Backup, swap.Target);
                throw;
            }
        }

        /// <summary>失敗した名前の入れ替えだけをやり直す。できたら result の失敗を取り下げて、件数に足す</summary>
        public static bool RetrySwap(ConvertResult result, PendingSwap swap, out string error)
        {
            error = null;
            try
            {
                Swap(swap);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                error = ex.Message;
                return false;
            }
            result.PendingSwaps.Remove(swap);
            result.Failures.Remove(swap.Failure);
            result.Converted += swap.Converted;
            result.Images += swap.Images;
            result.InputBytes += swap.InputBytes;
            result.OutputBytes += swap.OutputBytes;
            return true;
        }

        // 長い変換のあとで入れ替えに失敗しないように、始める前にフォルダの名前を変えられるか試す
        private static bool CanRename(string folder, List<string> failures)
        {
            string probe = folder + ".chk-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            try
            {
                Retry(() => Directory.Move(folder, probe));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                failures.Add(folder + ": フォルダの名前を変えられないので、変換を始めませんでした。このフォルダを開いているエクスプローラーやアプリを閉じて、もう一度実行してください(" + ex.Message + ")");
                return false;
            }
            try
            {
                Retry(() => Directory.Move(probe, folder));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                failures.Add(folder + ": 確認のために変えた名前を戻せませんでした。" + probe + " を元の名前に直してください(" + ex.Message + ")");
                return false;
            }
            return true;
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
            string sourcePath, List<string> warnings, ref int imageCount, ref long inputTotal, ref long outputTotal)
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
                // WebP・PNGはすでに圧縮されているので、zipの圧縮はかけない(時間のむだ)
                WriteEntry(output, item.OutputName, item.Entry.LastWriteTime, item.Webp, CompressionLevel.NoCompression);
                imageCount++;
                inputTotal += item.Source.Length;
                outputTotal += item.Webp.Length;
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

            // バックアップありのときは、フォルダはフォルダごと「名前_org」に残す。ファイルはその場で変換する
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
            // 別に指定したフォルダの中にあるものは、そのフォルダの変換に任せる(「名前_org」の中身を変えないため)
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
                Merge(result, ConvertFolderWithBackup(root, options, progress, token));
            }
            return result;
        }

        /// <summary>フォルダの変換後に、元のフォルダが改名されて残る場所(名前_org)</summary>
        public static string GetFolderBackupPath(string folder)
        {
            return folder.TrimEnd('\\') + BackupSuffix;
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
                KeepTimestamps = options.KeepTimestamps,
                MaxParallelism = options.MaxParallelism,
                Quality = options.Quality,
                Lossless = options.Lossless,
                JpegAlwaysLossy = options.JpegAlwaysLossy,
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
            total.Failures.AddRange(part.Failures);
            total.Notes.AddRange(part.Notes);
            total.PendingSwaps.AddRange(part.PendingSwaps);
            total.Cancelled |= part.Cancelled;
        }

        // 作業用フォルダに丸ごとコピーして、そのコピーの中を「元を残さない」変換にかけ、最後に名前を入れ替える。
        // 入れ替えるまで元のフォルダには一切触らないので、途中で中止・失敗しても元はそのまま
        private static ConvertResult ConvertFolderWithBackup(string folder, ConvertOptions options, IProgress<ConvertProgress> progress, CancellationToken token)
        {
            var result = new ConvertResult();
            if (Path.GetDirectoryName(folder) == null || folder.EndsWith(":"))
            {
                result.Failures.Add(folder + ": ドライブ全体は名前を変えられないので変換できません(中のフォルダを指定するか、「バックアップを作成する」を外してください)");
                return result;
            }
            string backup = GetFolderBackupPath(folder);
            if (Directory.Exists(backup) || File.Exists(backup))
            {
                result.Notes.Add(folder + ": " + Path.GetFileName(backup) + " がすでにあるので変換しませんでした(前回の元のフォルダを残すため。要らなければ名前を変えるか消してからもう一度)");
                return result;
            }

            string work = folder + ".tmp-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            // 作業用フォルダを消すのは、中止したときと、何も変換していない(ただのコピーの)ときだけ
            bool discardWork = false;
            bool swapped = false;
            PendingSwap swap = null;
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
                if (!CanRename(folder, result.Failures))
                {
                    return result;
                }

                CopyFolder(folder, work, options.KeepTimestamps, copyNotes, progress, token);
                var relay = new RelayProgress(progress, work, folder);
                result = RunInPlace(CopyOptions(options, new List<string> { work }, false), relay, token);
                for (int i = 0; i < result.Failures.Count; i++)
                {
                    result.Failures[i] = result.Failures[i].Replace(work, folder);
                }
                // コピーの中の入れ替え失敗は、作業用フォルダごと移るので、やり直しの対象にしない
                bool innerPending = result.PendingSwaps.Count > 0;
                result.PendingSwaps.Clear();
                if (result.Cancelled || (result.Converted == 0 && !innerPending))
                {
                    discardWork = true;
                    return result;
                }

                swap = new PendingSwap
                {
                    Target = folder,
                    Work = work,
                    Backup = backup,
                    IsFolder = true,
                    Converted = result.Converted,
                    Images = result.Images,
                    InputBytes = result.InputBytes,
                    OutputBytes = result.OutputBytes,
                };
                Swap(swap);
                swapped = true;
            }
            catch (OperationCanceledException)
            {
                discardWork = true;
                result.Cancelled = true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                if (swap != null)
                {
                    swap.Failure = folder + ": " + new SwapFailedException(swap, ex).Message;
                    result.Failures.Add(swap.Failure);
                    result.PendingSwaps.Add(swap);
                }
                else
                {
                    string left = Directory.Exists(work) ? "作りかけは " + work + " に残してあります。" : "";
                    result.Failures.Add(folder + ": フォルダを変換できませんでした。元のフォルダはそのままです。" + left + "(" + ex.Message + ")");
                }
            }
            finally
            {
                // result は途中で差し替わるので、コピー中の注意は最後に足す
                result.Notes.AddRange(copyNotes);
                if (!swapped)
                {
                    // 入れ替えなかったので、変換したことにはならない
                    result.Converted = 0;
                    result.Images = 0;
                    result.InputBytes = 0;
                    result.OutputBytes = 0;
                    if (discardWork)
                    {
                        DeleteWorkFolder(work, result.Notes);
                    }
                }
            }
            return result;
        }

        private static void CopyFolder(string source, string destination, bool keepTimestamps, List<string> notes,
            IProgress<ConvertProgress> progress, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var info = new DirectoryInfo(source);
            Directory.CreateDirectory(destination);
            foreach (FileInfo file in info.GetFiles())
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
            foreach (DirectoryInfo child in info.GetDirectories())
            {
                // リンクをたどると、フォルダの外の中身まで複製・変換してしまう
                if ((child.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    throw new IOException("リンク(ジャンクション等)が入っています: " + child.FullName);
                }
                CopyFolder(child.FullName, Path.Combine(destination, child.Name), keepTimestamps, notes, progress, token);
            }
            if (keepTimestamps)
            {
                TrySetTimes(source, notes, () =>
                {
                    Directory.SetCreationTimeUtc(destination, info.CreationTimeUtc);
                    Directory.SetLastWriteTimeUtc(destination, info.LastWriteTimeUtc);
                });
            }
        }

        // このクラスが作った作業用フォルダ(名前.tmp-xxxxxxxx)の後始末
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
                notes.Add(work + ": 作業用フォルダが残りました。要らないので消して大丈夫です(" + ex.Message + ")");
            }
        }

        // 作業用フォルダのパスを、元のフォルダのパスに読み替えて通知する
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
                }, token, options.Mode);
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
                            if (ConvertImageFile(job.SourcePath, job.OutputPath, options, out inBytes, out outBytes, notes) == JobOutcome.Converted)
                            {
                                Interlocked.Increment(ref converted);
                                Interlocked.Increment(ref images);
                                Interlocked.Add(ref inputBytes, inBytes);
                                Interlocked.Add(ref outputBytes, outBytes);
                            }
                            else
                            {
                                Interlocked.Increment(ref skipped);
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
                                (subDone, subTotal) => report(current, subDone, subTotal, false), token, out zipImages, out inBytes, out outBytes, notes);
                            if (outcome == JobOutcome.SkippedExists)
                            {
                                notes.Add(Path.GetFileName(job.SourcePath) + ": " + Path.GetFileName(GetBackupPath(job.SourcePath)) + " がすでにあるので変換しませんでした(前回の元のzipを消さないため。要らなければ名前を変えるか消してからもう一度)");
                            }
                            if (outcome == JobOutcome.Converted)
                            {
                                converted++;
                                images += zipImages;
                                inputBytes += inBytes;
                                outputBytes += outBytes;
                            }
                            else
                            {
                                skipped++;
                            }
                        }
                        catch (SwapFailedException ex)
                        {
                            failure = ex.Message;
                            ex.Swap.Failure = job.SourcePath + ": " + failure;
                            result.PendingSwaps.Add(ex.Swap);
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
