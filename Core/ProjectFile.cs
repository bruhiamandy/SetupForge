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
            || !version.TryGetInt32(out int value) || value != 1)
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

    public static void Save(string path, SetupProject project) => File.WriteAllText(path, Serialize(project));
}

internal static class ProjectPaths
{
    internal static string ResolveSource(string folder, string source)
    {
        if (string.IsNullOrWhiteSpace(source) || source.StartsWith(@"\\?\", StringComparison.Ordinal)
            || source.StartsWith(@"\\.\", StringComparison.Ordinal)
            || source.Split(['\\', '/']).Any(segment => segment is "." or "..")
            || (Path.IsPathRooted(source) && !Path.IsPathFullyQualified(source)))
            throw new ArgumentException("Use an absolute source path or a path within the project directory.");
        return Path.GetFullPath(source, folder);
    }

    internal static string InstalledName(PayloadFile file) => file.Name ?? Path.GetFileName(file.Source);

    internal static string[] Segments(string path) => path.Split(['\\', '/']);
}
