namespace Forge.Core;

public sealed record ProductionSettings
{
    public List<Prerequisite> Prerequisites { get; set; } = [];
    public List<InstallerAction> Actions { get; set; } = [];
    public List<WindowsService> Services { get; set; } = [];
    public List<FileAssociation> Associations { get; set; } = [];
    public int? MinimumWindowsBuild { get; set; }
    public RequiredBitness Bitness { get; set; }
    public bool BuildExecutable { get; set; }
    public SigningSettings Signing { get; set; } = new();
}

public enum RequiredBitness { Any, X86, X64 }

public sealed record Prerequisite
{
    public string Name { get; set; } = "";
    public string Installer { get; set; } = "";
    public string Arguments { get; set; } = "";
    public PrerequisiteKind Kind { get; set; }
    public string Architecture { get; set; } = "x64";
    public string? MinimumVersion { get; set; }
    public string? RuntimeFamily { get; set; }
    public string? DetectionFile { get; set; }
    public bool Elevate { get; set; } = true;
}

public enum InstallerActionKind { Executable, PowerShell }
public enum InstallerActionWhen { Install, Uninstall }

public sealed record InstallerAction
{
    public string Id { get; set; } = "";
    public InstallerActionKind Kind { get; set; }
    public InstallerActionWhen When { get; set; }
    public string File { get; set; } = "";
    public string Arguments { get; set; } = "";
    public string? Condition { get; set; }
    public string? RollbackFile { get; set; }
    public string? RollbackArguments { get; set; }
}

public enum ServiceAccount { LocalService, LocalSystem, NetworkService }

public sealed record WindowsService
{
    public string Name { get; set; } = "";
    public string? DisplayName { get; set; }
    public string? Description { get; set; }
    public string File { get; set; } = "";
    public string? Arguments { get; set; }
    public ServiceAccount Account { get; set; }
    public bool Automatic { get; set; } = true;
    public bool StartOnInstall { get; set; } = true;
}

public sealed record FileAssociation
{
    public string Extension { get; set; } = "";
    public string ProgId { get; set; } = "";
    public string Description { get; set; } = "";
    public string File { get; set; } = "";
}

public sealed record SigningSettings
{
    public string? Thumbprint { get; set; }
    public string? PfxPath { get; set; }
    public string? PasswordEnvironmentVariable { get; set; }
    public string? TimestampUrl { get; set; }
}
