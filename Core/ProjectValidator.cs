using System.Text;
using System.Text.RegularExpressions;

namespace Forge.Core;

public enum IssueSeverity { Warning, Error }

public sealed record BuildIssue(string Location, string Message, IssueSeverity Severity = IssueSeverity.Error);

public static partial class ProjectValidator
{
    internal const int MaximumFiles = 32767;
    internal const long MaximumPayload = 1_900_000_000;
    private static readonly Encoding MsiEncoding = CodePagesEncodingProvider.Instance.GetEncoding(
        InstallerLanguage.CodePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)!;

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
        var payloadFiles = new Dictionary<string, (PayloadFile File, string Component)>(StringComparer.OrdinalIgnoreCase);
        HashSet<string> targetFiles = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> targetDirectories = new(StringComparer.OrdinalIgnoreCase) { "" };
        int files = 0;
        long bytes = 0;
        if (project.Features.Count > short.MaxValue)
            Error("files", "An MSI supports up to 32767 features.");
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
                    payloadFiles.TryAdd(file.Id, (file, component.Id));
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
            if (shortcut.File.Length > 69)
                Error(location, "A shortcut target identifier can contain at most 69 characters.");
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
            if (product.Scope == InstallScope.PerMachine && entry.Root == RegistryRoot.CurrentUser)
                issues.Add(new(location, "This registry value applies to the user running the installer.", IssueSeverity.Warning));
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
        if (!InstallerLanguage.IsSupported(ui.Language))
            Error("setupUi/language", "Choose English (United States) or Spanish (Spain).");
        if (!Enum.IsDefined(ui.Sequence))
            Error("setupUi/sequence", "Choose a valid setup sequence.");
        if (ui.Sequence is DialogSequence.Guided or DialogSequence.WinUi)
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

        var production = project.Production;
        if (ui.Sequence == DialogSequence.WinUi && production.Bitness == RequiredBitness.X86)
            Error("setupUi/sequence", "The WinUI 3 wizard requires an x64 MSI. Choose a 64-bit-compatible Windows requirement.");
        if (!Enum.IsDefined(production.Bitness))
            Error("production/platform", "Choose a valid Windows bitness.");
        if (production.MinimumWindowsBuild is <= 0)
            Error("production/platform", "Enter a positive Windows build number.");
        if (production.Prerequisites.Count > 100)
            Error("production/prerequisites", "A bootstrapper supports up to 100 prerequisites.");
        if (!production.BuildExecutable && production.Prerequisites.Count != 0)
            Error("production/platform", "Select an EXE build to include the listed prerequisites.");

        var prerequisiteNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long prerequisiteBytes = 0;
        foreach (var item in production.Prerequisites)
        {
            string location = $"production/prerequisites/{item.Name}";
            Text(item.Name, 128, location, required: true);
            Text(item.Arguments, 2000, location);
            if (!prerequisiteNames.Add(item.Name) || item.Name.Contains('/'))
                Error(location, "Enter a unique prerequisite name without slashes.");
            if (!Enum.IsDefined(item.Kind))
                Error(location, "Choose a prerequisite type.");
            long size = Source(item.Installer, location);
            prerequisiteBytes += size;
            if (size == 0 || !Path.GetExtension(item.Installer).Equals(".exe", StringComparison.OrdinalIgnoreCase))
                Error(location, "Select a nonempty executable prerequisite.");
            if (item.Kind != PrerequisiteKind.Executable &&
                (!Version.TryParse(item.MinimumVersion, out _) || item.Architecture is not ("x86" or "x64" or "arm64")))
                Error(location, "Enter a minimum version and choose x86, x64, or ARM64.");
            if (item.Kind == PrerequisiteKind.DotNet &&
                item.RuntimeFamily is not ("Microsoft.NETCore.App" or "Microsoft.WindowsDesktop.App" or "Microsoft.AspNetCore.App"))
                Error(location, "Choose a supported .NET shared runtime.");
            if (item.DetectionFile is { } detection && (detection.Length > 1024 || detection.Contains('\0')
                || ProjectPaths.Segments(detection).Any(segment => segment is "." or "..")
                || (!Path.IsPathFullyQualified(detection) && !detection.StartsWith('%'))))
                Error(location, "Enter an absolute detection file path or a path beginning with an environment variable.");
        }

        if (production.BuildExecutable && prerequisiteBytes + bytes > MaximumPayload)
            Error("production/platform", $"A setup executable supports up to {MaximumPayload:N0} combined payload bytes.");

        HashSet<string> actionIds = new(StringComparer.OrdinalIgnoreCase);
        if (production.Actions.Count > 100)
            Error("production/actions", "An MSI supports up to 100 authored custom actions.");
        foreach (var item in production.Actions)
        {
            string location = $"production/actions/{item.Id}";
            Key(item.Id, 64, location, actionIds);
            string extension = item.Kind == InstallerActionKind.PowerShell ? ".ps1" : ".exe";
            if (!Enum.IsDefined(item.Kind) || !Enum.IsDefined(item.When))
                Error(location, "Choose a valid action type and phase.");
            string? actionComponent = ExecutableReference(item.File, extension, location);
            Text(item.Arguments, 200, location);
            Text(item.Condition, 0, location);
            if ((item.Condition?.Length ?? 0) + (actionComponent?.Length ?? 0) * 2 + 33 > 255)
                Error(location, "Shorten the MSI condition or component identifier to fit the 255-character sequence condition.");
            Text(item.RollbackArguments, 200, location);
            if (item.RollbackFile is { } rollback)
            {
                string? rollbackComponent = ExecutableReference(rollback, extension, location);
                if (actionComponent is not null && rollbackComponent is not null &&
                    !rollbackComponent.Equals(actionComponent, StringComparison.OrdinalIgnoreCase))
                    Error(location, "The action and its rollback must use files in the same component.");
            }
            else
                issues.Add(new(location, "This custom action has no rollback action.", IssueSeverity.Warning));
        }

        HashSet<string> serviceNames = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> serviceComponents = new(StringComparer.OrdinalIgnoreCase);
        foreach (var item in production.Services)
        {
            string location = $"production/services/{item.Name}";
            if (product.Scope != InstallScope.PerMachine)
                Error(location, "Windows services require a per-machine installation.");
            if (string.IsNullOrWhiteSpace(item.Name) || item.Name.IndexOfAny(['\\', '/']) >= 0 || !serviceNames.Add(item.Name))
                Error(location, "Choose a unique Windows service name without slashes.");
            Text(item.Name, 255, location);
            Text(item.DisplayName, 255, location);
            Text(item.Description, 255, location);
            Text(item.Arguments, 255, location);
            if (!Enum.IsDefined(item.Account))
                Error(location, "Choose a valid built-in service account.");
            if (ExecutableReference(item.File, ".exe", location) is { } serviceComponent && !serviceComponents.Add(serviceComponent))
                Error(location, "Place each service executable in a separate component.");
        }

        HashSet<string> extensions = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> progIds = new(StringComparer.OrdinalIgnoreCase);
        foreach (var item in production.Associations)
        {
            string location = $"production/associations/{item.Extension}";
            if (item.Extension.Length is < 1 or > 30 || !item.Extension.All(char.IsAsciiLetterOrDigit) || !extensions.Add(item.Extension))
                Error(location, "Enter a unique extension without the leading dot.");
            Key(item.ProgId, 39, location, progIds);
            Text(item.Description, 255, location, required: true);
            ExecutableReference(item.File, ".exe", location);
        }

        var signing = production.Signing;
        if (signing.Thumbprint is not null && signing.PfxPath is not null)
            Error("production/signing", "Choose either a certificate thumbprint or a PFX file.");
        if (signing.Thumbprint is { } thumbprint && (thumbprint.Length != 40 || !thumbprint.All(char.IsAsciiHexDigit)))
            Error("production/signing", "Enter a 40-character SHA-1 certificate thumbprint.");
        if (signing.PfxPath is { } pfx && (!Path.GetExtension(pfx).Equals(".pfx", StringComparison.OrdinalIgnoreCase) || Source(pfx, "production/signing") == 0))
            Error("production/signing", "Select a nonempty PFX file.");
        if (signing.PasswordEnvironmentVariable is { } variable && (string.IsNullOrWhiteSpace(variable) || variable.IndexOfAny(['=', '\0']) >= 0))
            Error("production/signing", "Enter the name of the environment variable holding the PFX password.");
        if (signing.TimestampUrl is { } timestamp && (!Uri.TryCreate(timestamp, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(uri.UserInfo)))
            Error("production/signing", "Enter an HTTP or HTTPS timestamp URL.");

        return issues;

        string? ExecutableReference(string id, string extension, string location)
        {
            if (!payloadFiles.TryGetValue(id, out var item))
            {
                Error(location, $"File '{id}' does not exist.");
                return null;
            }
            if (!Path.GetExtension(ProjectPaths.InstalledName(item.File)).Equals(extension, StringComparison.OrdinalIgnoreCase))
                Error(location, $"Choose an installed {extension} file.");
            return item.Component;
        }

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
            else if (value is not null)
            {
                if (value.Contains('\0') || (limit != 0 && value.Length > limit))
                    Error(location, limit == 0 ? "The value contains a null character." : $"Use at most {limit} characters and no null characters.");
                else
                {
                    try { MsiEncoding.GetByteCount(value); }
                    catch (EncoderFallbackException) { Error(location, "The value contains characters outside the MSI's Western European code page."); }
                }
            }
        }

        void Segment(string name, string location, int limit = 242)
        {
            if (!ProjectPaths.IsWindowsName(name) || name.Length > limit)
                Error(location, $"'{name}' is not a valid Windows name of at most {limit} characters.");
            else
                Text(name, limit, location);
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
}
