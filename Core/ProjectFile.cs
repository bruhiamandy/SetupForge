using System.Text.Json;
using System.Text.Json.Serialization;

namespace Forge.Core;

public static class ProjectFile
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) }
    };

    public static SetupProject Load(string path) => Parse(File.ReadAllText(path));

    public static SetupProject Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object
            || !document.RootElement.TryGetProperty("schemaVersion", out var version)
            || version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out int value) || value != 1)
            throw new JsonException("Unsupported or missing project schemaVersion. Expected 1.");

        var project = document.RootElement.Deserialize<SetupProject>(Options)!;
        if (project.Features.Any(feature => feature is null || feature.Components.Any(component =>
                component is null || component.Files.Any(file => file is null)))
            || project.Shortcuts.Any(entry => entry is null)
            || project.Registry.Any(entry => entry is null)
            || project.Environment.Any(entry => entry is null)
            || project.Production.Prerequisites.Any(entry => entry is null)
            || project.Production.Actions.Any(entry => entry is null)
            || project.Production.Services.Any(entry => entry is null)
            || project.Production.Associations.Any(entry => entry is null))
            throw new JsonException("Project lists cannot contain null entries.");
        return project;
    }

    public static string Serialize(SetupProject project) => JsonSerializer.Serialize(project, Options) + "\n";

    public static void Save(string path, SetupProject project) => SaveSnapshot(path, Serialize(project));

    public static void SaveSnapshot(string path, string json)
    {
        path = Path.GetFullPath(path);
        string temporary = Path.Combine(Path.GetDirectoryName(path)!, $".{Guid.NewGuid():N}.sfproj.tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                using (var writer = new StreamWriter(stream, leaveOpen: true))
                    writer.Write(json);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}

internal static partial class ProjectPaths
{
    internal static string ResolveSource(string folder, string source)
    {
        source = source.Replace('/', '\\');
        if (string.IsNullOrWhiteSpace(source) || source.StartsWith(@"\\?\", StringComparison.Ordinal)
            || source.StartsWith(@"\\.\", StringComparison.Ordinal)
            || (Path.IsPathRooted(source) && !Path.IsPathFullyQualified(source)))
            throw new ArgumentException("Use an absolute source path or a path within the project directory.");

        string root = Path.GetPathRoot(source) ?? "";
        string[] segments = Segments(source[root.Length..]);
        if (segments.Any(segment => !IsWindowsName(segment)))
            throw new ArgumentException("The source path contains an invalid Windows name, device name, or traversal.");
        if (root.Length == 0)
        {
            string item = folder;
            foreach (string segment in segments)
            {
                item = Path.Combine(item, segment);
                try
                {
                    if ((File.GetAttributes(item) & FileAttributes.ReparsePoint) != 0)
                        throw new IOException("Relative source paths cannot cross a symbolic link or junction.");
                }
                catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
                {
                    break;
                }
            }
        }
        return Path.GetFullPath(source, folder);
    }

    internal static bool IsWindowsName(string name) =>
        !string.IsNullOrWhiteSpace(name) && !name.EndsWith('.') && !name.EndsWith(' ')
        && !name.Any(ch => ch < 32 || "<>:\"/\\|?*".Contains(ch))
        && !DeviceName().IsMatch(name);

    [System.Text.RegularExpressions.GeneratedRegex(@"\A(?:CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³]|CONIN\$|CONOUT\$)(?: *\.|\z)",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex DeviceName();

    internal static string InstalledName(PayloadFile file) => file.Name ?? Path.GetFileName(file.Source);

    internal static string[] Segments(string path) => path.Split(['\\', '/']);
}
