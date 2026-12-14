using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace ImageWebpConverter
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            StcWpfExceptionGuard.Install(this);
            StandardTemplate.Wpf.WpfDarkTheme.Install("ImageWebpConverter");
            // ボタンとログだけの画面なので CPU で描く。GPU で描くと起動のたびにグラフィックドライバー一式を読み込み、
            // メモリが30MB近く増える(最初の窓を作る前に決める必要があるので、StartupUri の窓より先のここで設定する)
            RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
            base.OnStartup(e);
        }
    }
}
