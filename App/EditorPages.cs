using System.Collections.ObjectModel;
using Forge.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Forge.App;

internal sealed partial class EditorWindow
{
    private readonly ObservableCollection<string> buildLog = [];
    private readonly ObservableCollection<IssueRow> buildIssues = [];

    private sealed record IssueRow(BuildIssue Issue)
    {
        public override string ToString() => string.Format(T("IssueLine"), T(Issue.Severity.ToString()), Issue.Message);
    }

    private UIElement GeneralPage()
    {
        var product = Project.Product;
        var panel = PageContent("General", "GeneralDescription");
        Add("ProductName", "name", () => product.Name, value => product.Name = value);
        Add("Manufacturer", "manufacturer", () => product.Manufacturer, value => product.Manufacturer = value);
        Add("ProductVersion", "version", () => product.Version, value => product.Version = value);
        Add("InstallDirectory", "installDirectory", () => product.InstallDirectory, value => product.InstallDirectory = value);
        var scope = Choice("InstallScope", [(InstallScope.PerUser, T("PerUser")), (InstallScope.PerMachine, T("PerMachine"))],
            () => product.Scope, value => product.Scope = value);
        FocusTarget(scope, "general/scope");
        panel.Children.Add(scope);
        panel.Children.Add(Asset("ProductIcon", ".ico", () => product.Icon, value => product.Icon = value, "general/icon"));
        panel.Children.Add(Heading(T("ProductIdentity"), 18));
        Add("ProductCode", "productCode", () => product.ProductCode.ToString("B"),
            value => product.ProductCode = Guid.TryParse(value, out var guid) ? guid : Guid.Empty);
        Add("UpgradeCode", "upgradeCode", () => product.UpgradeCode.ToString("B"),
            value => product.UpgradeCode = Guid.TryParse(value, out var guid) ? guid : Guid.Empty);
        return Scroll(panel);

        void Add(string key, string property, Func<string> read, Action<string> write)
        {
            var field = Field(key, read, write);
            FocusTarget(field, "general/" + property);
            panel.Children.Add(field);
        }
    }

    private UIElement ShortcutsPage() => RecordPage("Shortcuts", "ShortcutDescription", Project.Shortcuts,
        item => item.Id, item => item.Name, () => new Shortcut
        {
            Id = NewId("Shortcut"), Name = T("NewShortcut"), File = AllFiles().FirstOrDefault()?.Id ?? ""
        }, (item, panel) =>
        {
            panel.Children.Add(Field("Identifier", () => item.Id, value => item.Id = value));
            panel.Children.Add(Field("Name", () => item.Name, value => item.Name = value));
            panel.Children.Add(Choice("ShortcutLocation", [(ShortcutLocation.StartMenu, T("StartMenu")), (ShortcutLocation.Desktop, T("Desktop"))],
                () => item.Location, value => item.Location = value));
            panel.Children.Add(Field("TargetFile", () => item.File, value => item.File = value));
            panel.Children.Add(Field("Arguments", () => item.Arguments, value => item.Arguments = NullIfEmpty(value)));
            panel.Children.Add(Field("Description", () => item.Description, value => item.Description = NullIfEmpty(value)));
        });

    private UIElement RegistryPage() => RecordPage("Registry", "RegistryDescription", Project.Registry,
        item => item.Id, item => item.Name ?? item.Key, () => new RegistryEntry
        {
            Id = NewId("Registry"), Component = AllComponents().FirstOrDefault()?.Id ?? "", Key = "Software\\" + Project.Product.Name
        }, (item, panel) =>
        {
            panel.Children.Add(Field("Identifier", () => item.Id, value => item.Id = value));
            AddComponentChoice(panel, () => item.Component, value => item.Component = value);
            panel.Children.Add(Choice("RegistryHive", [(RegistryRoot.ClassesRoot, "HKEY_CLASSES_ROOT"),
                (RegistryRoot.CurrentUser, "HKEY_CURRENT_USER"), (RegistryRoot.LocalMachine, "HKEY_LOCAL_MACHINE"), (RegistryRoot.Users, "HKEY_USERS")],
                () => item.Root, value => item.Root = value));
            panel.Children.Add(Field("RegistryKey", () => item.Key, value => item.Key = value));
            panel.Children.Add(Field("Name", () => item.Name, value => item.Name = NullIfEmpty(value)));
            panel.Children.Add(Field("Value", () => item.Value, value => item.Value = value));
        });

    private UIElement EnvironmentPage() => RecordPage("Environment", "EnvironmentDescription", Project.Environment,
        item => item.Id, item => item.Name, () => new EnvironmentEntry
        {
            Id = NewId("Environment"), Component = AllComponents().FirstOrDefault()?.Id ?? "", Name = "APP_HOME", Value = "[INSTALLDIR]"
        }, (item, panel) =>
        {
            panel.Children.Add(Field("Identifier", () => item.Id, value => item.Id = value));
            AddComponentChoice(panel, () => item.Component, value => item.Component = value);
            panel.Children.Add(Field("Name", () => item.Name, value => item.Name = value));
            panel.Children.Add(Field("Value", () => item.Value, value => item.Value = value));
        });

    private void AddComponentChoice(Panel panel, Func<string> read, Action<string> assign)
    {
        var choices = AllComponents().Select(component => (component.Id, component.Id)).ToList();
        if (!choices.Any(choice => choice.Item1 == read()))
            choices.Insert(0, (read(), read()));
        panel.Children.Add(Choice("Component", choices, read, assign));
    }

    private UIElement RecordPage<TEntry>(string key, string description, List<TEntry> entries, Func<TEntry, string> id,
        Func<TEntry, string> label, Func<TEntry> create, Action<TEntry, StackPanel> edit) where TEntry : class
    {
        var header = PageContent(key, description);
        var frame = SplitView(header, out var left, out var right);
        var list = new ListView { SelectionMode = ListViewSelectionMode.Single };
        AutomationProperties.SetName(list, T(key));
        left.Children.Add(list);

        void Load(TEntry? selection)
        {
            list.Items.Clear();
            foreach (var item in entries)
            {
                var row = new ListViewItem { Tag = item, Content = string.IsNullOrWhiteSpace(label(item)) ? id(item) : label(item) };
                list.Items.Add(row);
                if (ReferenceEquals(item, selection))
                    list.SelectedItem = row;
            }
        }

        list.SelectionChanged += (_, _) =>
        {
            right.Children.Clear();
            if (list.SelectedItem is ListViewItem { Tag: TEntry selected })
            {
                edit(selected, right);
                right.Children.Add(ButtonFor("Remove", () =>
                {
                    int index = entries.FindIndex(row => ReferenceEquals(row, selected));
                    if (index >= 0)
                    {
                        document.Apply(() => entries.RemoveAt(index), () => entries.Insert(index, selected));
                        Load(entries.ElementAtOrDefault(Math.Min(index, entries.Count - 1)));
                    }
                }));
            }
            else
                right.Children.Add(Paragraph(T("SelectEntry")));
        };
        header.Children.Add(ButtonFor("AddEntry", () =>
        {
            TEntry item = create();
            document.Apply(() => entries.Add(item), () => entries.RemoveAt(entries.Count - 1));
            Load(item);
        }));
        string? selectedId = target?.Split('/').ElementAtOrDefault(target.StartsWith("production/", StringComparison.OrdinalIgnoreCase) ? 2 : 1);
        Load(entries.FirstOrDefault(entry => string.Equals(id(entry), selectedId, StringComparison.OrdinalIgnoreCase)) ?? entries.FirstOrDefault());
        if (entries.Count == 0)
            right.Children.Add(Paragraph(T("SelectEntry")));
        return frame;
    }

    private UIElement SetupUiPage()
    {
        var ui = Project.SetupUi;
        var header = PageContent("SetupUi", "SetupUiDescription");
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        root.Children.Add(header);

        var tabs = new TabView { IsAddTabButtonVisible = false, Margin = new Thickness(28, 0, 28, 12) };
        Grid.SetRow(tabs, 1);
        root.Children.Add(tabs);
        var sequence = new StackPanel { Padding = new Thickness(0, 14, 14, 14), Spacing = 12 };
        var menu = Choice("DialogSequence", [(DialogSequence.System, T("SystemSequence")), (DialogSequence.Guided, T("GuidedSequence")), (DialogSequence.WinUi, T("WinUiSequence"))],
            () => ui.Sequence, value => ui.Sequence = value);
        FocusTarget(menu, "setupUi/sequence");
        sequence.Children.Add(menu);
        var language = Choice("InstallerLanguage", [("en-US", T("English")), ("es-ES", T("Spanish"))],
            () => ui.Language, value => ui.Language = value);
        FocusTarget(language, "setupUi/language");
        sequence.Children.Add(language);
        sequence.Children.Add(Asset("LicenseFile", ".rtf", () => ui.LicenseFile, value => ui.LicenseFile = value, "setupUi/licenseFile"));
        var appearance = new StackPanel { Padding = new Thickness(0, 14, 14, 14), Spacing = 12 };
        appearance.Children.Add(Asset("BannerImage", ".bmp", () => ui.BannerImage, value => ui.BannerImage = value, "setupUi/bannerImage"));
        appearance.Children.Add(Asset("DialogImage", ".bmp", () => ui.DialogImage, value => ui.DialogImage = value, "setupUi/dialogImage"));
        AddCopy("WelcomeText", "welcomeText", () => ui.WelcomeText, value => ui.WelcomeText = value);
        AddCopy("LicenseText", "licenseText", () => ui.LicenseText, value => ui.LicenseText = value);
        AddCopy("FolderText", "folderText", () => ui.FolderText, value => ui.FolderText = value);
        AddCopy("ReadyText", "readyText", () => ui.ReadyText, value => ui.ReadyText = value);
        AddCopy("ProgressText", "progressText", () => ui.ProgressText, value => ui.ProgressText = value);
        AddCopy("FinishText", "finishText", () => ui.FinishText, value => ui.FinishText = value);
        tabs.TabItems.Add(new TabViewItem { Header = T("Sequence"), IsClosable = false, Content = Scroll(sequence) });
        tabs.TabItems.Add(new TabViewItem { Header = T("Appearance"), IsClosable = false, Content = Scroll(appearance) });
        tabs.SelectedIndex = target is null or "setupUi/sequence" or "setupUi/language" or "setupUi/licenseFile" ? 0 : 1;
        return root;

        void AddCopy(string key, string property, Func<string?> read, Action<string?> write)
        {
            var field = Field(key, read, value => write(NullIfEmpty(value)), hint: "DefaultText", multiline: true);
            FocusTarget(field, "setupUi/" + property);
            appearance.Children.Add(field);
        }
    }

    private UIElement ReleasePage()
    {
        var header = PageContent("Release", "ReleaseDescription");
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var config = new ComboBox { Header = T("BuildConfiguration"), SelectedIndex = 0 };
        config.Items.Add(T("ReleaseConfiguration"));
        config.Items.Add(T("DebugConfiguration"));
        config.SelectedIndex = 0;
        var build = ButtonFor("Build", () => BuildAsync(config.SelectedIndex == 1 ? "Debug" : "Release", true));
        var validate = ButtonFor("Validate", () => BuildAsync("Release", false));
        build.VerticalAlignment = VerticalAlignment.Bottom;
        validate.VerticalAlignment = VerticalAlignment.Bottom;
        bar.Children.Add(config);
        bar.Children.Add(build);
        bar.Children.Add(validate);
        header.Children.Add(bar);

        var frame = SplitView(header, out var left, out var right);
        left.Children.Add(Heading(T("Validation"), 18));
        var issueList = new ListView { ItemsSource = buildIssues, IsItemClickEnabled = true, SelectionMode = ListViewSelectionMode.None };
        AutomationProperties.SetName(issueList, T("Validation"));
        issueList.ItemClick += (_, args) =>
        {
            if (args.ClickedItem is IssueRow { Issue: var issue })
            {
                string section = issue.Location.Split('/')[0];
                string pageName = char.ToUpperInvariant(section[0]) + section[1..];
                if (navItems.ContainsKey(pageName))
                    Navigate(pageName, issue.Location);
            }
        };
        left.Children.Add(issueList);

        right.Children.Add(Heading(T("BuildLog"), 18));
        var log = new ListView { ItemsSource = buildLog, SelectionMode = ListViewSelectionMode.None };
        AutomationProperties.SetName(log, T("BuildLog"));
        right.Children.Add(log);
        return frame;
    }

    private async Task BuildAsync(string config, bool runBuild)
    {
        if (runBuild && document.FilePath is null && !await SaveAsync())
            return;

        string folder = document.Folder;
        string stem = Path.GetFileNameWithoutExtension(document.FilePath) ?? "package";
        string output = Path.Combine(folder, "artifacts", config, stem + ".msi");
        string snapshot = ProjectFile.Serialize(Project);
        busy = true;
        buildLog.Clear();
        buildIssues.Clear();
        status.IsOpen = false;
        try
        {
            var project = await Task.Run(() => ProjectFile.Parse(snapshot));
            var issues = await Task.Run(() => ProjectValidator.Validate(project, folder));
            foreach (var issue in issues)
                buildIssues.Add(new IssueRow(issue));

            if (issues.All(issue => issue.Severity != IssueSeverity.Error))
            {
                if (runBuild)
                {
                    var logger = new Progress<string>(buildLog.Add);
                    await Task.Run(() => InstallerBuild.Build(project, folder, output, logger));
                }
                else
                    buildLog.Add(T("ValidationPassed"));
            }
            else
                buildLog.Add(T("ValidationFailed"));
        }
        catch (BuildValidationException ex)
        {
            buildIssues.Clear();
            foreach (var issue in ex.Issues)
                buildIssues.Add(new IssueRow(issue));
            buildLog.Add(T("ValidationFailed"));
        }
        catch (Exception ex) when (IsFileError(ex))
        {
            buildLog.Add(ex.Message);
            ReportError(ex);
        }
        finally
        {
            busy = false;
        }
    }

    private static Grid SplitView(StackPanel header, out StackPanel left, out StackPanel right)
    {
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        root.Children.Add(header);
        var panes = new Grid { Margin = new Thickness(28, 0, 28, 16), ColumnSpacing = 18 };
        panes.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        panes.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        left = new StackPanel { Spacing = 8 };
        right = new StackPanel { Spacing = 12, Padding = new Thickness(0, 0, 10, 12) };
        var leftScroll = Scroll(left);
        var rightScroll = Scroll(right);
        panes.Children.Add(leftScroll);
        Grid.SetColumn(rightScroll, 1);
        panes.Children.Add(rightScroll);
        Grid.SetRow(panes, 1);
        root.Children.Add(panes);
        return root;
    }

    private IEnumerable<Forge.Core.Component> AllComponents() => Project.Features.SelectMany(feature => feature.Components);
    private IEnumerable<PayloadFile> AllFiles() => AllComponents().SelectMany(component => component.Files);
    private static string NewId(string prefix) => $"{prefix}_{Guid.NewGuid():N}";
}
