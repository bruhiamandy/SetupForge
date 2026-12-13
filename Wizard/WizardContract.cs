namespace Forge.Wizard;

internal sealed record WizardData(string Product, string Publisher, string Version, string InstallFolder,
    bool PerUser, bool HasDesktopShortcut, bool HasStartMenuShortcut, Dictionary<string, string> Copy);

internal static class WizardContract
{
    internal const string Executable = "Forge.Wizard.exe";
    internal const string Configuration = "Wizard.json";
    internal const string License = "License.rtf";
    internal const string Banner = "Banner.bmp";
    internal const string Artwork = "Artwork.bmp";
    internal const string DesktopProperty = "SF_DESKTOP_SHORTCUTS";
    internal const string StartMenuProperty = "SF_STARTMENU_SHORTCUTS";
    internal const string InstallDirectory = "INSTALLDIR";
    internal const string MaintenanceProperty = "SF_WIZARD_MAINTENANCE";
    internal const string UpgradeStateKey = "SF_WIZARD_STATE_KEY";
    internal const string LegacyComponent = "SF_WIZARD_LEGACY_COMPONENT";
    internal const string MaintenanceBinary = "SF_WizardBridge";
    internal const string RestoreFolderAction = "SF_RestoreInstallFolder";
    internal const string RestoreFolderCondition = "Installed AND NOT INSTALLDIR";
    internal const int RestoreFolderSequence = 790;

    internal const byte Cancel = 0;
    internal const byte Install = 1;
    internal const byte Repair = 2;
    internal const byte Complete = 3;
    internal const byte Remove = 4;
}
