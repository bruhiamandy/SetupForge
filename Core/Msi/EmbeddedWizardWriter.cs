using System.Text.Json;
using Forge.Wizard;

namespace Forge.Core.Msi;

internal sealed class EmbeddedWizardWriter(SetupProject project, string projectFolder, InstallerLanguage language)
{
    internal string Write(MsiDatabase database, string temporary)
    {
        const string bridge = "Forge.WizardBridge.dll";
        string wizard = ExtractBuildResource("Forge.Core.Wizard.exe", WizardContract.Executable);
        string module = ExtractBuildResource("Forge.Core.WizardBridge.dll", bridge);
        var ui = project.SetupUi;
        var copy = new Dictionary<string, string>(language.Strings, StringComparer.Ordinal);
        Override("welcomeBody", ui.WelcomeText);
        Override("licenseBody", ui.LicenseText);
        Override("folderBody", ui.FolderText);
        Override("readyBody", ui.ReadyText);
        Override("progressBody", ui.ProgressText);
        Override("finishBody", ui.FinishText);

        var product = project.Product;
        var settings = new WizardData(product.Name, product.Manufacturer, product.Version, product.InstallDirectory,
            product.Scope == InstallScope.PerUser, project.Shortcuts.Any(item => item.Location == ShortcutLocation.Desktop),
            project.Shortcuts.Any(item => item.Location == ShortcutLocation.StartMenu), copy);
        string config = Path.Combine(temporary, WizardContract.Configuration);
        File.WriteAllText(config, JsonSerializer.Serialize(settings));
        List<object?[]> resources =
        [
            ["Bridge", bridge, 1, 0x08000003, new MsiDatabase.StreamFile(module)],
            ["Wizard", WizardContract.Executable, 0, null, new MsiDatabase.StreamFile(wizard)],
            ["Settings", WizardContract.Configuration, 0, null, new MsiDatabase.StreamFile(config)]
        ];
        AddAsset("LicenseRtf", WizardContract.License, ui.LicenseFile);
        AddAsset("BannerBmp", WizardContract.Banner, ui.BannerImage);
        AddAsset("ArtworkBmp", WizardContract.Artwork, ui.DialogImage);
        database.Create("MsiEmbeddedUI",
            "MsiEmbeddedUI CHAR(72) NOT NULL, FileName CHAR(255) NOT NULL LOCALIZABLE, Attributes SHORT NOT NULL, MessageFilter LONG, Data OBJECT NOT NULL PRIMARY KEY MsiEmbeddedUI",
            resources);
        return module;

        string ExtractBuildResource(string name, string file)
        {
            string path = Path.Combine(temporary, file);
            using var resource = typeof(EmbeddedWizardWriter).Assembly.GetManifestResourceStream(name)
                ?? throw new IOException("The WinUI wizard was not included in this build.");
            using var output = File.Create(path);
            resource.CopyTo(output);
            return path;
        }

        void Override(string key, string? value)
        {
            if (value is not null)
                copy[key] = value;
        }

        void AddAsset(string id, string name, string? path)
        {
            if (path is not null)
                resources.Add([id, name, 0, null, new MsiDatabase.StreamFile(ProjectPaths.ResolveSource(projectFolder, path))]);
        }
    }
}
