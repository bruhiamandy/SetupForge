using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Forge.Wizard;

namespace Forge.Core.Msi;

internal sealed partial class PackageWriter(SetupProject project, string projectFolder)
{
    private const string InstallDirectory = "INSTALLDIR";
    private const string CabinetStream = Cabinet.Name;
    private readonly bool perUser = project.Product.Scope == InstallScope.PerUser;
    private readonly bool winUi = project.SetupUi.Sequence == DialogSequence.WinUi;
    private readonly List<object?[]> directories = [];
    private readonly List<object?[]> components = [];
    private readonly List<object?[]> featureComponents = [];
    private readonly List<object?[]> registry = [];
    private readonly List<object?[]> shortcuts = [];
    private readonly List<object?[]> fileRows = [];
    private readonly List<object?[]> removeDirectories = [];
    private readonly List<object?[]> emptyFolders = [];
    private readonly Dictionary<string, string> componentFeatures = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(string Id, string Path)> payload = [];
    private readonly Dictionary<string, (string Id, string Feature, string Directory, string Component)> fileTargets = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> componentKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> directoryKeys = new(StringComparer.OrdinalIgnoreCase) { [""] = InstallDirectory };
    private readonly Dictionary<string, HashSet<string>> shortNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<object?[]> properties = [];
    private readonly List<object?[]> execution = [];
    private readonly List<object?[]> launchConditions = [];

    internal void Write(string path, string temporary, IProgress<string>? log, CancellationToken token)
    {
        var product = project.Product;
        string root = perUser ? "LocalAppDataFolder" : winUi ? "ProgramFiles64Folder" : "ProgramFilesFolder";
        int architecture = winUi && !perUser ? 256 : 0;

        directories.Add(["TARGETDIR", null, "SourceDir"]);
        directories.Add([root, "TARGETDIR", "."]);
        directories.Add([InstallDirectory, root, MsiName(root, product.InstallDirectory)]);
        if (project.Shortcuts.Any(shortcut => shortcut.Location == ShortcutLocation.Desktop))
            directories.Add(["DesktopFolder", "TARGETDIR", "."]);
        if (project.Shortcuts.Any(shortcut => shortcut.Location == ShortcutLocation.StartMenu))
            directories.Add(["ProgramMenuFolder", "TARGETDIR", "."]);

        var serviceFiles = project.Production.Services.Select(service => service.File).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (project.Production.Actions.Any(action => action.Kind == InstallerActionKind.PowerShell))
            directories.Add(["SystemFolder", "TARGETDIR", "."]);

        ReserveNames();
        foreach (var feature in project.Features)
        {
            foreach (var component in feature.Components)
            {
                token.ThrowIfCancellationRequested();
                string directory = DirectoryKey(component.Directory);
                string? key = (component.Files.FirstOrDefault(file => serviceFiles.Contains(file.Id)) ?? component.Files.FirstOrDefault())?.Id;
                int attributes = architecture;
                if (perUser || key is null)
                {
                    key = AddMarker(component.Id);
                    attributes |= 4;
                }
                components.Add([component.Id, FormatGuid(component.Guid ?? StableGuid("component:" + component.Id)),
                    directory, attributes, null, key]);
                componentKeys.Add(component.Id, component.Id);
                componentFeatures.Add(component.Id, feature.Id);
                if (component.Files.Count == 0)
                    emptyFolders.Add([directory, component.Id]);
                if (perUser)
                {
                    string current = component.Directory.Replace('/', '\\');
                    while (true)
                    {
                        string id = directoryKeys[current];
                        removeDirectories.Add(["SF_F_" + Hash(component.Id + ":" + id), component.Id, null, id, 2]);
                        if (current.Length == 0)
                            break;
                        int parent = current.LastIndexOf('\\');
                        current = parent < 0 ? "" : current[..parent];
                    }
                }
                featureComponents.Add([feature.Id, component.Id]);
                foreach (var file in component.Files)
                {
                    token.ThrowIfCancellationRequested();
                    string source = ProjectPaths.ResolveSource(projectFolder, file.Source);
                    payload.Add((file.Id, source));
                    fileTargets.Add(file.Id, (file.Id, feature.Id, directory, component.Id));
                    var (version, fileLanguage) = MsiDatabase.FileVersion(source);
                    fileRows.Add([file.Id, component.Id, MsiName(directory, ProjectPaths.InstalledName(file)),
                        checked((int)new FileInfo(source).Length), version, fileLanguage, 512, payload.Count]);
                }
            }
        }

        foreach (var entry in project.Registry)
        {
            string component = componentKeys[entry.Component];
            if (!perUser && entry.Root == RegistryRoot.CurrentUser)
            {
                string key = "SF_U_" + Hash(entry.Id.ToUpperInvariant());
                components.Add([key, FormatGuid(StableGuid("registry:" + entry.Id)), "TARGETDIR", architecture | 4, null, entry.Id]);
                featureComponents.Add([componentFeatures[component], key]);
                component = key;
            }
            registry.Add([entry.Id, (int)entry.Root, entry.Key, entry.Name, entry.Value, component]);
        }
        foreach (var shortcut in project.Shortcuts)
        {
            var target = fileTargets[shortcut.File];
            string directory = shortcut.Location == ShortcutLocation.Desktop ? "DesktopFolder" : "ProgramMenuFolder";
            string component = "SF_S_" + Hash(shortcut.Id.ToUpperInvariant());
            string? condition = winUi ? (shortcut.Location == ShortcutLocation.Desktop
                ? WizardContract.DesktopProperty : WizardContract.StartMenuProperty) + " = 1" : null;
            components.Add([component, FormatGuid(StableGuid("shortcut:" + shortcut.Id)), directory, architecture | 4, condition,
                AddMarker(component, contextDependent: true)]);
            featureComponents.Add([target.Feature, component]);
            shortcuts.Add([shortcut.Id, directory, MsiName(directory, shortcut.Name), component, $"[#{target.Id}]",
                shortcut.Arguments, shortcut.Description, null, null, null, null, target.Directory, null, null, null, null]);
        }

        if (payload.Count != 0)
        {
            log?.Report($"Compressing {payload.Count:N0} files.");
            new Cabinet(temporary, token).Write(payload);
        }

        token.ThrowIfCancellationRequested();
        log?.Report("Writing Windows Installer tables.");
        using var database = new MsiDatabase(path, create: true);
        var language = InstallerLanguage.Load(project.SetupUi.Language);
        database.SetCodePage(temporary, InstallerLanguage.CodePage);
        database.SetSummary(product, language.Id, InstallerLanguage.CodePage, winUi);
        WriteTables(database, temporary, language);
        database.Commit();
    }

    private void WriteTables(MsiDatabase database, string temporary, InstallerLanguage language)
    {
        var product = project.Product;
        properties.AddRange([
            ["ProductName", product.Name], ["ProductVersion", product.Version], ["Manufacturer", product.Manufacturer],
            ["ProductLanguage", language.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)], ["ProductCode", FormatGuid(product.ProductCode)], ["UpgradeCode", FormatGuid(product.UpgradeCode)],
            ["SecureCustomProperties", winUi
                ? $"SF_UPGRADES;SF_NEWER;INSTALLDIR;{WizardContract.DesktopProperty};{WizardContract.StartMenuProperty}"
                : "SF_UPGRADES;SF_NEWER;INSTALLDIR"]
        ]);
        if (!perUser)
            properties.Add(["ALLUSERS", "1"]);
        if (product.Icon is not null)
        {
            properties.Add(["ARPPRODUCTICON", "product.ico"]);
            database.Create("Icon", "Name CHAR(72) NOT NULL, Data OBJECT NOT NULL PRIMARY KEY Name",
                [["product.ico", new MsiDatabase.StreamFile(ProjectPaths.ResolveSource(projectFolder, product.Icon))]]);
        }

        string? maintenanceModule = null;
        if (winUi)
        {
            properties.Add([WizardContract.MaintenanceProperty, "1"]);
            if (project.Shortcuts.Any(shortcut => shortcut.Location == ShortcutLocation.Desktop))
                properties.Add([WizardContract.DesktopProperty, "1"]);
            if (project.Shortcuts.Any(shortcut => shortcut.Location == ShortcutLocation.StartMenu))
                properties.Add([WizardContract.StartMenuProperty, "1"]);
            maintenanceModule = new EmbeddedWizardWriter(project, projectFolder, language).Write(database, temporary);
        }

        if (project.SetupUi.Sequence is DialogSequence.Guided or DialogSequence.WinUi)
        {
            properties.Add(["DefaultUIFont", "Body"]);
            new WizardWriter(project.SetupUi, projectFolder, language).Write(database, maintenanceModule);
        }

        database.Create("Property", "Property CHAR(72) NOT NULL, Value LONGCHAR NOT NULL LOCALIZABLE PRIMARY KEY Property", properties);
        database.Create("Directory", "Directory CHAR(72) NOT NULL, Directory_Parent CHAR(72), DefaultDir CHAR(255) NOT NULL LOCALIZABLE PRIMARY KEY Directory", directories);
        database.Create("Component", "Component CHAR(72) NOT NULL, ComponentId CHAR(38), Directory_ CHAR(72) NOT NULL, Attributes SHORT NOT NULL, Condition CHAR(255), KeyPath CHAR(72) PRIMARY KEY Component", components);
        database.Create("Feature", "Feature CHAR(38) NOT NULL, Feature_Parent CHAR(38), Title CHAR(64) LOCALIZABLE, Description CHAR(255) LOCALIZABLE, Display SHORT, Level SHORT NOT NULL, Directory_ CHAR(72), Attributes SHORT NOT NULL PRIMARY KEY Feature",
            project.Features.Select((feature, index) => new object?[] { feature.Id, null, feature.Title, feature.Description, index + 1, 1, InstallDirectory, 8 }));
        database.Create("FeatureComponents", "Feature_ CHAR(38) NOT NULL, Component_ CHAR(72) NOT NULL PRIMARY KEY Feature_, Component_", featureComponents);
        database.Create("File", "File CHAR(72) NOT NULL, Component_ CHAR(72) NOT NULL, FileName CHAR(255) NOT NULL LOCALIZABLE, FileSize LONG NOT NULL, Version CHAR(72), Language CHAR(20), Attributes SHORT, Sequence SHORT NOT NULL PRIMARY KEY File", fileRows);
        database.Create("Media", "DiskId SHORT NOT NULL, LastSequence SHORT NOT NULL, DiskPrompt CHAR(64) LOCALIZABLE, Cabinet CHAR(255), VolumeLabel CHAR(32), Source CHAR(72) PRIMARY KEY DiskId",
            [[1, payload.Count, null, payload.Count == 0 ? null : "#" + CabinetStream, null, null]]);

        Action("FindRelatedProducts", 25);
        Action("LaunchConditions", 100);
        Action("CostInitialize", 800);
        Action("FileCost", 900);
        Action("CostFinalize", 1000);
        Action("MigrateFeatureStates", 1200);
        Action("InstallValidate", 1400);
        Action("InstallInitialize", 1500);
        Action("RemoveExistingProducts", 1510);
        Action("ProcessComponents", 1600);
        Action("UnpublishFeatures", 1800);
        WriteProduction(database, language);
        if (registry.Count != 0)
        {
            database.Create("Registry", "Registry CHAR(72) NOT NULL, Root SHORT NOT NULL, `Key` CHAR(255) NOT NULL LOCALIZABLE, Name CHAR(255) LOCALIZABLE, Value LONGCHAR LOCALIZABLE, Component_ CHAR(72) NOT NULL PRIMARY KEY Registry", registry);
            Action("RemoveRegistryValues", 2600);
            Action("WriteRegistryValues", 5000);
        }
        if (shortcuts.Count != 0)
        {
            database.Create("Shortcut", "Shortcut CHAR(72) NOT NULL, Directory_ CHAR(72) NOT NULL, Name CHAR(128) NOT NULL LOCALIZABLE, Component_ CHAR(72) NOT NULL, Target CHAR(72) NOT NULL, Arguments CHAR(255), Description CHAR(255) LOCALIZABLE, Hotkey SHORT, Icon_ CHAR(72), IconIndex SHORT, ShowCmd SHORT, WkDir CHAR(72), DisplayResourceDLL CHAR(255), DisplayResourceId SHORT, DescriptionResourceDLL CHAR(255), DescriptionResourceId SHORT PRIMARY KEY Shortcut", shortcuts);
            Action("RemoveShortcuts", 3200);
            Action("CreateShortcuts", 4500);
        }
        if (project.Environment.Count != 0)
        {
            database.Create("Environment", "Environment CHAR(72) NOT NULL, Name CHAR(64) NOT NULL LOCALIZABLE, Value CHAR(255) LOCALIZABLE, Component_ CHAR(72) NOT NULL PRIMARY KEY Environment",
                project.Environment.Select(entry => new object?[] { entry.Id, (perUser ? "=-" : "=-*") + entry.Name, entry.Value, componentKeys[entry.Component] }));
            Action("RemoveEnvironmentStrings", 3300);
            Action("WriteEnvironmentStrings", 5200);
        }
        if (removeDirectories.Count != 0)
        {
            database.Create("RemoveFile", "FileKey CHAR(72) NOT NULL, Component_ CHAR(72) NOT NULL, FileName CHAR(255) LOCALIZABLE, DirProperty CHAR(72) NOT NULL, InstallMode SHORT NOT NULL PRIMARY KEY FileKey", removeDirectories);
        }
        if (emptyFolders.Count != 0)
        {
            database.Create("CreateFolder", "Directory_ CHAR(72) NOT NULL, Component_ CHAR(72) NOT NULL PRIMARY KEY Directory_, Component_", emptyFolders);
            Action("RemoveFolders", 3600);
            Action("CreateFolders", 3700);
        }
        Action("RemoveFiles", 3500);
        Action("InstallFiles", 4000);
        Action("RegisterUser", 6000);
        Action("RegisterProduct", 6100);
        Action("PublishFeatures", 6300);
        Action("PublishProduct", 6400);
        Action("InstallFinalize", 6600);
        database.Create("InstallExecuteSequence", "Action CHAR(72) NOT NULL, Condition CHAR(255), Sequence SHORT PRIMARY KEY Action", execution);
        database.Create("Upgrade", "UpgradeCode CHAR(38) NOT NULL, VersionMin CHAR(20), VersionMax CHAR(20), Language CHAR(255), Attributes LONG NOT NULL, Remove CHAR(255), ActionProperty CHAR(72) NOT NULL PRIMARY KEY UpgradeCode, VersionMin, VersionMax, Language, Attributes",
            [[FormatGuid(product.UpgradeCode), null, product.Version, null, 1, null, "SF_UPGRADES"],
             [FormatGuid(product.UpgradeCode), product.Version, null, null, 258, null, "SF_NEWER"]]);

        launchConditions.Add(["Installed OR NOT SF_NEWER", language["newer"]]);
        database.Create("LaunchCondition", "Condition CHAR(255) NOT NULL, Description CHAR(255) NOT NULL LOCALIZABLE PRIMARY KEY Condition", launchConditions);

        if (payload.Count != 0)
            database.Insert("_Streams", [[CabinetStream, new MsiDatabase.StreamFile(Path.Combine(temporary, CabinetStream))]]);
    }

    private void Action(string action, int sequence, string? condition = null) => execution.Add([action, condition, sequence]);

    private string AddMarker(string component, bool contextDependent = false)
    {
        string id = "SF_R_" + Hash(component.ToUpperInvariant());
        string key = $@"Software\{Branding.Name}\Installed\{project.Product.UpgradeCode:N}";
        registry.Add([id, perUser ? 1 : contextDependent ? -1 : 2, key, component, "1", component]);
        return id;
    }

    private void ReserveNames()
    {
        foreach (var component in project.Features.SelectMany(feature => feature.Components))
        {
            string parent = InstallDirectory;
            string path = "";
            if (component.Directory.Length != 0)
            {
                foreach (string segment in ProjectPaths.Segments(component.Directory))
                {
                    ReserveName(parent, segment);
                    path = path.Length == 0 ? segment : $@"{path}\{segment}";
                    parent = "SF_D_" + Hash(path.ToUpperInvariant());
                }
            }
            foreach (var file in component.Files)
                ReserveName(parent, ProjectPaths.InstalledName(file));
        }
        foreach (var shortcut in project.Shortcuts)
            ReserveName(shortcut.Location == ShortcutLocation.Desktop ? "DesktopFolder" : "ProgramMenuFolder", shortcut.Name);
    }

    private void ReserveName(string directory, string name)
    {
        if (ShortFileName().IsMatch(name))
            NamesIn(directory).Add(name);
    }

    private string DirectoryKey(string path)
    {
        if (path.Length == 0)
            return InstallDirectory;

        string current = "";
        string parent = InstallDirectory;
        foreach (string segment in ProjectPaths.Segments(path))
        {
            current = current.Length == 0 ? segment : $@"{current}\{segment}";
            if (!directoryKeys.TryGetValue(current, out string? id))
            {
                id = "SF_D_" + Hash(current.ToUpperInvariant());
                directoryKeys.Add(current, id);
                directories.Add([id, parent, MsiName(parent, segment)]);
            }
            parent = id;
        }
        return parent;
    }

    private HashSet<string> NamesIn(string directory)
    {
        if (!shortNames.TryGetValue(directory, out var names))
            shortNames.Add(directory, names = new(StringComparer.OrdinalIgnoreCase));
        return names;
    }

    private string MsiName(string directory, string name)
    {
        if (ShortFileName().IsMatch(name))
            return name;

        string hash = Hash(name.ToUpperInvariant());
        string extension = new string(Path.GetExtension(name).Skip(1).Where(char.IsAsciiLetterOrDigit).Take(3).ToArray()).ToUpperInvariant();
        string suffix = extension.Length == 0 ? "" : "." + extension;
        var used = NamesIn(directory);
        for (int attempt = 0; ; attempt++)
        {
            string candidate = (attempt == 0 ? hash : Hash($"{name.ToUpperInvariant()}:{attempt}"))[..8] + suffix;
            if (used.Add(candidate))
                return candidate + "|" + name;
        }
    }

    private Guid StableGuid(string identity)
    {
        byte[] bytes = SHA256.HashData(Encoding.UTF8.GetBytes($"{project.Product.UpgradeCode:D}:{perUser}:{identity.ToUpperInvariant()}"));
        bytes[6] = (byte)((bytes[6] & 15) | 128);
        bytes[8] = (byte)((bytes[8] & 63) | 128);
        return new Guid(bytes.AsSpan(0, 16), bigEndian: true);
    }

    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..24];
    private static string FormatGuid(Guid guid) => guid.ToString("B").ToUpperInvariant();

    [GeneratedRegex(@"\A[A-Za-z0-9_~-]{1,8}(?:\.[A-Za-z0-9_~-]{1,3})?\z", RegexOptions.CultureInvariant)]
    private static partial Regex ShortFileName();
}
