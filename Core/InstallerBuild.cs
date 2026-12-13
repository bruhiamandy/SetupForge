using System.Diagnostics;
using Forge.Core.Msi;

namespace Forge.Core;

public sealed class BuildValidationException(IReadOnlyList<BuildIssue> issues)
    : Exception("The project contains build errors.")
{
    public IReadOnlyList<BuildIssue> Issues { get; } = issues;
}

public static class InstallerBuild
{
    public static string Build(SetupProject project, string projectFolder, string outputPath,
        IProgress<string>? log = null, CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("MSI authoring requires Windows.");

        projectFolder = Path.GetFullPath(projectFolder);
        outputPath = Path.GetFullPath(outputPath);
        if (!string.Equals(Path.GetExtension(outputPath), ".msi", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The output filename must have an .msi extension.", nameof(outputPath));

        log?.Report("Validating project.");
        var issues = ProjectValidator.Validate(project, projectFolder);
        if (issues.Any(issue => issue.Severity == IssueSeverity.Error))
            throw new BuildValidationException(issues);
        foreach (var issue in issues)
            log?.Report($"{issue.Severity}: {issue.Location}: {issue.Message}");

        cancellationToken.ThrowIfCancellationRequested();
        string outputFolder = Path.GetDirectoryName(outputPath)!;
        Directory.CreateDirectory(outputFolder);
        string temporary = Directory.CreateTempSubdirectory("forge-").FullName;
        string stagedMsi = Path.Combine(outputFolder, $".{Guid.NewGuid():N}.msi");
        try
        {
            new PackageWriter(project, projectFolder).Write(stagedMsi, temporary, log, cancellationToken);
            RunIce(stagedMsi, log);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(stagedMsi, outputPath, overwrite: true);
            log?.Report($"Built {outputPath}");
            return outputPath;
        }
        finally
        {
            File.Delete(stagedMsi);
            Directory.Delete(temporary, recursive: true);
        }
    }

    private static void RunIce(string package, IProgress<string>? log)
    {
        string kits = Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.ProgramFilesX86),
            "Windows Kits", "10", "bin");
        string? tool = Directory.Exists(kits)
            ? Directory.EnumerateFiles(kits, "msival2.exe", SearchOption.AllDirectories)
                .FirstOrDefault(path => File.Exists(Path.Combine(Path.GetDirectoryName(path)!, "darice.cub")))
            : null;
        if (tool is null)
        {
            log?.Report("Windows SDK ICE validation is unavailable.");
            return;
        }

        string cube = Path.Combine(Path.GetDirectoryName(tool)!, "darice.cub");
        var start = new ProcessStartInfo(tool) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add(package);
        start.ArgumentList.Add(cube);
        start.ArgumentList.Add("-f");
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        string result = output.GetAwaiter().GetResult() + errors.GetAwaiter().GetResult();
        if (!string.IsNullOrWhiteSpace(result))
            log?.Report(result.Trim());
        if (process.ExitCode != 0 || result.Split('\n').Any(line => line.Contains("ERROR", StringComparison.OrdinalIgnoreCase)))
            throw new IOException($"Windows SDK ICE validation failed (exit code {process.ExitCode}). {result.Trim()}");
    }
}
