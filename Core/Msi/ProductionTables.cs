using System.Globalization;
using Forge.Wizard;

namespace Forge.Core.Msi;

internal sealed partial class PackageWriter
{
    private void WriteProduction(MsiDatabase database, InstallerLanguage language)
    {
        var production = project.Production;
        if (production.MinimumWindowsBuild is { } minimum)
            launchConditions.Add([$"Installed OR WindowsBuild >= {minimum.ToString(CultureInfo.InvariantCulture)}",
                string.Format(CultureInfo.InvariantCulture, language["windowsBuild"], minimum)]);
        if (production.Bitness == RequiredBitness.X64)
            launchConditions.Add(["Installed OR VersionNT64", language["require64"]]);
        if (production.Bitness == RequiredBitness.X86)
            launchConditions.Add(["Installed OR NOT VersionNT64", language["require32"]]);

        foreach (var association in production.Associations)
        {
            var target = fileTargets[association.File];
            string id = "SF_A_" + Hash(association.Extension.ToUpperInvariant());
            registry.Add([id + "_Type", 0, association.ProgId, null, association.Description, target.Component]);
            registry.Add([id + "_Open", 0, $@"{association.ProgId}\shell\open\command", null,
                $"\"[#{target.Id}]\" \"%1\"", target.Component]);
            registry.Add([id + "_List", 0, $@".{association.Extension}\OpenWithProgids", association.ProgId, "", target.Component]);
        }

        if (production.Services.Count != 0)
            WriteServices(database, production.Services);
        if (winUi || production.Actions.Count != 0)
            WriteActions(database, production.Actions);
    }

    private void WriteServices(MsiDatabase database, List<WindowsService> services)
    {
        List<object?[]> install = [];
        List<object?[]> control = [];
        foreach (var item in services)
        {
            string key = "SF_SVC_" + Hash(item.Name.ToUpperInvariant());
            string component = fileTargets[item.File].Component;
            string? account = item.Account switch
            {
                ServiceAccount.LocalService => @"NT AUTHORITY\LocalService",
                ServiceAccount.NetworkService => @"NT AUTHORITY\NetworkService",
                _ => null
            };
            install.Add([key, item.Name, item.DisplayName, 16, item.Automatic ? 2 : 3, 0x8001, null, null,
                account, null, item.Arguments, component, item.Description]);
            control.Add([key, item.Name, 0xA2 | (item.StartOnInstall ? 1 : 0), null, 1, component]);
        }

        database.Create("ServiceInstall",
            "ServiceInstall CHAR(72) NOT NULL, Name CHAR(255) NOT NULL, DisplayName CHAR(255) LOCALIZABLE, ServiceType LONG NOT NULL, StartType LONG NOT NULL, ErrorControl LONG NOT NULL, LoadOrderGroup CHAR(255), Dependencies CHAR(255), StartName CHAR(255), Password CHAR(255), Arguments CHAR(255), Component_ CHAR(72) NOT NULL, Description CHAR(255) LOCALIZABLE PRIMARY KEY ServiceInstall", install);
        database.Create("ServiceControl",
            "ServiceControl CHAR(72) NOT NULL, Name CHAR(255) NOT NULL, Event SHORT NOT NULL, Arguments CHAR(255), Wait SHORT, Component_ CHAR(72) NOT NULL PRIMARY KEY ServiceControl", control);
        Action("StopServices", 1900);
        Action("DeleteServices", 2000);
        Action("InstallServices", 5800);
        Action("StartServices", 5900);
    }

    private void WriteActions(MsiDatabase database, List<InstallerAction> actions)
    {
        int install = 4020;
        int uninstall = 2050;
        List<object?[]> rows = [];
        if (winUi)
        {
            rows.Add([WizardContract.RestoreFolderAction, 1, WizardContract.MaintenanceBinary, "RestoreInstallFolder"]);
            Action(WizardContract.RestoreFolderAction, WizardContract.RestoreFolderSequence, WizardContract.RestoreFolderCondition);
            rows.Add(["SF_SetInstallLocation", 51, "ARPINSTALLLOCATION", "[INSTALLDIR]"]);
            Action("SF_SetInstallLocation", 1010, "REMOVE <> \"ALL\"");
        }
        foreach (var item in actions)
        {
            var target = fileTargets[item.File];
            bool installing = item.When == InstallerActionWhen.Install;
            string state = installing ? $"(${target.Component} = 3) AND (?{target.Component} <> 3)"
                : $"(?{target.Component} = 3) AND (${target.Component} = 2)";
            string condition = item.Condition is { Length: > 0 } custom ? $"{state} AND ({custom})" : state;
            ref int sequence = ref (installing ? ref install : ref uninstall);
            if (item.RollbackFile is { } rollback)
                Add(item, "SF_RB_" + item.Id, fileTargets[rollback].Id, item.RollbackArguments, 0x100, condition, sequence++);
            Add(item, "SF_CA_" + item.Id, target.Id, item.Arguments, 0, condition, sequence++);
        }
        database.Create("CustomAction",
            "Action CHAR(72) NOT NULL, Type SHORT NOT NULL, Source CHAR(72), Target LONGCHAR LOCALIZABLE PRIMARY KEY Action", rows);

        void Add(InstallerAction item, string id, string file, string? arguments, int flags, string condition, int sequence)
        {
            int context = 0x400 | (perUser ? 0 : 0x800) | flags;
            bool script = item.Kind == InstallerActionKind.PowerShell;
            string? command = script
                ? $"\"[SystemFolder]WindowsPowerShell\\v1.0\\powershell.exe\" -NoLogo -NoProfile -NonInteractive -File \"[#{file}]\" {arguments}".TrimEnd()
                : arguments;
            rows.Add([id, (script ? 34 : 18) | context, script ? "SystemFolder" : file, command]);
            Action(id, sequence, condition);
        }
    }
}
