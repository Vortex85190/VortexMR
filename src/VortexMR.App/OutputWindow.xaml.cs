using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace VortexMR.App
{
    /// <summary>
    /// Clean dedicated 16:9 output window for OBS Studio Window/Game Capture.
    /// Double-click or press F11 to toggle borderless fullscreen mode.
    /// </summary>
    public partial class OutputWindow : Window
    {
        private bool _borderless;

        public OutputWindow()
        {
            InitializeComponent();
        }

        public void SetSource(ImageSource source)
        {
            if (OutputImage.Source != source)
                OutputImage.Source = source;
        }

        private void ToggleBorderless()
        {
            _borderless = !_borderless;
            if (_borderless)
            {
                WindowStyle = WindowStyle.None;
                ResizeMode = ResizeMode.NoResize;
            }
            else
            {
                WindowStyle = WindowStyle.SingleBorderWindow;
                ResizeMode = ResizeMode.CanResize;
            }
        }

        private void Window_MouseDoubleClick(object sender, MouseButtonEventArgs e) => ToggleBorderless();

        private void Window_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.F11) ToggleBorderless();
            else if (e.Key == Key.Escape && _borderless) ToggleBorderless();
        }
    }
}
