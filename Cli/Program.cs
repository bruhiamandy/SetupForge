using System.Text.Json;
using Forge.Core;

if (args.Length is not (2 or 4) || args[0] != "build" ||
    (args.Length == 4 && (args[2] != "--config" || args[3] is not ("Release" or "Debug"))))
{
    Console.Error.WriteLine("Usage: setupforge build <project.sfproj> [--config Release|Debug]");
    return 2;
}

try
{
    string file = Path.GetFullPath(args[1]);
    string folder = Path.GetDirectoryName(file)!;
    string config = args.Length == 4 ? args[3] : "Release";
    string output = Path.Combine(folder, "artifacts", config, Path.GetFileNameWithoutExtension(file) + ".msi");
    InstallerBuild.Build(ProjectFile.Load(file), folder, output, new BuildLog());
    return 0;
}
catch (BuildValidationException ex)
{
    foreach (var issue in ex.Issues)
        Console.Error.WriteLine($"{issue.Severity} {issue.Location}: {issue.Message}");
    return 1;
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or
    ArgumentException or NotSupportedException)
{
    Console.Error.WriteLine($"{Branding.Name}: {ex.Message}");
    return 1;
}

sealed class BuildLog : IProgress<string>
{
    public void Report(string value) => Console.WriteLine(value);
}
