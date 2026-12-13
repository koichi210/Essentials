using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Launcher
{
    /// <summary>
    /// App.xaml の相互作用ロジック
    /// </summary>
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            // ボタンと文字だけの画面なので CPU で描く。GPU で描くと起動のたびにグラフィックドライバー一式(数十 MB)を読み込み、
            // 窓が出るのも遅くなる(最初の窓を作る前に決める必要があるので、StartupUri の窓より先のここで設定する)
            RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
            StandardTemplate.Wpf.WpfDarkTheme.Install("Launcher");
            base.OnStartup(e);
        }
    }
}
