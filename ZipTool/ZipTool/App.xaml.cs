using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace ZipTool
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            StcWpfExceptionGuard.Install(this);
            // 小さな設定画面だけなので CPU で描く(GPU で描くと起動のたびにグラフィックドライバーを読み込んでメモリが増える)
            RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
            base.OnStartup(e);

            // 右クリックから: ZipTool.exe compress "パス"  /  ZipTool.exe extract "パス"。引数なしは設定画面だけ
            string verb = null;
            List<string> paths = new List<string>();
            if (e.Args.Length > 0 && (e.Args[0] == "compress" || e.Args[0] == "extract"))
            {
                verb = e.Args[0];
                paths = e.Args.Skip(1).ToList();
                paths = SingleInstance.Collect(verb, paths);
                if (paths == null)
                {
                    Shutdown(); // 最初の起動に渡したので、ここは終わり
                    return;
                }
            }

            new MainWindow(verb, paths).Show();
        }
    }
}
