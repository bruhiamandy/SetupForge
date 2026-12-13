using Forge.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Forge.App;

internal sealed partial class EditorWindow
{
    private UIElement ProductionPage()
    {
        var settings = Project.Production;
        var tabs = new TabView { IsAddTabButtonVisible = false, Margin = new Thickness(18, 12, 18, 4) };
        string[] keys = ["platform", "prerequisites", "actions", "services", "associations", "signing"];
        Add("Platform", PlatformPage);
        Add("Prerequisites", PrerequisitesPage);
        Add("CustomActions", ActionsPage);
        Add("Services", ServicesPage);
        Add("Associations", AssociationsPage);
        Add("Signing", SigningPage);
        int selected = Array.IndexOf(keys, target?.Split('/').ElementAtOrDefault(1));
        tabs.SelectionChanged += (_, _) =>
        {
            if (tabs.SelectedItem is TabViewItem { Tag: Func<UIElement> render, Content: null } tab)
                tab.Content = render();
        };
        tabs.SelectedIndex = Math.Max(0, selected);
        if (tabs.SelectedItem is TabViewItem { Tag: Func<UIElement> initial, Content: null } current)
            current.Content = initial();
        return tabs;

        void Add(string name, Func<UIElement> content) =>
            tabs.TabItems.Add(new TabViewItem { Header = T(name), Tag = content, IsClosable = false });

        UIElement PlatformPage()
        {
            var panel = PageContent("Platform", "PlatformDescription");
            panel.Children.Add(Choice("ArtifactType", [(false, T("MsiPackage")), (true, T("SetupExecutable"))],
                () => settings.BuildExecutable, value => settings.BuildExecutable = value));
            panel.Children.Add(Field("MinimumWindowsBuild", () => settings.MinimumWindowsBuild?.ToString(),
                value => settings.MinimumWindowsBuild = value.Length == 0 ? null : int.TryParse(value, out int build) ? build : -1));
            panel.Children.Add(Choice("Bitness", [(RequiredBitness.Any, T("AnyBitness")),
                (RequiredBitness.X86, T("Only32Bit")), (RequiredBitness.X64, T("Only64Bit"))],
                () => settings.Bitness, value => settings.Bitness = value));
            return Scroll(panel);
        }

        UIElement PrerequisitesPage() => RecordPage("Prerequisites", "PrerequisitesDescription", settings.Prerequisites,
            item => item.Name, item => item.Name, () => new Prerequisite { Name = T("NewPrerequisite"), Kind = PrerequisiteKind.Executable },
            (item, panel) =>
            {
                panel.Children.Add(Field("Name", () => item.Name, value => item.Name = value));
                panel.Children.Add(Asset("PrerequisiteExe", ".exe", () => item.Installer, value => item.Installer = value ?? "", "production/prerequisites/installer"));
                panel.Children.Add(Field("Arguments", () => item.Arguments, value => item.Arguments = value));
                panel.Children.Add(Choice("PrerequisiteKind", [(PrerequisiteKind.Executable, T("CustomExecutable")),
                    (PrerequisiteKind.DotNet, T("DotNetRuntime")), (PrerequisiteKind.VisualCpp, T("VisualCppRuntime"))],
                    () => item.Kind, value => item.Kind = value));
                panel.Children.Add(Choice("Architecture", [("x86", "x86"), ("x64", "x64"), ("arm64", "ARM64")],
                    () => item.Architecture, value => item.Architecture = value));
                panel.Children.Add(Field("MinimumVersion", () => item.MinimumVersion, value => item.MinimumVersion = NullIfEmpty(value)));
                panel.Children.Add(Choice("RuntimeFamily", [("", T("SelectRuntime")),
                    ("Microsoft.NETCore.App", ".NET"), ("Microsoft.WindowsDesktop.App", ".NET Desktop"), ("Microsoft.AspNetCore.App", "ASP.NET Core")],
                    () => item.RuntimeFamily ?? "", value => item.RuntimeFamily = NullIfEmpty(value)));
                panel.Children.Add(Field("DetectionFile", () => item.DetectionFile, value => item.DetectionFile = NullIfEmpty(value)));
                panel.Children.Add(Check("ElevatePrerequisite", () => item.Elevate, value => item.Elevate = value));
            });

        UIElement ActionsPage() => RecordPage("CustomActions", "CustomActionsDescription", settings.Actions, item => item.Id, item => item.Id,
            () => new InstallerAction { Id = NewId("Action") }, (item, panel) =>
            {
                panel.Children.Add(Field("Identifier", () => item.Id, value => item.Id = value));
                panel.Children.Add(Choice("ActionKind", [(InstallerActionKind.Executable, T("CustomExecutable")),
                    (InstallerActionKind.PowerShell, T("PowerShellScript"))], () => item.Kind, value => item.Kind = value));
                panel.Children.Add(Choice("ActionWhen", [(InstallerActionWhen.Install, T("OnInstall")),
                    (InstallerActionWhen.Uninstall, T("OnUninstall"))], () => item.When, value => item.When = value));
                panel.Children.Add(Field("TargetFile", () => item.File, value => item.File = value));
                panel.Children.Add(Field("Arguments", () => item.Arguments, value => item.Arguments = value));
                panel.Children.Add(Field("MsiCondition", () => item.Condition, value => item.Condition = NullIfEmpty(value)));
                panel.Children.Add(Field("RollbackFile", () => item.RollbackFile, value => item.RollbackFile = NullIfEmpty(value)));
                panel.Children.Add(Field("RollbackArguments", () => item.RollbackArguments, value => item.RollbackArguments = NullIfEmpty(value)));
            });

        UIElement ServicesPage() => RecordPage("Services", "ServicesDescription", settings.Services, item => item.Name,
            item => item.DisplayName ?? item.Name, () => new WindowsService { Name = NewId("Service") }, (item, panel) =>
            {
                panel.Children.Add(Field("ServiceName", () => item.Name, value => item.Name = value));
                panel.Children.Add(Field("DisplayName", () => item.DisplayName, value => item.DisplayName = NullIfEmpty(value)));
                panel.Children.Add(Field("Description", () => item.Description, value => item.Description = NullIfEmpty(value)));
                panel.Children.Add(Field("TargetFile", () => item.File, value => item.File = value));
                panel.Children.Add(Field("Arguments", () => item.Arguments, value => item.Arguments = NullIfEmpty(value)));
                panel.Children.Add(Choice("ServiceAccount", [(ServiceAccount.LocalService, "Local Service"),
                    (ServiceAccount.LocalSystem, "Local System"), (ServiceAccount.NetworkService, "Network Service")],
                    () => item.Account, value => item.Account = value));
                panel.Children.Add(Check("AutomaticService", () => item.Automatic, value => item.Automatic = value));
                panel.Children.Add(Check("StartService", () => item.StartOnInstall, value => item.StartOnInstall = value));
            });

        UIElement AssociationsPage() => RecordPage("Associations", "AssociationsDescription", settings.Associations,
            item => item.Extension, item => item.Extension, () => new FileAssociation(), (item, panel) =>
            {
                panel.Children.Add(Field("FileExtension", () => item.Extension, value => item.Extension = value));
                panel.Children.Add(Field("ProgId", () => item.ProgId, value => item.ProgId = value));
                panel.Children.Add(Field("Description", () => item.Description, value => item.Description = value));
                panel.Children.Add(Field("TargetFile", () => item.File, value => item.File = value));
            });

        UIElement SigningPage()
        {
            var panel = PageContent("Signing", "SigningDescription");
            var signing = settings.Signing;
            panel.Children.Add(Field("CertThumbprint", () => signing.Thumbprint, value => signing.Thumbprint = NullIfEmpty(value)));
            panel.Children.Add(Asset("PfxPath", ".pfx", () => signing.PfxPath, value => signing.PfxPath = value, "production/signing/pfx"));
            panel.Children.Add(Field("PfxPasswordVariable", () => signing.PasswordEnvironmentVariable,
                value => signing.PasswordEnvironmentVariable = NullIfEmpty(value)));
            panel.Children.Add(Field("TimestampUrl", () => signing.TimestampUrl, value => signing.TimestampUrl = NullIfEmpty(value)));
            return Scroll(panel);
        }
    }

    private CheckBox Check(string key, Func<bool> read, Action<bool> assign)
    {
        var control = new CheckBox { Content = T(key), IsChecked = read() };
        AutomationProperties.SetName(control, T(key));
        control.Click += (_, _) => document.Set(read(), control.IsChecked == true, assign);
        return control;
    }
}
