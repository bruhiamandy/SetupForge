using System.Diagnostics;

namespace Forge.Core;

internal static class ReleaseSigning
{
    internal static string? FindTool(string name, string? nearbyFile = null)
    {
        string kits = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Windows Kits", "10", "bin");
        IEnumerable<string> search = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Where(folder => !string.IsNullOrWhiteSpace(folder))
            .Select(folder => Path.Combine(folder.Trim('"'), name));
        if (Directory.Exists(kits))
            search = search.Concat(Directory.EnumerateFiles(kits, name, SearchOption.AllDirectories)
                .OrderByDescending(path => Path.GetFileName(Path.GetDirectoryName(path)) == "x64")
                .ThenByDescending(path => path, StringComparer.OrdinalIgnoreCase));
        return search.FirstOrDefault(path => File.Exists(path) &&
            (nearbyFile is null || File.Exists(Path.Combine(Path.GetDirectoryName(path)!, nearbyFile))));
    }

    internal static void Sign(string file, string projectFolder, SigningSettings settings, IProgress<string>? log)
    {
        if (settings.Thumbprint is null && settings.PfxPath is null)
            return;

        string tool = FindTool("signtool.exe") ?? throw new IOException("SignTool was not found. Install the Windows SDK signing tools.");
        string? password = null;
        var start = new ProcessStartInfo(tool) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add("sign");
        start.ArgumentList.Add("/fd");
        start.ArgumentList.Add("SHA256");
        if (settings.Thumbprint is { } thumbprint)
        {
            start.ArgumentList.Add("/sha1");
            start.ArgumentList.Add(thumbprint);
        }
        else
        {
            start.ArgumentList.Add("/f");
            start.ArgumentList.Add(ProjectPaths.ResolveSource(projectFolder, settings.PfxPath!));
            if (settings.PasswordEnvironmentVariable is { } variable)
            {
                password = Environment.GetEnvironmentVariable(variable)
                    ?? throw new IOException($"The PFX password environment variable '{variable}' is unavailable.");
                start.Environment.Remove(variable);
                start.ArgumentList.Add("/p");
                start.ArgumentList.Add(password);
            }
        }
        if (settings.TimestampUrl is { } timestamp)
        {
            start.ArgumentList.Add("/tr");
            start.ArgumentList.Add(timestamp);
            start.ArgumentList.Add("/td");
            start.ArgumentList.Add("SHA256");
        }
        start.ArgumentList.Add(file);
        log?.Report($"Signing {Path.GetExtension(file)}.");
        using var process = Process.Start(start) ?? throw new IOException("SignTool could not be started.");
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            string message = (output.GetAwaiter().GetResult() + errors.GetAwaiter().GetResult()).Trim();
            if (!string.IsNullOrEmpty(password))
                message = message.Replace(password, "[redacted]", StringComparison.Ordinal);
            throw new IOException($"SignTool failed (exit code {process.ExitCode}). {message}");
        }
    }
}
