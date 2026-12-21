using System.Windows;

namespace MoviePlayer
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            StcWpfExceptionGuard.Install(this);
            StandardTemplate.Wpf.WpfDarkTheme.Install("MoviePlayer");
            base.OnStartup(e);
        }
    }
}
