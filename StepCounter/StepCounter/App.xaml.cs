using System.Linq;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace StepCounter
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            StcWpfExceptionGuard.Install(this);
            StandardTemplate.Wpf.WpfDarkTheme.Install("StepCounter");
            // 表だけの小さな画面なので CPU で描く(GPU で描くと起動のたびにグラフィックドライバーを読み込んでメモリが増える)
            RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
            base.OnStartup(e);

            // StepCounter.exe "フォルダ or ファイル" ... で起動すると、最初から対象に入る
            new MainWindow(e.Args.ToList()).Show();
        }
    }
}
