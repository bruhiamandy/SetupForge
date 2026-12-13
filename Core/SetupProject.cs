using System.Text.Json.Serialization;

namespace Forge.Core;

public sealed record SetupProject
{
    public int SchemaVersion { get; set; } = 1;
    [JsonRequired]
    public Product Product { get; set; } = new();
    public List<Feature> Features { get; set; } = [];
    public List<Shortcut> Shortcuts { get; set; } = [];
    public List<RegistryEntry> Registry { get; set; } = [];
    public List<EnvironmentEntry> Environment { get; set; } = [];
    public SetupUi SetupUi { get; set; } = new();
    public ProductionSettings Production { get; set; } = new();
}

public sealed record Product
{
    public string Name { get; set; } = "New application";
    public string Version { get; set; } = "1.0.0";
    public string Manufacturer { get; set; } = "New publisher";
    [JsonRequired]
    public Guid ProductCode { get; set; } = Guid.NewGuid();
    [JsonRequired]
    public Guid UpgradeCode { get; set; } = Guid.NewGuid();
    public string? Icon { get; set; }
    public string InstallDirectory { get; set; } = "New application";
    public InstallScope Scope { get; set; }
}

public enum InstallScope { PerUser, PerMachine }

public sealed record Feature
{
    public string Id { get; set; } = "Main";
    public string Title { get; set; } = "Main files";
    public string? Description { get; set; }
    public List<Component> Components { get; set; } = [];
}

public sealed record Component
{
    public string Id { get; set; } = "MainFiles";
    public Guid? Guid { get; set; }
    public string Directory { get; set; } = "";
    public List<PayloadFile> Files { get; set; } = [];
}

public sealed record PayloadFile
{
    public string Id { get; set; } = "";
    public string Source { get; set; } = "";
    public string? Name { get; set; }
}

public sealed record Shortcut
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string File { get; set; } = "";
    public ShortcutLocation Location { get; set; }
    public string? Arguments { get; set; }
    public string? Description { get; set; }
}

public enum ShortcutLocation { Desktop, StartMenu }

public sealed record RegistryEntry
{
    public string Id { get; set; } = "";
    public string Component { get; set; } = "";
    public RegistryRoot Root { get; set; } = RegistryRoot.CurrentUser;
    public string Key { get; set; } = "";
    public string? Name { get; set; }
    public string Value { get; set; } = "";
}

public enum RegistryRoot { ClassesRoot, CurrentUser, LocalMachine, Users }

public sealed record EnvironmentEntry
{
    public string Id { get; set; } = "";
    public string Component { get; set; } = "";
    public string Name { get; set; } = "";
    public string Value { get; set; } = "";
}

public enum DialogSequence { System, Guided, WinUi }

public sealed record SetupUi
{
    public DialogSequence Sequence { get; set; }
    public string Language { get; set; } = "en-US";
    public string? LicenseFile { get; set; }
    public string? BannerImage { get; set; }
    public string? DialogImage { get; set; }
    public string? WelcomeText { get; set; }
    public string? LicenseText { get; set; }
    public string? FolderText { get; set; }
    public string? ReadyText { get; set; }
    public string? ProgressText { get; set; }
    public string? FinishText { get; set; }
}
