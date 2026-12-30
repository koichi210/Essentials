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
            StandardTemplate.Wpf.WpfDarkTheme.Install("ZipTool");
            // 小さな設定画面だけなので CPU で描く(GPU で描くと起動のたびにグラフィックドライバーを読み込んでメモリが増える)
            RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
            base.OnStartup(e);

            // 右クリックから: ZipTool.exe compress|extract|extracthere|compresseach|compressbundle "パス"。引数なしは設定画面。
            // extracthere・compresseach・compressbundle は画面で確認せず、すぐ処理を始める
            string verb = null;
            List<string> paths = new List<string>();
            if (e.Args.Length > 0 && (e.Args[0] == "compress" || e.Args[0] == "extract" || e.Args[0] == "extracthere"
                || e.Args[0] == "compresseach" || e.Args[0] == "compressbundle"))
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

            // zip・rar をダブルクリックして(ZipTool.exe "パス" で)起動されたら、中身を見る画面を開く
            List<string> archives = verb == null ? e.Args.Where(ArchiveFile.IsSupported).ToList() : new List<string>();
            if (archives.Count > 0)
            {
                foreach (string archive in archives)
                {
                    new ArchiveViewerWindow(archive).Show();
                }
                return;
            }

            // すぐ処理を始める項目は、設定の無い小さな画面。ほかは設定画面
            if (verb == "extracthere" || verb == "compresseach" || verb == "compressbundle")
            {
                new QuickWindow(verb, paths).Show();
            }
            else
            {
                new MainWindow(verb, paths).Show();
            }
        }
    }
}
