using System.Text.Json;
using Microsoft.UI.Xaml;

namespace Forge.Wizard;

public sealed partial class WizardApp : Application
{
    private WizardWindow? window;

    public WizardApp() => InitializeComponent();

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            string file = Path.Combine(Path.GetDirectoryName(Environment.ProcessPath!)!, WizardContract.Configuration);
            var data = JsonSerializer.Deserialize<WizardData>(File.ReadAllText(file)) ?? throw new InvalidDataException("Missing installer settings.");
            var incoming = new BinaryReader(Console.OpenStandardInput());
            var outgoing = new BinaryWriter(Console.OpenStandardOutput());
            window = new WizardWindow(data, incoming, outgoing);
            window.Activate();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Exit();
        }
    }
}
