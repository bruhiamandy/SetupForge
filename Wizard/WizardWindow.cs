using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Windowing;
using Windows.UI;
using Windows.UI.ViewManagement;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage;

namespace Forge.Wizard;

internal sealed class WizardWindow : Window
{
    private enum Page { Welcome, License, Folder, Review, Progress, Finish, Maintenance, ConfirmRemove }

    private readonly WizardData data;
    private readonly BinaryReader incoming;
    private readonly BinaryWriter outgoing;
    private readonly Grid root = new();
    private readonly TitleBar titleBar = new() { Height = 48 };
    private readonly Border header = new() { BorderThickness = new Thickness(0, 0, 0, 1) };
    private readonly Grid artworkArea = new();
    private readonly ScrollViewer scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly Border footer = new() { Height = 64, Padding = new Thickness(24, 10, 24, 10), BorderThickness = new Thickness(0, 1, 0, 0) };
    private readonly StackPanel body = new() { Padding = new Thickness(30, 25, 30, 20), Spacing = 13 };
    private readonly Button back = new();
    private readonly Button next = new();
    private readonly Button remove = new();
    private readonly Button cancel = new();
    private readonly Image image = new() { Height = 82, Margin = new Thickness(30, 16, 30, 0), Visibility = Visibility.Collapsed };
    private readonly bool hasLicense;
    private readonly string folderHint;
    private SolidColorBrush? ink;
    private Page page;
    private string folder;
    private bool desktop;
    private bool startMenu;
    private bool accepted;
    private bool licenseLoaded;
    private bool cancellationSent;
    private byte operation = WizardContract.Install;
    private int result;
    private string failure = "";

    internal WizardWindow(WizardData data, BinaryReader incoming, BinaryWriter outgoing)
    {
        this.data = data;
        this.incoming = incoming;
        this.outgoing = outgoing;
        hasLicense = File.Exists(Asset(WizardContract.License));
        bool installed = incoming.ReadBoolean();
        folder = incoming.ReadString();
        folderHint = incoming.ReadString();
        desktop = incoming.ReadBoolean();
        startMenu = incoming.ReadBoolean();
        if (folder.Length == 0)
        {
            var special = data.PerUser ? Environment.SpecialFolder.LocalApplicationData : Environment.SpecialFolder.ProgramFiles;
            folder = Path.Combine(Environment.GetFolderPath(special), data.InstallFolder);
        }

        Title = T("windowTitle");
        titleBar.Title = Title;
        titleBar.IconSource = new FontIconSource { Glyph = "\uE7B8" };
        ExtendsContentIntoTitleBar = true;
        AppWindow.Resize(new Windows.Graphics.SizeInt32(650, 540));
        AppWindow.Closing += (_, e) =>
        {
            if (page == Page.Progress)
                e.Cancel = true;
            else if (page != Page.Finish)
                CancelInstallation();
        };

        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        header.Child = titleBar;
        root.Children.Add(header);
        artworkArea.Children.Add(image);
        Grid.SetRow(artworkArea, 1);
        root.Children.Add(artworkArea);
        scroll.Content = body;
        Grid.SetRow(scroll, 2);
        root.Children.Add(scroll);
        var commands = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        commands.Children.Add(back);
        commands.Children.Add(next);
        commands.Children.Add(remove);
        commands.Children.Add(cancel);
        footer.Child = commands;
        Grid.SetRow(footer, 3);
        root.Children.Add(footer);
        next.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        back.Click += (_, _) => Render(page switch
        {
            Page.ConfirmRemove => Page.Maintenance,
            Page.Folder when !hasLicense => Page.Welcome,
            _ => page - 1
        });
        next.Click += (_, _) => Advance();
        remove.Click += (_, _) => Render(Page.ConfirmRemove);
        cancel.Click += (_, _) =>
        {
            CancelInstallation();
            Close();
        };
        Content = root;
        SetTitleBar(titleBar);
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        root.Loaded += (_, _) => ApplyTheme();
        root.ActualThemeChanged += (_, _) => ApplyTheme();
        ApplyTheme();
        Render(installed ? Page.Maintenance : Page.Welcome);
    }

    private string T(string key) => data.Copy[key].Replace("[ProductName]", data.Product, StringComparison.Ordinal);
    private static string Asset(string name) => Path.Combine(Path.GetDirectoryName(Environment.ProcessPath!)!, name);

    private void Render(Page destination)
    {
        page = destination;
        body.Children.Clear();
        back.Visibility = page is Page.License or Page.Folder or Page.Review or Page.ConfirmRemove ? Visibility.Visible : Visibility.Collapsed;
        next.Visibility = page == Page.Progress ? Visibility.Collapsed : Visibility.Visible;
        remove.Visibility = page == Page.Maintenance ? Visibility.Visible : Visibility.Collapsed;
        cancel.Visibility = page is Page.Progress or Page.Finish ? Visibility.Collapsed : Visibility.Visible;
        next.IsEnabled = page != Page.License || (accepted && licenseLoaded);
        back.Content = T("back").Replace("&", "");
        cancel.Content = T("cancel");
        remove.Content = T("remove");
        next.Content = T(page switch
        {
            Page.Review => "install", Page.Finish => "close", Page.Maintenance => "repair",
            Page.ConfirmRemove => "remove", _ => "next"
        }).Replace("&", "");

        var (heading, description) = page switch
        {
            Page.Welcome => ("welcome", "welcomeBody"),
            Page.License => ("license", "licenseBody"),
            Page.Folder => ("folder", "folderBody"),
            Page.Review => ("ready", "readyBody"),
            Page.Maintenance => ("maintenance", "maintenanceBody"),
            Page.ConfirmRemove => ("confirmRemove", "confirmRemoveBody"),
            Page.Progress when operation == WizardContract.Repair => ("repairing", "repairingBody"),
            Page.Progress when operation == WizardContract.Remove => ("removing", "removingBody"),
            Page.Progress => ("progress", "progressBody"),
            _ when (result is 0 or 3010 or 1641) && operation == WizardContract.Repair => ("repairCompleteTitle", "repairComplete"),
            _ when (result is 0 or 3010 or 1641) && operation == WizardContract.Remove => ("removeCompleteTitle", "removeComplete"),
            _ when result is 0 or 3010 or 1641 => ("finish", "finishBody"),
            _ => ("failed", "failedBody")
        };
        body.Children.Add(Text(T(heading), 27));
        body.Children.Add(Text(T(description)));
        switch (page)
        {
            case Page.Welcome:
                body.Children.Add(Text($"{data.Publisher} · {data.Version}"));
                break;
            case Page.License:
                var agreement = new RichEditBox { IsReadOnly = true, Height = 155 };
                AutomationProperties.SetName(agreement, T("license"));
                body.Children.Add(agreement);
                _ = LoadLicenseAsync(agreement);
                AddCheck(T("accept").Replace("&", ""), accepted, value =>
                {
                    accepted = value;
                    next.IsEnabled = value && licenseLoaded;
                });
                break;
            case Page.Folder:
                var path = new TextBox { Header = T("folder"), Text = folder };
                AutomationProperties.SetName(path, T("folder"));
                path.TextChanged += (_, _) =>
                {
                    folder = path.Text;
                    next.IsEnabled = TryNormalizeFolder(out _);
                };
                body.Children.Add(path);
                if (folderHint.Length != 0)
                    body.Children.Add(Text(string.Format(T("previousFolderHint"), folderHint)));
                next.IsEnabled = TryNormalizeFolder(out _);
                if (data.HasDesktopShortcut)
                    AddCheck(T("desktopShortcut"), desktop, value => desktop = value);
                if (data.HasStartMenuShortcut)
                    AddCheck(T("startMenuShortcut"), startMenu, value => startMenu = value);
                break;
            case Page.Review:
                body.Children.Add(Text(folder));
                if (data.HasDesktopShortcut && desktop)
                    body.Children.Add(Text(T("desktopShortcut")));
                if (data.HasStartMenuShortcut && startMenu)
                    body.Children.Add(Text(T("startMenuShortcut")));
                break;
            case Page.Progress:
                body.Children.Add(new ProgressBar { IsIndeterminate = true, Margin = new Thickness(0, 10, 0, 0) });
                break;
            case Page.Finish:
                if (result is 3010 or 1641)
                    body.Children.Add(Text(T("restart")));
                else if (result != 0)
                    body.Children.Add(Text(failure.Length == 0 ? string.Format(T("installerFailed"), result) : failure));
                break;
        }
        _ = LoadImageAsync(page is Page.Welcome or Page.Finish ? WizardContract.Artwork : WizardContract.Banner);
    }

    private void Advance()
    {
        switch (page)
        {
            case Page.Welcome:
                Render(hasLicense ? Page.License : Page.Folder);
                break;
            case Page.License:
                if (accepted && licenseLoaded)
                    Render(Page.Folder);
                break;
            case Page.Folder:
                if (TryNormalizeFolder(out string path))
                {
                    folder = path;
                    Render(Page.Review);
                }
                break;
            case Page.Review:
                Begin(WizardContract.Install);
                break;
            case Page.Maintenance:
                Begin(WizardContract.Repair);
                break;
            case Page.ConfirmRemove:
                Begin(WizardContract.Remove);
                break;
            case Page.Finish:
                Close();
                break;
        }
    }

    private void Begin(byte choice)
    {
        operation = choice;
        try
        {
            outgoing.Write(choice);
            if (choice == WizardContract.Install)
            {
                outgoing.Write(folder);
                outgoing.Write(desktop);
                outgoing.Write(startMenu);
            }
            outgoing.Flush();
            Render(Page.Progress);
            _ = WaitForResultAsync();
        }
        catch (IOException ex)
        {
            result = 1603;
            failure = ex.Message;
            Render(Page.Finish);
        }
    }

    private async Task WaitForResultAsync()
    {
        try
        {
            (result, failure) = await Task.Run(() =>
            {
                byte received = incoming.ReadByte();
                if (received != WizardContract.Complete)
                    throw new InvalidDataException("Unexpected installer response.");
                return (incoming.ReadInt32(), incoming.ReadString());
            });
        }
        catch (IOException)
        {
            result = 1603;
            failure = T("failedBody");
        }
        Render(Page.Finish);
    }

    private void CancelInstallation()
    {
        if (cancellationSent)
            return;
        cancellationSent = true;
        try
        {
            outgoing.Write(WizardContract.Cancel);
            outgoing.Flush();
        }
        catch (IOException) { }
    }

    private bool TryNormalizeFolder(out string path)
    {
        path = "";
        string input = folder.Trim();
        if (input.Length > 240 || input.Length == 0 || input.StartsWith(@"\\", StringComparison.Ordinal)
            || !Path.IsPathFullyQualified(input) || input.IndexOfAny(['<', '>', '|', '"', '*', '?']) >= 0
            || input[2..].Contains(':'))
            return false;
        try
        {
            path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(input));
            return path.Length > 3 && path.Length <= 240;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            return false;
        }
    }

    private void AddCheck(string label, bool value, Action<bool> set)
    {
        var check = new CheckBox { Content = label, IsChecked = value };
        AutomationProperties.SetName(check, label);
        check.Click += (_, _) => set(check.IsChecked == true);
        body.Children.Add(check);
    }

    private async Task LoadLicenseAsync(RichEditBox agreement)
    {
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(Asset(WizardContract.License));
            using var stream = await file.OpenAsync(FileAccessMode.Read);
            agreement.Document.LoadFromStream(TextSetOptions.FormatRtf, stream);
            licenseLoaded = true;
            if (page == Page.License)
                next.IsEnabled = accepted;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            agreement.Document.SetText(TextSetOptions.None, T("licenseUnavailable"));
            next.IsEnabled = false;
        }
    }

    private async Task LoadImageAsync(string name)
    {
        Page displayed = page;
        string path = Asset(name);
        if (!File.Exists(path) && name == WizardContract.Artwork)
            path = Asset(WizardContract.Banner);
        image.Visibility = Visibility.Collapsed;
        if (!File.Exists(path))
            return;

        try
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            using var stream = await file.OpenAsync(FileAccessMode.Read);
            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(stream);
            if (displayed == page)
            {
                image.Source = bitmap;
                image.Visibility = Visibility.Visible;
            }
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException) { }
    }

    private void ApplyTheme()
    {
        bool dark = root.ActualTheme == ElementTheme.Dark;
        bool highContrast = new AccessibilitySettings().HighContrast;
        var settings = new UISettings();
        Color background = highContrast ? settings.GetColorValue(UIColorType.Background) : ColorOf(dark ? 0x293340 : 0xF5F7FA);
        Color chrome = highContrast ? background : ColorOf(dark ? 0x232C38 : 0xEAF0F6);
        Color foreground = highContrast ? settings.GetColorValue(UIColorType.Foreground) : ColorOf(dark ? 0xF1F4F9 : 0x223247);
        Color border = highContrast ? foreground : ColorOf(dark ? 0x495867 : 0xCBD6E1);

        var chromeBrush = new SolidColorBrush(chrome);
        var bodyBrush = new SolidColorBrush(background);
        var dividerBrush = new SolidColorBrush(border);
        root.Background = chromeBrush;
        header.Background = chromeBrush;
        header.BorderBrush = dividerBrush;
        artworkArea.Background = bodyBrush;
        scroll.Background = bodyBrush;
        titleBar.Background = chromeBrush;
        ink = new SolidColorBrush(foreground);
        titleBar.Foreground = ink;
        footer.Background = chromeBrush;
        footer.BorderBrush = dividerBrush;
        foreach (var text in body.Children.OfType<TextBlock>())
            text.Foreground = ink;

        var caption = AppWindow.TitleBar;
        caption.BackgroundColor = chrome;
        caption.InactiveBackgroundColor = chrome;
        caption.ButtonBackgroundColor = chrome;
        caption.ButtonInactiveBackgroundColor = chrome;
        caption.ButtonForegroundColor = foreground;
        caption.ButtonInactiveForegroundColor = foreground;
        caption.ButtonHoverBackgroundColor = highContrast ? null : ColorOf(dark ? 0x3A495C : 0xD6E1ED);
        caption.ButtonPressedBackgroundColor = highContrast ? null : border;
    }

    private static Color ColorOf(int rgb) => Microsoft.UI.ColorHelper.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    private TextBlock Text(string text, double size = 15) => new()
    {
        Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, Foreground = ink,
        FontWeight = size > 20 ? FontWeights.SemiBold : FontWeights.Normal
    };
}
