using Moonlight.Core;
using Moonlight.Input;
using Windows.Graphics.Display;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace Moonlight.Pages
{
    public sealed partial class EditorPage : Page, IHandlesBack
    {
        private bool done;

        public EditorPage()
        {
            InitializeComponent();
            Editor.Done += () => { done = true; if (Frame.CanGoBack) Frame.GoBack(); };
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            DisplayInformation.AutoRotationPreferences = DisplayOrientations.Landscape | DisplayOrientations.LandscapeFlipped;
            Phone.ShowStatusBar(false);
            Phone.FullScreen(true);
            Editor.Begin(Pad, Layouts.For(""), null);
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            Phone.FullScreen(false);
        }

        public bool GoBack()
        {
            if (done) return false;
            Editor.Finish();        // keeps the changes, then leaves
            return true;
        }
    }
}
