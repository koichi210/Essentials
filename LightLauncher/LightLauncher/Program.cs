using System;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace LightLauncher
{
    /// <summary>
    /// 起動の入口。
    /// ・LightLauncher.exe          … 常駐して窓を出す
    /// ・LightLauncher.exe --tray   … 窓を出さずに常駐だけする(秘書さんの StartupLaunch から起こす用)
    /// ・LightLauncher.exe --exit   … 動いている LightLauncher を終了させる(更新するとき。Publish-LightLauncher.ps1 が使う)
    /// ・もう動いているときは、新しく起動せずに動いている方の窓を出す(--tray なら何もしない)
    /// </summary>
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            bool tray = HasArg(args, "tray");
            StandardTemplate.WinFormsDarkTheme.Install("LightLauncher");
            bool exit = HasArg(args, "exit");

            using var showRequest = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\LightLauncher.Show");
            using var exitRequest = new EventWaitHandle(false, EventResetMode.ManualReset, @"Local\LightLauncher.Exit");
            if (exit)
            {
                exitRequest.Set();
                return;
            }

            using var instance = new Mutex(true, @"Local\LightLauncher.Instance", out bool first);
            if (!first)
            {
                if (!tray)
                {
                    showRequest.Set();
                }
                return;
            }
            exitRequest.Reset(); // 前に誰も受け取らなかった「終了して」は忘れる

            ApplicationConfiguration.Initialize();
            Application.Run(new TrayContext(!tray, showRequest, exitRequest));
            GC.KeepAlive(instance);
        }

        private static bool HasArg(string[] args, string name)
        {
            return args.Any(a => string.Equals(a, "--" + name, StringComparison.OrdinalIgnoreCase) || string.Equals(a, "/" + name, StringComparison.OrdinalIgnoreCase));
        }
    }
}
