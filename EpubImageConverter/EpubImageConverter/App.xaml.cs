using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace EpubImageConverter
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            StcWpfExceptionGuard.Install(this);
            StandardTemplate.Wpf.WpfDarkTheme.Install("EpubImageConverter");
            // ボタンとログだけの画面なので(プレビューのWebView2は自分で描くので関係ない) CPU で描く。GPU で描くと起動のたびにグラフィックドライバー一式を読み込み、
            // メモリが30MB近く増える(最初の窓を作る前に決める必要があるので、StartupUri の窓より先のここで設定する)
            System.Windows.Media.RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
            base.OnStartup(e);
        }
    }
}
