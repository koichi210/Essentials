using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ZipTool.Tests
{
    [TestClass]
    public class JobRunnerTests
    {
        /// <summary>画面のスレッドを作って1回実行し、終わった後に残る状況欄の文を返す</summary>
        private static string RunAndGetStatus(DispatcherPriority startPriority, CancellationTokenSource cts, Func<ZipService, ZipResult> work)
        {
            string text = null;
            Exception error = null;
            var thread = new Thread(() =>
            {
                Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
                dispatcher.BeginInvoke(startPriority, new Action(async () =>
                {
                    try
                    {
                        var status = new TextBlock();
                        await JobRunner.RunAsync((svc, ct) => work(svc), "解凍", cts.Token, new ProgressBar { Maximum = 1000 }, new TextBox(), status);
                        await dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle); // 後から届く表示も全部済ませる
                        text = status.Text;
                    }
                    catch (Exception ex)
                    {
                        error = ex;
                    }
                    dispatcher.InvokeShutdown();
                }));
                Dispatcher.Run();
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.IsBackground = true;
            thread.Start();
            Assert.IsTrue(thread.Join(TimeSpan.FromSeconds(20)), "終わらない");
            Assert.IsNull(error, error?.ToString());
            return text;
        }

        [DataTestMethod]
        [DataRow(DispatcherPriority.Send)]
        [DataRow(DispatcherPriority.Normal)]
        [DataRow(DispatcherPriority.Input)]
        public void 失敗の数は途中の表示に上書きされない(DispatcherPriority startPriority)
        {
            using (var cts = new CancellationTokenSource())
            {
                for (int i = 0; i < 20; i++)
                {
                    string text = RunAndGetStatus(startPriority, cts, svc =>
                    {
                        for (int n = 0; n < 200; n++) svc.Progress(n, 200);
                        svc.JobProgress(2, 3);
                        return new ZipResult { Succeeded = 2, Failed = 1 };
                    });
                    Assert.AreEqual("2 / 3 完了(失敗 1)", text);
                }
            }
        }

        [TestMethod]
        public void 中止したときは終わった数まで出す()
        {
            using (var cts = new CancellationTokenSource())
            {
                string text = RunAndGetStatus(DispatcherPriority.Send, cts, svc =>
                {
                    svc.JobProgress(1, 3);
                    throw new OperationCanceledException();
                });
                Assert.AreEqual("解凍を中止しました(1 / 3 完了)", text);
            }
        }
    }
}
