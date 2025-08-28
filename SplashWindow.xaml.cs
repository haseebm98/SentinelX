using System.Threading.Tasks;
using System.Windows;

namespace CSDashboard
{
    public partial class SplashWindow : Window
    {
        public SplashWindow()
        {
            InitializeComponent();
            Loaded += SplashWindow_Loaded;
        }

        private async void SplashWindow_Loaded(object sender, RoutedEventArgs e)
        {
            await Task.Delay(5000); // time delay

            var main = new MainWindow();
            main.Show();

            Close();
        }
    }
}
