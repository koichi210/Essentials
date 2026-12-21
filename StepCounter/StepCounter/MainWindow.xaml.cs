using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace StepCounter
{
    // 表に出す1行(言語別・ファイル別 共通)
    public sealed class RowView
    {
        public string Name { get; set; }
        public string Language { get; set; }
        public int Files { get; set; }
        public int Total { get; set; }
        public int Code { get; set; }
        public int Comment { get; set; }
        public int Blank { get; set; }
        public int Steps { get; set; }
    }

    public sealed class Settings
    {
        public bool IncludeCode { get; set; } = true;
        public bool IncludeComment { get; set; } = true;
        public bool IncludeBlank { get; set; } = true;
        public bool Recurse { get; set; } = true;
        public bool SkipMinified { get; set; } = true;
        public string ExcludeFolders { get; set; }
        public List<string> Languages { get; set; }
    }

    public partial class MainWindow : Window
    {
        private static readonly string[] MainLanguages = { "C/C++", "C#", "Python", "JavaScript", "TypeScript" };

        private readonly Dictionary<string, CheckBox> _languageChecks = new Dictionary<string, CheckBox>();
        private readonly string _settingsPath;
        private ScanReport _report;
        private bool _counting;

        public MainWindow(List<string> initialTargets)
        {
            InitializeComponent();
            StandardTemplate.Wpf.WpfDarkTheme.AttachSystemMenu(this);

            foreach (LanguageDef def in Languages.All)
            {
                CheckBox box = new CheckBox
                {
                    Content = def.Name,
                    IsChecked = true,
                    Margin = new Thickness(0, 0, 14, 4),
                    ToolTip = "拡張子: " + string.Join(" ", def.Extensions.Select(e => "." + e)),
                };
                _languageChecks[def.Name] = box;
                LanguagePanel.Children.Add(box);
            }

            _settingsPath = Path.Combine(StandardTemplate.UserDataLocation.GetUserDataFolder("StepCounter"), "settings.json");
            LoadSettings();

            foreach (string path in initialTargets)
            {
                AddTarget(path);
            }
            UpdateEmptyHint();
        }

        // ---------------- 対象の追加・削除 ----------------

        private void AddTarget(string path)
        {
            if (!File.Exists(path) && !Directory.Exists(path))
            {
                return;
            }
            string full = Path.GetFullPath(path);
            if (!TargetList.Items.Cast<string>().Any(t => string.Equals(t, full, StringComparison.OrdinalIgnoreCase)))
            {
                TargetList.Items.Add(full);
            }
            UpdateEmptyHint();
        }

        private void UpdateEmptyHint()
        {
            EmptyHint.Visibility = TargetList.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void AddFolder_Click(object sender, RoutedEventArgs e)
        {
            Microsoft.Win32.OpenFolderDialog dialog = new Microsoft.Win32.OpenFolderDialog { Multiselect = true, Title = "数えるフォルダを選ぶ" };
            if (dialog.ShowDialog(this) == true)
            {
                foreach (string folder in dialog.FolderNames)
                {
                    AddTarget(folder);
                }
            }
        }

        private void AddFile_Click(object sender, RoutedEventArgs e)
        {
            string filter = "ソースコード|" + string.Join(";", Languages.All.SelectMany(l => l.Extensions).Select(x => "*." + x)) + "|すべてのファイル|*.*";
            Microsoft.Win32.OpenFileDialog dialog = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Filter = filter };
            if (dialog.ShowDialog(this) == true)
            {
                foreach (string file in dialog.FileNames)
                {
                    AddTarget(file);
                }
            }
        }

        private void RemoveTarget_Click(object sender, RoutedEventArgs e)
        {
            foreach (object item in TargetList.SelectedItems.Cast<object>().ToList())
            {
                TargetList.Items.Remove(item);
            }
            UpdateEmptyHint();
        }

        private void TargetList_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Delete)
            {
                RemoveTarget_Click(sender, e);
                e.Handled = true;
            }
        }

        private void Window_PreviewDragOver(object sender, DragEventArgs e)
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        private void Window_PreviewDrop(object sender, DragEventArgs e)
        {
            string[] paths = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (paths != null)
            {
                foreach (string path in paths)
                {
                    AddTarget(path);
                }
            }
            e.Handled = true;
        }

        // ---------------- 言語の選択 ----------------

        private void LanguageAll_Click(object sender, RoutedEventArgs e)
        {
            foreach (CheckBox box in _languageChecks.Values)
            {
                box.IsChecked = true;
            }
        }

        private void LanguageNone_Click(object sender, RoutedEventArgs e)
        {
            foreach (CheckBox box in _languageChecks.Values)
            {
                box.IsChecked = false;
            }
        }

        private void LanguageMain_Click(object sender, RoutedEventArgs e)
        {
            foreach (KeyValuePair<string, CheckBox> pair in _languageChecks)
            {
                pair.Value.IsChecked = MainLanguages.Contains(pair.Key);
            }
        }

        // ---------------- 数える ----------------

        private async void CountButton_Click(object sender, RoutedEventArgs e)
        {
            if (_counting)
            {
                return;
            }
            if (TargetList.Items.Count == 0)
            {
                MessageBox.Show(this, "対象のフォルダかファイルを追加してください。", Title, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            ScanOptions options = BuildOptions();
            if (options.LanguageNames.Count == 0)
            {
                MessageBox.Show(this, "数える言語を1つ以上選んでください。", Title, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            _counting = true;
            CountButton.IsEnabled = false;
            CsvButton.IsEnabled = false;
            CopyButton.IsEnabled = false;
            StatusText.Text = "ファイルを探しています…";
            try
            {
                List<string> files = await Task.Run(() => Scanner.EnumerateFiles(options));
                int total = files.Count;
                StatusText.Text = total + " ファイルを数えています…";
                Progress<int> progress = new Progress<int>(done => StatusText.Text = done + " / " + total + " ファイルを数えています…");
                _report = await Task.Run(() => Scanner.Count(files, options, progress, CancellationToken.None));
                ShowResults();

                StringBuilder status = new StringBuilder(_report.Files.Count + " ファイルを数えました");
                if (_report.SkippedBinary > 0) status.Append(" ／ バイナリ " + _report.SkippedBinary + " 件を除外");
                if (_report.SkippedTooBig > 0) status.Append(" ／ 20MB超 " + _report.SkippedTooBig + " 件を除外");
                if (_report.Failed > 0) status.Append(" ／ 読めなかった " + _report.Failed + " 件");
                StatusText.Text = status.ToString();
                CsvButton.IsEnabled = CopyButton.IsEnabled = _report.Files.Count > 0;
            }
            catch (Exception ex)
            {
                StatusText.Text = "失敗しました: " + ex.Message;
            }
            finally
            {
                _counting = false;
                CountButton.IsEnabled = true;
            }
        }

        private ScanOptions BuildOptions()
        {
            ScanOptions options = new ScanOptions
            {
                Recurse = RecurseCheck.IsChecked == true,
                SkipMinified = SkipMinCheck.IsChecked == true,
            };
            options.Targets.AddRange(TargetList.Items.Cast<string>());
            foreach (KeyValuePair<string, CheckBox> pair in _languageChecks)
            {
                if (pair.Value.IsChecked == true)
                {
                    options.LanguageNames.Add(pair.Key);
                }
            }
            foreach (string name in ExcludeBox.Text.Split(new[] { ';', ',', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                options.ExcludeFolders.Add(name.Trim());
            }
            return options;
        }

        private void Include_Changed(object sender, RoutedEventArgs e)
        {
            if (_report != null)
            {
                ShowResults();
            }
        }

        // ステップ数 = チェックを入れた種類の行の合計
        private int Steps(LineCount c)
        {
            return (IncludeCode.IsChecked == true ? c.Code : 0)
                 + (IncludeComment.IsChecked == true ? c.Comment : 0)
                 + (IncludeBlank.IsChecked == true ? c.Blank : 0);
        }

        private RowView ToRow(string name, string language, int files, LineCount c)
        {
            return new RowView
            {
                Name = name, Language = language, Files = files,
                Total = c.Total, Code = c.Code, Comment = c.Comment, Blank = c.Blank, Steps = Steps(c),
            };
        }

        private List<RowView> BuildLanguageRows()
        {
            List<RowView> rows = new List<RowView>();
            foreach (IGrouping<string, FileResult> group in _report.Files.GroupBy(f => f.Language).OrderByDescending(g => g.Sum(f => Steps(f.Lines))))
            {
                LineCount sum = new LineCount();
                foreach (FileResult f in group)
                {
                    sum.Add(f.Lines);
                }
                rows.Add(ToRow(group.Key, group.Key, group.Count(), sum));
            }
            return rows;
        }

        private LineCount GrandTotal()
        {
            LineCount sum = new LineCount();
            foreach (FileResult f in _report.Files)
            {
                sum.Add(f.Lines);
            }
            return sum;
        }

        private void ShowResults()
        {
            LanguageGrid.ItemsSource = BuildLanguageRows();
            FileGrid.ItemsSource = _report.Files.Select(f => ToRow(f.Path, f.Language, 1, f.Lines)).ToList();

            LineCount sum = GrandTotal();
            TotalText.Text = "ステップ数 " + Steps(sum).ToString("N0") + "   (ファイル " + _report.Files.Count.ToString("N0")
                + " ／ 全行 " + sum.Total.ToString("N0") + " ・ コード " + sum.Code.ToString("N0")
                + " ・ コメント " + sum.Comment.ToString("N0") + " ・ 空行 " + sum.Blank.ToString("N0") + ")";
        }

        // ---------------- 保存・コピー ----------------

        private static string Csv(string s)
        {
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        }

        private void CsvButton_Click(object sender, RoutedEventArgs e)
        {
            if (_report == null)
            {
                return;
            }
            Microsoft.Win32.SaveFileDialog dialog = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "CSV|*.csv", FileName = "StepCount_" + DateTime.Now.ToString("yyyyMMdd_HHmm") + ".csv",
            };
            if (dialog.ShowDialog(this) != true)
            {
                return;
            }
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("ファイル,言語,ステップ数,全行,コード,コメント,空行");
            foreach (FileResult f in _report.Files)
            {
                sb.AppendLine(string.Join(",", Csv(f.Path), Csv(f.Language), Steps(f.Lines), f.Lines.Total, f.Lines.Code, f.Lines.Comment, f.Lines.Blank));
            }
            LineCount sum = GrandTotal();
            sb.AppendLine(string.Join(",", Csv("合計"), Csv(""), Steps(sum), sum.Total, sum.Code, sum.Comment, sum.Blank));
            // Excel で文字化けしないよう BOM 付き UTF-8
            File.WriteAllText(dialog.FileName, sb.ToString(), new UTF8Encoding(true));
            StatusText.Text = "CSV に保存しました: " + dialog.FileName;
        }

        private void CopyButton_Click(object sender, RoutedEventArgs e)
        {
            if (_report == null)
            {
                return;
            }
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("言語\tファイル数\tステップ数\t全行\tコード\tコメント\t空行");
            foreach (RowView r in BuildLanguageRows())
            {
                sb.AppendLine(string.Join("\t", r.Name, r.Files, r.Steps, r.Total, r.Code, r.Comment, r.Blank));
            }
            LineCount sum = GrandTotal();
            sb.AppendLine(string.Join("\t", "合計", _report.Files.Count, Steps(sum), sum.Total, sum.Code, sum.Comment, sum.Blank));
            Clipboard.SetText(sb.ToString());
            StatusText.Text = "言語別の表をコピーしました(Excel などに貼れます)";
        }

        // ---------------- 設定 ----------------

        private void LoadSettings()
        {
            Settings s = new Settings();
            try
            {
                if (File.Exists(_settingsPath))
                {
                    s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(_settingsPath)) ?? s;
                }
            }
            catch (Exception ex) when (ex is IOException || ex is JsonException || ex is UnauthorizedAccessException)
            {
            }
            IncludeCode.IsChecked = s.IncludeCode;
            IncludeComment.IsChecked = s.IncludeComment;
            IncludeBlank.IsChecked = s.IncludeBlank;
            RecurseCheck.IsChecked = s.Recurse;
            SkipMinCheck.IsChecked = s.SkipMinified;
            ExcludeBox.Text = s.ExcludeFolders ?? string.Join(";", Scanner.DefaultExcludeFolders);
            if (s.Languages != null)
            {
                foreach (KeyValuePair<string, CheckBox> pair in _languageChecks)
                {
                    pair.Value.IsChecked = s.Languages.Contains(pair.Key);
                }
            }
        }

        private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            Settings s = new Settings
            {
                IncludeCode = IncludeCode.IsChecked == true,
                IncludeComment = IncludeComment.IsChecked == true,
                IncludeBlank = IncludeBlank.IsChecked == true,
                Recurse = RecurseCheck.IsChecked == true,
                SkipMinified = SkipMinCheck.IsChecked == true,
                ExcludeFolders = ExcludeBox.Text,
                Languages = _languageChecks.Where(p => p.Value.IsChecked == true).Select(p => p.Key).ToList(),
            };
            try
            {
                File.WriteAllText(_settingsPath, JsonSerializer.Serialize(s, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
            }
        }
    }
}
