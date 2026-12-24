using Playnite.Controls;
using System.Windows;

namespace Playnite.Windows
{
    /// <summary>
    /// The window of a store page in the browser of Windows: the same window as <see cref="WebViewWindow"/>, window
    /// of Atrio with its theme, its icon and its title, with the browser in a child window instead of a control.
    /// </summary>
    public partial class WindowsWebViewWindow : WindowBase
    {
        public WindowsWebViewWindow() : base()
        {
            InitializeComponent();
        }

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            BrowserHost.Focus();
        }
    }
}
