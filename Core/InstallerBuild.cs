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
        string stagedExe = Path.ChangeExtension(stagedMsi, ".exe");
        try
        {
            new PackageWriter(project, projectFolder).Write(stagedMsi, temporary, log, cancellationToken);
            RunIce(stagedMsi, log);
            ReleaseSigning.Sign(stagedMsi, projectFolder, project.Production.Signing, log);
            if (project.Production.BuildExecutable)
            {
                log?.Report("Bundling the MSI and prerequisites.");
                using (var bootstrapper = typeof(InstallerBuild).Assembly.GetManifestResourceStream("Forge.Core.Bootstrapper.exe")
                    ?? throw new IOException("The native setup executable is missing from this build."))
                using (var bundle = new FileStream(stagedExe, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    bootstrapper.CopyTo(bundle);
                    var prerequisites = project.Production.Prerequisites.Select(item =>
                        (new BundleStep(item.Name, item.Arguments, item.Kind, item.Architecture, item.MinimumVersion ?? "",
                            item.RuntimeFamily ?? "", item.DetectionFile ?? "", item.Elevate),
                            ProjectPaths.ResolveSource(projectFolder, item.Installer)));
                    var language = InstallerLanguage.Load(project.SetupUi.Language);
                    string product = project.Product.Name;
                    var ui = new BundleUi(language["windowTitle"].Replace("[ProductName]", product, StringComparison.Ordinal),
                        language["progressBody"].Replace("[ProductName]", product, StringComparison.Ordinal),
                        language["prerequisiteFailed"], language["installerFailed"]);
                    BundleArchive.Write(bundle, product, ui, stagedMsi, prerequisites, cancellationToken);
                }
                ReleaseSigning.Sign(stagedExe, projectFolder, project.Production.Signing, log);
                outputPath = Path.ChangeExtension(outputPath, ".exe");
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(project.Production.BuildExecutable ? stagedExe : stagedMsi, outputPath, overwrite: true);
            log?.Report($"Built {outputPath}");
            return outputPath;
        }
        finally
        {
            File.Delete(stagedMsi);
            File.Delete(stagedExe);
            Directory.Delete(temporary, recursive: true);
        }
    }

    private static void RunIce(string package, IProgress<string>? log)
    {
        string? tool = ReleaseSigning.FindTool("msival2.exe", "darice.cub");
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
