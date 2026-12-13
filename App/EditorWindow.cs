using System.Text.Json;
using Forge.Core;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.Windows.ApplicationModel.Resources;
using Microsoft.Windows.Storage.Pickers;
using Windows.System;

namespace Forge.App;

internal sealed partial class EditorWindow : Window
{
    private static readonly ResourceLoader Resources = new();
    private static readonly string[] Pages = ["Home", "General", "Files", "Shortcuts", "Registry", "Environment", "SetupUi", "Production", "Release"];
    private static readonly string[] Icons = ["\uE80F", "\uE713", "\uE8B7", "\uE8A7", "\uE943", "\uE9D5", "\uE737", "\uE81E", "\uE7B8"];
    private static readonly string RecentFile = Path.Combine(System.Environment.GetFolderPath(
        System.Environment.SpecialFolder.LocalApplicationData), Branding.Name, "recent.json");

    private readonly EditorDocument document = new();
    private readonly Grid shell = new();
    private readonly NavigationView navigation = new() { IsBackButtonVisible = NavigationViewBackButtonVisible.Collapsed,
        IsSettingsVisible = false, PaneDisplayMode = NavigationViewPaneDisplayMode.Left };
    private readonly InfoBar status = new() { IsClosable = true };
    private readonly TextBlock fileLabel = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Dictionary<string, NavigationViewItem> navItems = [];
    private readonly Button saveButton;
    private readonly List<string> recent = LoadRecent();
    private SetupProject Project => document.Project!;
    private string page = "Home";
    private string? target;
    private bool exiting;
    private bool busy;

    internal EditorWindow()
    {
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1110, 760));
        document.StateChanged += UpdateTitle;
        document.HistoryApplied += Render;
        var toolbar = new Grid { Padding = new Thickness(12, 8, 12, 8), ColumnSpacing = 16 };
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition());
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        actions.Children.Add(ButtonFor("New", NewAsync));
        actions.Children.Add(ButtonFor("Open", OpenAsync));
        saveButton = ButtonFor("Save", async () => { await SaveAsync(); });
        actions.Children.Add(saveButton);
        actions.Children.Add(new Button { Content = T("Undo"), Command = document.UndoCommand });
        actions.Children.Add(new Button { Content = T("Redo"), Command = document.RedoCommand });
        toolbar.Children.Add(actions);
        Grid.SetColumn(fileLabel, 1);
        toolbar.Children.Add(fileLabel);
        shell.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        shell.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        shell.RowDefinitions.Add(new RowDefinition());
        shell.Children.Add(toolbar);
        Grid.SetRow(status, 1);
        shell.Children.Add(status);
        Grid.SetRow(navigation, 2);
        shell.Children.Add(navigation);
        AutomationProperties.SetName(navigation, T("ProjectNavigation"));
        foreach (var (name, index) in Pages.Select((name, index) => (name, index)))
        {
            var item = new NavigationViewItem { Tag = name, Content = T(name), Icon = new FontIcon { Glyph = Icons[index] } };
            navItems.Add(name, item);
            navigation.MenuItems.Add(item);
        }
        navigation.SelectionChanged += (_, args) =>
        {
            if (args.SelectedItem is NavigationViewItem { Tag: string selected } && selected != page)
            {
                page = selected;
                target = null;
                Render();
            }
        };
        navigation.SelectedItem = navItems["Home"];

        Shortcut(VirtualKey.N, async () => await NewAsync());
        Shortcut(VirtualKey.O, async () => await OpenAsync());
        Shortcut(VirtualKey.S, async () => { await SaveAsync(); });
        Shortcut(VirtualKey.Z, () => { document.UndoCommand.Execute(null); return Task.CompletedTask; });
        Shortcut(VirtualKey.Y, () => { document.RedoCommand.Execute(null); return Task.CompletedTask; });

        Content = shell;
        AppWindow.Closing += (_, args) =>
        {
            if (busy)
            {
                args.Cancel = true;
                return;
            }
            if (exiting || !document.IsDirty)
                return;
            args.Cancel = true;
            DispatcherQueue.TryEnqueue(async () =>
            {
                if (await ConfirmDiscardAsync())
                {
                    exiting = true;
                    Close();
                }
            });
        };
        UpdateTitle();
        Render();
    }

    private static string T(string key) => Resources.GetString(key);

    private void Shortcut(VirtualKey key, Func<Task> command)
    {
        var accelerator = new KeyboardAccelerator { Modifiers = VirtualKeyModifiers.Control, Key = key };
        accelerator.Invoked += async (_, e) =>
        {
            e.Handled = true;
            await GuardAsync(command);
        };
        shell.KeyboardAccelerators.Add(accelerator);
    }

    private void UpdateTitle()
    {
        string filename = document.Project is null ? "" : document.FilePath is { } path ? Path.GetFileName(path) : T("Untitled");
        fileLabel.Text = filename + (document.IsDirty ? " *" : "");
        Title = filename.Length == 0 ? Branding.Name : $"{fileLabel.Text} · {Branding.Name}";
        saveButton.IsEnabled = document.Project is not null;
        foreach (var item in navItems.Where(item => item.Key != "Home"))
            item.Value.IsEnabled = document.Project is not null;
    }

    private void Navigate(string destination, string? location = null)
    {
        page = destination;
        target = location;
        navigation.SelectedItem = navItems[destination];
        Render();
    }

    private void Render()
    {
        navigation.Content = page switch
        {
            "General" => GeneralPage(),
            "Files" => FilesPage(),
            "Shortcuts" => ShortcutsPage(),
            "Registry" => RegistryPage(),
            "Environment" => EnvironmentPage(),
            "SetupUi" => SetupUiPage(),
            "Production" => ProductionPage(),
            "Release" => ReleasePage(),
            _ => HomePage()
        };
    }

    private UIElement HomePage()
    {
        var panel = PageContent("Home", "HomeDescription");
        var commands = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        commands.Children.Add(ButtonFor("NewProject", NewAsync));
        commands.Children.Add(ButtonFor("OpenProject", OpenAsync));
        panel.Children.Add(commands);
        panel.Children.Add(Heading(T("RecentProjects"), 18));
        if (recent.Count == 0)
            panel.Children.Add(Paragraph(T("NoRecentProjects")));
        foreach (string path in recent)
        {
            var entry = new Button { Content = new StackPanel { Spacing = 3, Children =
                { Heading(Path.GetFileNameWithoutExtension(path), 16), Paragraph(path) } } };
            AutomationProperties.SetName(entry, path);
            entry.Click += async (_, _) => await GuardAsync(() => LoadAsync(path));
            panel.Children.Add(entry);
        }
        return Scroll(panel);
    }

    private async Task NewAsync()
    {
        if (!await ConfirmDiscardAsync())
            return;
        document.Open(new SetupProject { Features = [new Feature()] }, null);
        status.IsOpen = false;
        Navigate("General");
    }

    private async Task OpenAsync()
    {
        var picker = new FileOpenPicker(AppWindow.Id);
        picker.FileTypeFilter.Add(".sfproj");
        var file = await picker.PickSingleFileAsync();
        if (file is not null)
            await LoadAsync(file.Path);
    }

    private async Task LoadAsync(string path)
    {
        if (!await ConfirmDiscardAsync())
            return;
        var project = await Task.Run(() => ProjectFile.Load(path));
        document.Open(project, path);
        Remember(path);
        status.IsOpen = false;
        Navigate("General");
    }

    private async Task<bool> SaveAsync()
    {
        if (document.Project is null)
            return false;
        string? path = document.FilePath;
        if (path is null)
        {
            var picker = new FileSavePicker(AppWindow.Id) { SuggestedFileName = T("Untitled") };
            picker.FileTypeChoices.Add(T("ProjectFile"), [".sfproj"]);
            path = (await picker.PickSaveFileAsync())?.Path;
            if (path is null)
                return false;
        }
        bool previousBusy = busy;
        busy = true;
        try { await document.SaveAsync(path); }
        finally { busy = previousBusy; }
        Remember(path);
        return true;
    }

    private async Task<bool> ConfirmDiscardAsync()
    {
        if (!document.IsDirty)
            return true;
        var dialog = new ContentDialog
        {
            XamlRoot = shell.XamlRoot, Title = T("UnsavedChanges"), Content = T("SavePrompt"),
            PrimaryButtonText = T("Save"), SecondaryButtonText = T("Discard"), CloseButtonText = T("Cancel"),
            DefaultButton = ContentDialogButton.Primary
        };
        try
        {
            var result = await dialog.ShowAsync();
            return result == ContentDialogResult.Secondary || (result == ContentDialogResult.Primary && await SaveAsync() && !document.IsDirty);
        }
        catch (Exception ex) when (IsFileError(ex))
        {
            ReportError(ex);
            return false;
        }
    }

    private void Remember(string path)
    {
        recent.RemoveAll(item => string.Equals(item, path, StringComparison.OrdinalIgnoreCase));
        recent.Insert(0, path);
        if (recent.Count > 10)
            recent.RemoveAt(recent.Count - 1);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(RecentFile)!);
            File.WriteAllText(RecentFile, JsonSerializer.Serialize(recent));
        }
        catch (Exception ex) when (IsFileError(ex)) { }
    }

    private static List<string> LoadRecent()
    {
        try
        {
            return File.Exists(RecentFile) ? JsonSerializer.Deserialize<List<string>>(File.ReadAllText(RecentFile)) ?? [] : [];
        }
        catch (Exception ex) when (IsFileError(ex)) { return []; }
    }

    private Button ButtonFor(string key, Func<Task> run)
    {
        var button = new Button { Content = T(key) };
        AutomationProperties.SetName(button, T(key));
        button.Click += async (_, _) => await GuardAsync(run);
        return button;
    }

    private Button ButtonFor(string key, Action run) => ButtonFor(key, () => { run(); return Task.CompletedTask; });

    private async Task GuardAsync(Func<Task> run)
    {
        if (busy)
            return;
        try
        {
            await run();
        }
        catch (Exception ex) when (IsFileError(ex))
        {
            ReportError(ex);
        }
    }

    private void ReportError(Exception ex)
    {
        status.Title = T("OperationFailed");
        status.Message = ex.Message;
        status.Severity = InfoBarSeverity.Error;
        status.IsOpen = true;
    }

    private static bool IsFileError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException;

    private static StackPanel PageContent(string title, string? description = null)
    {
        var panel = new StackPanel { Padding = new Thickness(28, 22, 28, 26), Spacing = 14,
            HorizontalAlignment = HorizontalAlignment.Stretch, MaxWidth = 1050 };
        panel.Children.Add(Heading(T(title), 28));
        if (description is not null)
            panel.Children.Add(Paragraph(T(description)));
        return panel;
    }

    private static ScrollViewer Scroll(UIElement content) => new() { Content = content };

    private static TextBlock Heading(string text, double size) => new() { Text = text, FontSize = size,
        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };

    private static TextBlock Paragraph(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };

    private TextBox Field(string key, Func<string?> read, Action<string> assign, string? hint = null, bool multiline = false)
    {
        var box = new TextBox { Header = T(key), Text = read() ?? "", PlaceholderText = hint is null ? "" : T(hint),
            AcceptsReturn = multiline, TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap };
        AutomationProperties.SetName(box, T(key));
        object group = new();
        box.LostFocus += (_, _) => group = new object();
        box.TextChanged += (_, _) => document.Set(read() ?? "", box.Text, assign, group);
        return box;
    }

    private ComboBox Choice<TValue>(string key, IReadOnlyList<(TValue Value, string Label)> choices,
        Func<TValue> read, Action<TValue> assign)
    {
        var menu = new ComboBox { Header = T(key), MinWidth = 225 };
        AutomationProperties.SetName(menu, T(key));
        foreach (var choice in choices)
            menu.Items.Add(new ComboBoxItem { Content = choice.Label });
        menu.SelectedIndex = choices.Select(choice => choice.Value).ToList().IndexOf(read());
        menu.SelectionChanged += (_, _) =>
        {
            if (menu.SelectedIndex >= 0)
                document.Set(read(), choices[menu.SelectedIndex].Value, assign);
        };
        return menu;
    }

    private void FocusTarget(FrameworkElement element, string location)
    {
        if (!string.Equals(target, location, StringComparison.OrdinalIgnoreCase))
            return;
        element.Loaded += (_, _) => element.Focus(FocusState.Programmatic);
    }

    private async Task<string?> PickAssetAsync(string extension)
    {
        var picker = new FileOpenPicker(AppWindow.Id);
        picker.FileTypeFilter.Add(extension);
        return (await picker.PickSingleFileAsync())?.Path;
    }

    private string PortablePath(string file)
    {
        if (document.FilePath is null)
            return file;
        string relative = Path.GetRelativePath(document.Folder, file);
        return Path.IsPathFullyQualified(relative) || relative.Split('\\')[0] == ".." ? file : relative;
    }

    private UIElement Asset(string key, string extension, Func<string?> read, Action<string?> assign, string location)
    {
        var field = Field(key, read, value => assign(NullIfEmpty(value)));
        FocusTarget(field, location);
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(field);
        var browse = ButtonFor("Browse", async () =>
        {
            string? path = await PickAssetAsync(extension);
            if (path is not null)
                field.Text = PortablePath(path);
        });
        browse.VerticalAlignment = VerticalAlignment.Bottom;
        Grid.SetColumn(browse, 1);
        row.Children.Add(browse);
        return row;
    }

    private static string? NullIfEmpty(string value) => value.Length == 0 ? null : value;
}
