using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace EventRecorder
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            StcWpfExceptionGuard.Install(this);
            StandardTemplate.Wpf.WpfDarkTheme.Install("EventRecorder");

            // 画面の描画をGPUを使わないソフトウェア描画にする(最初のウィンドウを作る前に設定する必要がある)。
            // GPU描画だとグラフィックドライバ(シェーダーのコンパイラ等)がこのプロセスの中に読み込まれ、
            // それだけで専用メモリが30MB以上増えていた。このアプリは表やボタンを並べた画面だけで
            // アニメーション等の重い描画は無いので、ソフトウェア描画でも見た目・速さは変わらない
            RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;

            base.OnStartup(e);
        }
    }
}
