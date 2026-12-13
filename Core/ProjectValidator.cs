using System.Text.RegularExpressions;

namespace Forge.Core;

public enum IssueSeverity { Warning, Error }

public sealed record BuildIssue(string Location, string Message, IssueSeverity Severity = IssueSeverity.Error);

public static partial class ProjectValidator
{
    internal const int MaximumFiles = 32767;
    internal const long MaximumPayload = 1_900_000_000;

    public static IReadOnlyList<BuildIssue> Validate(SetupProject project, string projectFolder)
    {
        var issues = new List<BuildIssue>();
        void Error(string location, string message) => issues.Add(new(location, message));
        var product = project.Product;

        if (project.SchemaVersion != 1)
            Error("general", "The project schema version must be 1.");
        Text(product.Name, 63, "general/name", required: true);
        Text(product.Manufacturer, 255, "general/manufacturer", required: true);
        if (!ProductVersion().IsMatch(product.Version) || !Version.TryParse(product.Version, out var version)
            || version.Major > 255 || version.Minor > 255 || version.Build > 65535)
            Error("general/version", "Enter a three-part MSI version (0–255.0–255.0–65535).");
        if (product.ProductCode == Guid.Empty || product.UpgradeCode == Guid.Empty || product.ProductCode == product.UpgradeCode)
            Error("general", "Product and upgrade codes must be distinct, nonempty GUIDs.");
        if (!Enum.IsDefined(product.Scope))
            Error("general/scope", "Choose a valid installation scope.");
        Segment(product.InstallDirectory, "general/installDirectory");
        if (product.Icon is not null)
        {
            Source(product.Icon, "general/icon");
            if (!string.Equals(Path.GetExtension(product.Icon), ".ico", StringComparison.OrdinalIgnoreCase))
                Error("general/icon", "Select an ICO file for the product icon.");
        }

        HashSet<string> featureIds = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> componentIds = new(StringComparer.OrdinalIgnoreCase);
        HashSet<Guid> componentGuids = [];
        HashSet<string> fileIds = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> targetFiles = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> targetDirectories = new(StringComparer.OrdinalIgnoreCase) { "" };
        int files = 0;
        long bytes = 0;
        if (project.Features.Count == 0)
            Error("files", "Add at least one feature.");
        foreach (var feature in project.Features)
        {
            string featureLocation = $"files/{feature.Id}";
            Key(feature.Id, 38, featureLocation, featureIds);
            Text(feature.Title, 64, featureLocation, required: true);
            Text(feature.Description, 255, featureLocation);
            foreach (var component in feature.Components)
            {
                string location = $"{featureLocation}/{component.Id}";
                Key(component.Id, 72, location, componentIds);
                if (component.Id.StartsWith("SF_", StringComparison.OrdinalIgnoreCase))
                    Error(location, "The SF_ component prefix is reserved.");
                if (component.Guid is { } id && (id == Guid.Empty || !componentGuids.Add(id)))
                    Error(location, "Component GUIDs must be nonempty and unique.");
                string directory = component.Directory.Replace('/', '\\');
                if (directory.Length != 0)
                {
                    string parent = "";
                    foreach (string segment in ProjectPaths.Segments(directory))
                    {
                        Segment(segment, location);
                        parent = parent.Length == 0 ? segment : $"{parent}\\{segment}";
                        targetDirectories.Add(parent);
                    }
                }
                foreach (var file in component.Files)
                {
                    files++;
                    string fileLocation = $"{location}/{file.Id}";
                    Key(file.Id, 72, fileLocation, fileIds);
                    string name = ProjectPaths.InstalledName(file);
                    Segment(name, fileLocation);
                    string target = directory.Length == 0 ? name : $"{directory}\\{name}";
                    if (!targetFiles.Add(target))
                        Error(fileLocation, $"More than one file targets '{target}'.");
                    bytes += Source(file.Source, fileLocation);
                }
            }
        }

        foreach (string duplicate in targetDirectories.Where(targetFiles.Contains))
            Error("files", $"A file and a directory both target '{duplicate}'.");
        if (files > MaximumFiles || bytes > MaximumPayload)
            Error("files", $"One MSI supports up to {MaximumFiles:N0} files and {MaximumPayload:N0} payload bytes.");

        HashSet<string> shortcutIds = new(StringComparer.OrdinalIgnoreCase);
        HashSet<(ShortcutLocation, string)> shortcutNames = [];
        foreach (var shortcut in project.Shortcuts)
        {
            string location = $"shortcuts/{shortcut.Id}";
            Key(shortcut.Id, 72, location, shortcutIds);
            Segment(shortcut.Name, location, 114);
            Text(shortcut.Arguments, 255, location);
            Text(shortcut.Description, 255, location);
            if (!Enum.IsDefined(shortcut.Location) || !shortcutNames.Add((shortcut.Location, shortcut.Name.ToUpperInvariant())))
                Error(location, "Choose a valid location and a unique shortcut name.");
            if (!fileIds.Contains(shortcut.File))
                Error(location, $"File '{shortcut.File}' does not exist.");
        }

        HashSet<string> registryIds = new(StringComparer.OrdinalIgnoreCase);
        HashSet<(RegistryRoot, string, string)> registryTargets = [];
        foreach (var entry in project.Registry)
        {
            string location = $"registry/{entry.Id}";
            Key(entry.Id, 72, location, registryIds);
            if (entry.Id.StartsWith("SF_", StringComparison.OrdinalIgnoreCase))
                Error(location, "The SF_ registry prefix is reserved.");
            ComponentReference(entry.Component, location);
            Text(entry.Key, 255, location, required: true);
            Text(entry.Name, 255, location);
            Text(entry.Value, 0, location);
            if (!Enum.IsDefined(entry.Root) || !registryTargets.Add((entry.Root, entry.Key.ToUpperInvariant(), entry.Name?.ToUpperInvariant() ?? "")))
                Error(location, "Choose a valid hive and a unique registry value.");
            if (product.Scope == InstallScope.PerUser && entry.Root is RegistryRoot.LocalMachine or RegistryRoot.Users)
                Error(location, "This registry hive requires a per-machine installation.");
        }

        HashSet<string> environmentIds = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> environmentNames = new(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in project.Environment)
        {
            string location = $"environment/{entry.Id}";
            Key(entry.Id, 72, location, environmentIds);
            ComponentReference(entry.Component, location);
            Text(entry.Name, 61, location, required: true);
            Text(entry.Value, 255, location);
            if (entry.Name.IndexOfAny(['=', '+', '-', '!', '*', '[', ']', '%']) >= 0 || !environmentNames.Add(entry.Name))
                Error(location, "Enter a unique environment variable name without MSI formatting characters.");
            if (entry.Name.Equals("PATH", StringComparison.OrdinalIgnoreCase) && !entry.Value.Contains("[~]", StringComparison.Ordinal))
                Error(location, "Use [~] to preserve the existing PATH when adding an entry.");
        }

        var ui = project.SetupUi;
        if (!Enum.IsDefined(ui.Sequence))
            Error("setupUi/sequence", "Choose a valid setup sequence.");
        if (ui.Sequence == DialogSequence.Guided)
        {
            Asset(ui.LicenseFile, ".rtf", "setupUi/licenseFile");
            Asset(ui.BannerImage, ".bmp", "setupUi/bannerImage");
            Asset(ui.DialogImage, ".bmp", "setupUi/dialogImage");
            Text(ui.WelcomeText, 500, "setupUi/welcomeText");
            Text(ui.LicenseText, 500, "setupUi/licenseText");
            Text(ui.FolderText, 500, "setupUi/folderText");
            Text(ui.ReadyText, 500, "setupUi/readyText");
            Text(ui.ProgressText, 500, "setupUi/progressText");
            Text(ui.FinishText, 500, "setupUi/finishText");
        }

        return issues;

        void Asset(string? source, string extension, string location)
        {
            if (source is null)
                return;
            if (!string.Equals(Path.GetExtension(source), extension, StringComparison.OrdinalIgnoreCase))
                Error(location, $"Select a {extension} file.");
            if (Source(source, location) > 1024 * 1024)
                Error(location, "The setup asset must be no larger than 1 MB.");
        }

        void ComponentReference(string id, string location)
        {
            if (!componentIds.Contains(id))
                Error(location, $"Component '{id}' does not exist.");
        }

        void Key(string id, int limit, string location, HashSet<string> seen)
        {
            if (id.Length > limit || !Identifier().IsMatch(id))
                Error(location, $"Use an MSI identifier of at most {limit} ASCII characters.");
            else if (!seen.Add(id))
                Error(location, $"'{id}' is already in use.");
        }

        void Text(string? value, int limit, string location, bool required = false)
        {
            if (required && string.IsNullOrWhiteSpace(value))
                Error(location, "A value is required.");
            else if (value is not null && (value.Contains('\0') || (limit != 0 && value.Length > limit)))
                Error(location, limit == 0 ? "The value contains a null character." : $"Use at most {limit} characters and no null characters.");
        }

        void Segment(string name, string location, int limit = 242)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Length > limit
                || name.EndsWith('.') || name.EndsWith(' ')
                || name.Any(ch => ch < 32 || "<>:\"/\\|?*".Contains(ch))
                || DeviceName().IsMatch(name))
                Error(location, $"'{name}' is not a valid Windows name of at most {limit} characters.");
        }

        long Source(string source, string location)
        {
            try
            {
                var file = new FileInfo(ProjectPaths.ResolveSource(projectFolder, source));
                if (file.Exists)
                    return file.Length;
                Error(location, $"Source file '{source}' was not found.");
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
            {
                Error(location, $"Invalid source '{source}'. {ex.Message}");
            }
            return 0;
        }
    }

    [GeneratedRegex(@"\A[A-Za-z_][A-Za-z0-9_.]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex Identifier();

    [GeneratedRegex(@"\A[0-9]{1,3}\.[0-9]{1,3}\.[0-9]{1,5}\z", RegexOptions.CultureInvariant)]
    private static partial Regex ProductVersion();

    [GeneratedRegex(@"\A(?:CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³]|CONIN\$|CONOUT\$)(?:\.|\z)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DeviceName();
}
