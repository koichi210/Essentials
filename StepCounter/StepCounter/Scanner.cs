using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace StepCounter
{
    // 数えた1ファイル分
    public sealed class FileResult
    {
        public string Path;
        public string Language;
        public LineCount Lines;
    }

    public sealed class ScanOptions
    {
        public List<string> Targets = new List<string>();
        public HashSet<string> LanguageNames = new HashSet<string>();      // 数える言語(Languages.All の Name)
        public HashSet<string> ExcludeFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public bool Recurse = true;
        public bool SkipMinified = true;                                    // *.min.js など
        public long MaxFileBytes = 20L * 1024 * 1024;
    }

    public sealed class ScanReport
    {
        public List<FileResult> Files = new List<FileResult>();
        public int SkippedBinary;
        public int SkippedTooBig;
        public int Failed;
    }

    public static class Scanner
    {
        public static readonly string[] DefaultExcludeFolders =
        {
            ".git", ".svn", ".hg", ".vs", ".idea", "node_modules", "bin", "obj", "dist", "build", "out",
            "packages", "__pycache__", ".venv", "venv", "target", "Pods", "TestResults",
        };

        public static List<string> EnumerateFiles(ScanOptions options)
        {
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<string> files = new List<string>();
            foreach (string target in options.Targets)
            {
                if (File.Exists(target))
                {
                    // 自分で選んだファイルは、フォルダ除外・min の除外は掛けない(言語だけは見る)
                    if (IsTargetLanguage(target, options) && seen.Add(System.IO.Path.GetFullPath(target)))
                    {
                        files.Add(System.IO.Path.GetFullPath(target));
                    }
                }
                else if (Directory.Exists(target))
                {
                    Walk(System.IO.Path.GetFullPath(target), options, seen, files);
                }
            }
            return files;
        }

        private static void Walk(string folder, ScanOptions options, HashSet<string> seen, List<string> files)
        {
            try
            {
                foreach (string file in Directory.EnumerateFiles(folder))
                {
                    if (!IsTargetLanguage(file, options))
                    {
                        continue;
                    }
                    if (options.SkipMinified && IsMinified(file))
                    {
                        continue;
                    }
                    if (seen.Add(file))
                    {
                        files.Add(file);
                    }
                }
                if (!options.Recurse)
                {
                    return;
                }
                foreach (string sub in Directory.EnumerateDirectories(folder))
                {
                    string name = System.IO.Path.GetFileName(sub);
                    if (options.ExcludeFolders.Contains(name))
                    {
                        continue;
                    }
                    // ジャンクション・シンボリックリンクはたどらない(ぐるぐる回る・ほかのドライブへ出るのを防ぐ)
                    if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) != 0)
                    {
                        continue;
                    }
                    Walk(sub, options, seen, files);
                }
            }
            catch (UnauthorizedAccessException)
            {
            }
            catch (IOException)
            {
            }
        }

        private static bool IsTargetLanguage(string path, ScanOptions options)
        {
            LanguageDef def = Languages.FromPath(path);
            return def != null && options.LanguageNames.Contains(def.Name);
        }

        private static bool IsMinified(string path)
        {
            string name = System.IO.Path.GetFileName(path);
            return name.EndsWith(".min.js", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(".min.css", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(".bundle.js", StringComparison.OrdinalIgnoreCase);
        }

        // 数える。並列で読む(ディスク待ちが主なので、コア数ぶん)
        public static ScanReport Count(IList<string> files, ScanOptions options, IProgress<int> progress, CancellationToken token)
        {
            ScanReport report = new ScanReport();
            object gate = new object();
            int done = 0;

            Parallel.ForEach(files, new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = Environment.ProcessorCount },
                file =>
                {
                    FileResult result = null;
                    int bin = 0, big = 0, fail = 0;
                    try
                    {
                        if (new FileInfo(file).Length > options.MaxFileBytes)
                        {
                            big = 1;
                        }
                        else
                        {
                            string text = LineCounter.ReadText(file);
                            if (text == null)
                            {
                                bin = 1;
                            }
                            else
                            {
                                LanguageDef def = Languages.FromPath(file);
                                result = new FileResult { Path = file, Language = def.Name, Lines = LineCounter.Count(text, def) };
                            }
                        }
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                    {
                        fail = 1;
                    }

                    lock (gate)
                    {
                        if (result != null)
                        {
                            report.Files.Add(result);
                        }
                        report.SkippedBinary += bin;
                        report.SkippedTooBig += big;
                        report.Failed += fail;
                        done++;
                    }
                    if (progress != null && (done % 50 == 0 || done == files.Count))
                    {
                        progress.Report(done);
                    }
                });

            report.Files = report.Files.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList();
            return report;
        }
    }
}
