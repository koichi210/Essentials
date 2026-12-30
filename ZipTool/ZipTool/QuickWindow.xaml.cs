using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;

namespace ZipTool
{
    /// <summary>
    /// 右クリックの「個別に圧縮」「まとめて1ファイルに圧縮」「ここに解凍」の画面。開いたらすぐ始めるので、設定の欄は無い。
    /// 圧縮率・作る場所などは、設定画面(MainWindow)で保存したものを使う。
    /// </summary>
    public partial class QuickWindow : Window
    {
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private bool _running = true;

        /// <param name="verb">"compresseach"・"compressbundle"・"extracthere"</param>
        public QuickWindow(string verb, IEnumerable<string> paths)
        {
            InitializeComponent();
            List<string> targets = paths
                .Select(p => p.Length > 3 ? p.TrimEnd('\\', '/') : p)
                .Where(p => Directory.Exists(p) || File.Exists(p))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            TargetList.ItemsSource = targets;
            Title = "ZipTool - " + (verb == "extracthere" ? "ここに解凍" : verb == "compressbundle" ? "まとめて1ファイルに圧縮" : "個別に圧縮");

            // Esc で閉じる(実行中は、うっかり閉じないよう何もしない)
            PreviewKeyDown += (sender, args) =>
            {
                if (args.Key == Key.Escape && !_running)
                {
                    args.Handled = true;
                    Close();
                }
            };
            Loaded += async (sender, args) => await StartAsync(verb, targets);
        }

        private async Task StartAsync(string verb, List<string> targets)
        {
            AppSettings s = AppSettings.Load(Path.Combine(StandardTemplate.UserDataLocation.GetUserDataFolder("ZipTool"), AppSettings.FileName));
            bool succeeded = false;
            if (verb == "extracthere")
            {
                // 解凍先の設定に関わらず、各zip・rarと同じ場所へ
                List<string> zips = targets.Where(ArchiveFile.IsSupported).ToList();
                if (zips.Count == 0)
                {
                    StatusText.Text = "解凍するzip・rarがありません。";
                }
                else
                {
                    succeeded = await RunAsync((svc, ct) => svc.Extract(zips, s.ExtractIntoNamedFolder, null, ct), "解凍");
                }
            }
            else if (targets.Count == 0)
            {
                StatusText.Text = "圧縮する対象がありません。";
            }
            else if (s.CompressToCustomFolder && string.IsNullOrEmpty(s.CompressFolder))
            {
                StatusText.Text = "zipを作る場所(指定)が空です。";
            }
            else
            {
                // 1つだけの選択なら「まとめて」も個別と同じ
                bool bundle = verb == "compressbundle" && targets.Count > 1;
                string bundleName = ZipService.DefaultBundleName(targets);
                string outDir = s.CompressToCustomFolder ? s.CompressFolder : null;
                succeeded = await RunAsync((svc, ct) => svc.Compress(targets, bundle, bundleName, outDir, s.Level, ct), "圧縮");
            }

            _running = false;
            ActionButton.Content = "閉じる";
            ActionButton.IsEnabled = true;
            if (succeeded && s.CloseWhenDone)
            {
                JobRunner.CloseSoon(this);
            }
        }

        private Task<bool> RunAsync(Func<ZipService, CancellationToken, ZipResult> work, string label)
        {
            return JobRunner.RunAsync(work, label, _cts.Token, WorkProgressBar, LogBox, StatusText);
        }

        private void ActionButton_Click(object sender, RoutedEventArgs e)
        {
            if (_running)
            {
                _cts.Cancel();
            }
            else
            {
                Close();
            }
        }

        private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (_running)
            {
                MessageBox.Show(this, "処理中です。「中止」してから閉じてください。", Title, MessageBoxButton.OK, MessageBoxImage.Information);
                e.Cancel = true;
                return;
            }
            _cts.Dispose();
        }
    }
}
