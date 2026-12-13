using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace FiddleAroundString
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            StcWpfExceptionGuard.Install(this);
            StandardTemplate.Wpf.WpfDarkTheme.Install("FiddleAroundString");
            // 画面が小さく動きも無いので、GPU(Direct3D)を使わずソフトウェアで描く。
            // GPU描画の準備だけで専用メモリが約28MB増え、起動も遅くなっていたため(描画結果は同じ)。
            // ウィンドウを作る前に設定する必要があるので、base.OnStartup(StartupUriのウィンドウ生成)より前に置く
            RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
            base.OnStartup(e);
        }
    }
}
