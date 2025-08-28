using System.Windows;

namespace CSDashboard
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            var splash = new SplashWindow(); // <-- your custom window
            splash.Show();
        }
    }
}
