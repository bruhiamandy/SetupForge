using System.ComponentModel;
using System.Diagnostics;
using Forge.Core;
using Microsoft.Win32;

bool verify = args is ["--verify-bundle"];
bool quiet = args is ["/quiet"] or ["--quiet"];
ProgressWindow? window = null;
string title = "Setup";
try
{
    using var archive = File.OpenRead(Environment.ProcessPath!);
    var bundle = BundleArchive.Read(archive);
    if (verify)
        return 0;

    title = bundle.Ui.Title;
    if (!quiet)
        window = new ProgressWindow(title);
    string temporary = Directory.CreateTempSubdirectory("forge-setup-").FullName;
    try
    {
        bool restart = false;
        int progress = 0;
        foreach (var step in bundle.Steps)
        {
            window?.Set(step.Name, progress * 100 / (bundle.Steps.Count + 1));
            if (!IsInstalled(step))
            {
                string installer = Path.Combine(temporary, $"Prerequisite-{progress}.exe");
                BundleArchive.Extract(archive, installer, step.Offset, step.Length, Pump);
                int result = Run(installer, step.Arguments, step.Elevate);
                if (result == 1641)
                    return result;
                if (result == 3010)
                    restart = true;
                else if (result != 0 && !(result == 1638 && IsInstalled(step)))
                {
                    if (!quiet)
                        ProgressWindow.Error(title, string.Format(bundle.Ui.PrerequisiteFailed, step.Name, result));
                    return result;
                }
            }
            progress++;
        }
        window?.Set(bundle.Ui.Installing, progress * 100 / (bundle.Steps.Count + 1));
        string msi = Path.Combine(temporary, "Application.msi");
        BundleArchive.Extract(archive, msi, bundle.MsiOffset, bundle.MsiLength, Pump);
        int msiResult = Run(Path.Combine(Environment.SystemDirectory, "msiexec.exe"),
            $"/i \"{msi}\" /norestart" + (quiet ? " /qn" : ""), false);
        if (!quiet && msiResult is not (0 or 1602 or 3010 or 1641))
            ProgressWindow.Error(title, string.Format(bundle.Ui.InstallerFailed, msiResult));
        return msiResult == 0 && restart ? 3010 : msiResult;
    }
    finally
    {
        try { Directory.Delete(temporary, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
{
    return 1602;
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException
    or ArgumentException or BadImageFormatException)
{
    if (!quiet && !verify)
        ProgressWindow.Error(title, ex.Message);
    return 1603;
}
finally
{
    window?.Dispose();
}

void Pump() => window?.Pump();

int Run(string executable, string arguments, bool elevate)
{
    var startup = new ProcessStartInfo(executable, arguments)
    {
        UseShellExecute = elevate,
        Verb = elevate ? "runas" : "",
        WorkingDirectory = Path.GetDirectoryName(executable)!
    };
    using var child = Process.Start(startup) ?? throw new InvalidOperationException("The installer could not be started.");
    while (!child.WaitForExit(50))
        Pump();
    return child.ExitCode;
}

static bool IsInstalled(BundleStep step)
{
    if (step.Kind == PrerequisiteKind.Executable)
        return step.DetectionFile.Length != 0 && File.Exists(Environment.ExpandEnvironmentVariables(step.DetectionFile));

    Version minimum = Version.Parse(step.MinimumVersion);
    if (step.Kind == PrerequisiteKind.VisualCpp)
    {
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var runtime = hive.OpenSubKey($@"SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\{step.Architecture}");
            if (runtime?.GetValue("Installed") is 1 && runtime.GetValue("Version") is string version
                && Version.TryParse(version.TrimStart('v', 'V'), out var installed) && installed >= minimum)
                return true;
        }
        return false;
    }

    using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
    using var entry = machine.OpenSubKey($@"SOFTWARE\dotnet\Setup\InstalledVersions\{step.Architecture}");
    string? root = entry?.GetValue("InstallLocation") as string;
    if (string.IsNullOrEmpty(root))
    {
        var folder = step.Architecture == "x86" ? Environment.SpecialFolder.ProgramFilesX86 : Environment.SpecialFolder.ProgramFiles;
        root = Path.Combine(Environment.GetFolderPath(folder), "dotnet");
        if (step.Architecture == "x64" && System.Runtime.InteropServices.RuntimeInformation.OSArchitecture ==
            System.Runtime.InteropServices.Architecture.Arm64)
            root = Path.Combine(root, "x64");
    }
    string framework = Path.Combine(root, "shared", step.RuntimeFamily);
    return Directory.Exists(framework) && Directory.EnumerateDirectories(framework).Any(path =>
        Version.TryParse(Path.GetFileName(path), out var installed) && installed.Major == minimum.Major && installed >= minimum);
}
