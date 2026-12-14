using System.Collections.Generic;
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

            // 右クリックから: EpubImageConverter.exe open|topng|toepub "パス"…。引数なしは普通に起動する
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
