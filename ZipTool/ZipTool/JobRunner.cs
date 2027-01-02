using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;

namespace ZipTool
{
    /// <summary>圧縮・解凍を裏で実行して、進み具合・ログ・結果を画面に出す(設定画面と小さな実行画面で共通)</summary>
    internal static class JobRunner
    {
        /// <returns>中止も失敗もスキップもなく終わったら true(画面を自動で閉じてよい)</returns>
        public static async Task<bool> RunAsync(Func<ZipService, CancellationToken, ZipResult> work, string label,
            CancellationToken token, RangeBase progressBar, TextBox logBox, TextBlock statusText)
        {
            Dispatcher dispatcher = statusText.Dispatcher;
            Action<string> appendLog = line =>
            {
                logBox.Visibility = Visibility.Visible; // 失敗・スキップがあったときだけ欄を出す
                logBox.AppendText(line + Environment.NewLine);
                logBox.ScrollToEnd();
            };
            logBox.Clear();
            logBox.Visibility = Visibility.Collapsed;
            progressBar.Value = 0;
            int jobsDone = 0, jobsTotal = 0;
            statusText.Text = "準備中…";

            // ログ欄への反映は後回しになるので、ログがあったかは出した時点(裏のスレッド)で覚えておく
            bool logged = false;
            var service = new ZipService
            {
                // 完了数 / 全体数(複数のフォルダ・zipを処理するとき、いくつ終わったか)
                JobProgress = (done, total) => dispatcher.BeginInvoke(new Action(() =>
                {
                    jobsDone = done;
                    jobsTotal = total;
                    statusText.Text = done + " / " + total + " 完了";
                })),
                Log = line =>
                {
                    logged = true;
                    dispatcher.BeginInvoke(appendLog, line);
                },
                Progress = (done, total) => dispatcher.BeginInvoke(new Action(() =>
                    progressBar.Value = total == 0 ? 0 : 1000.0 * done / total)),
            };

            ZipResult result;
            try
            {
                try
                {
                    result = await Task.Run(() => work(service, token));
                }
                finally
                {
                    // 後回しにした途中の表示を全部済ませてから結果を書く(残っていると「(失敗 1)」が途中の表示で上書きされる)
                    await dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
                }
            }
            catch (OperationCanceledException)
            {
                statusText.Text = label + "を中止しました(" + jobsDone + " / " + jobsTotal + " 完了)";
                return false;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
            {
                appendLog("失敗: " + FailureText.Describe(ex));
                result = new ZipResult { Failed = 1 };
            }

            progressBar.Value = 1000;
            int all = result.Succeeded + result.Failed;
            statusText.Text = result.Succeeded + " / " + all + " 完了" + (result.Failed > 0 ? "(失敗 " + result.Failed + ")" : "");
            // スキップは失敗に数えないので、ログがあったかも見る(閉じると読めない)
            return result.Failed == 0 && !logged;
        }

        /// <summary>結果がちらっと見える間をおいて閉じる</summary>
        public static void CloseSoon(Window window)
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
            timer.Tick += (sender, args) =>
            {
                timer.Stop();
                window.Close();
            };
            timer.Start();
        }
    }
}
