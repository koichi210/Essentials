using System.Collections.Generic;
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

            // 右クリックから: ImageWebpConverter.exe open|towebp|topng "パス"…。引数なしは普通に起動する
            LaunchArguments launch = LaunchArguments.Parse(e.Args);
            if (launch.FromContextMenu)
            {
                // 複数選択が長すぎて分けて起動されたときは、最初の起動にパスを集めて画面を1つにする
                List<string> paths = SingleInstance.Collect(launch.Verb, launch.Paths);
                if (paths == null)
                {
                    Shutdown(); // 最初の起動に渡したので、ここは終わり
                    return;
                }
                launch.Paths = paths;
            }

            new MainWindow(launch).Show();
        }
    }
}
