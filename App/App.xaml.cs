using Microsoft.UI.Xaml;

namespace Forge.App;

public sealed partial class EditorApp : Application
{
    private EditorWindow? window;

    public EditorApp() => InitializeComponent();

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        window = new EditorWindow();
        window.Activate();
    }
}
