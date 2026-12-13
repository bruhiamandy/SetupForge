using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Forge.Core;
using Forge.Core.Msi;

string sample = Path.Combine(AppContext.BaseDirectory, "Sample");
string samplePath = Path.Combine(sample, "FieldNotes.sfproj");
string fixture = Directory.CreateTempSubdirectory("forge-test-").FullName;
try
{
    var project = ProjectFile.Load(samplePath);
    string json = ProjectFile.Serialize(project);
    Require(json == ProjectFile.Serialize(ProjectFile.Parse(json)), "JSON round trip changed the project.");
    Require(ProjectValidator.Validate(project, sample).Count == 0, "Sample validation failed.");
    var file = project.Features[0].Components[0].Files[0];
    string source = file.Source;
    file.Source = "../notes.txt";
    Require(ProjectValidator.Validate(project, sample).Any(issue => issue.Location.EndsWith("/Notes", StringComparison.Ordinal)),
        "A traversing source was accepted.");
    file.Source = source;

    string package = InstallerBuild.Build(project, sample, Path.Combine(fixture, "FieldNotes.msi"));
    Require(File.Exists(package) && new FileInfo(package).Length > 0, "No MSI was built.");
    string[] tables = ["Property", "Directory", "Component", "Feature", "FeatureComponents", "File", "Media",
        "InstallExecuteSequence", "Registry", "Shortcut", "Environment", "RemoveFile", "Upgrade", "LaunchCondition",
        "Dialog", "InstallUISequence", "CustomAction", "MsiEmbeddedUI"];
    string dump;
    using (var database = new MsiDatabase(package, create: false))
    {
        dump = string.Join("\n", tables.Select(Dump));
        string Dump(string table)
        {
            database.Export(table, fixture);
            string[] lines = File.ReadAllLines(Path.Combine(fixture, table + ".idt"));
            return string.Join("\n", lines.Take(3).Concat(lines.Skip(3).Select(line => line.TrimEnd('\t')).Order(StringComparer.Ordinal))) + "\n";
        }
    }
    if (args is ["--dump"])
        Console.Write(dump);
    else
    {
        string expected = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Tables.snapshot")).Replace("\r\n", "\n");
        Require(dump == expected, "The MSI table snapshot differs. Run Tests --dump to inspect the actual tables.");
        File.WriteAllText(Path.Combine(fixture, "license.rtf"), @"{\rtf1\ansi Example license}");
        project.SetupUi = new SetupUi { Sequence = DialogSequence.Guided, LicenseFile = Path.Combine(fixture, "license.rtf"),
            WelcomeText = "Welcome to Field Notes testing." };
        string guided = InstallerBuild.Build(project, sample, Path.Combine(fixture, "Guided.msi"));
        using (var database = new MsiDatabase(guided, create: false))
        {
            foreach (string table in new[] { "Dialog", "Control", "ControlEvent", "ControlCondition", "EventMapping", "InstallUISequence" })
                database.Export(table, fixture);
        }
        var dialogs = File.ReadAllLines(Path.Combine(fixture, "Dialog.idt")).Skip(3).Select(line => line.Split('\t')[0]);
        Require(dialogs.ToHashSet().SetEquals(["Welcome", "License", "Folder", "Ready", "Progress", "Finish"]),
            "The guided installer has an unexpected dialog sequence.");
        string controls = File.ReadAllText(Path.Combine(fixture, "Control.idt"));
        Require(controls.Contains("Welcome to Field Notes testing.", StringComparison.Ordinal)
            && controls.Contains(@"\rtf1\ansi Example license", StringComparison.Ordinal),
            "The authored dialog copy or license was not included.");
        VerifyCabinet(package, sample, fixture);
        TestProduction(project, sample, fixture);
        TestHardening(fixture, samplePath);
        Console.WriteLine("PASS project round trip, validation, sample MSI snapshot, guided dialogs, production packaging and hardening");
    }

    return 0;
}
finally
{
    Directory.Delete(fixture, recursive: true);
}

static void Require(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}

static void TestProduction(SetupProject project, string sample, string fixture)
{
    string executable = Path.Combine(fixture, "worker.exe");
    File.Copy(System.Environment.ProcessPath!, executable);
    string script = Path.Combine(fixture, "configure.ps1");
    File.WriteAllText(script, "exit 0");
    project.Product.Scope = InstallScope.PerMachine;
    project.SetupUi.Language = "es-ES";
    project.SetupUi.WelcomeText = null;
    project.Features[0].Components[0].Files.AddRange([
        new PayloadFile { Id = "Worker", Source = executable },
        new PayloadFile { Id = "Configure", Source = script }
    ]);
    project.Production.MinimumWindowsBuild = 19041;
    project.Production.Bitness = RequiredBitness.X64;
    project.Production.Services.Add(new() { Name = "FieldNotesWorker", File = "Worker" });
    project.Production.Actions.Add(new() { Id = "Configure", File = "Configure", Kind = InstallerActionKind.PowerShell,
        RollbackFile = "Configure", Condition = "NOT Installed" });
    project.Production.Associations.Add(new() { Extension = "sfnotes", ProgId = "FieldNotes.Document",
        Description = "Field Notes document", File = "Worker" });
    var signer = ReleaseSigning.FindTool("signtool.exe");
    if (signer is not null)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=Forge Test Fixture", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.3") }, false));
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddMinutes(30));
        const string variable = "FORGE_TEST_PFX_PASSWORD";
        string password = Guid.NewGuid().ToString("N");
        string pfx = Path.Combine(fixture, "test.pfx");
        File.WriteAllBytes(pfx, certificate.Export(X509ContentType.Pfx, password));
        System.Environment.SetEnvironmentVariable(variable, password);
        try
        {
            project.Production.Signing = new SigningSettings { PfxPath = pfx, PasswordEnvironmentVariable = variable };
            VerifyProductionBuild();
        }
        finally
        {
            System.Environment.SetEnvironmentVariable(variable, null);
        }
    }
    else
    {
        Console.WriteLine("SignTool unavailable. Testing an unsigned setup bundle.");
        VerifyProductionBuild();
    }

    void VerifyProductionBuild()
    {
        project.Production.BuildExecutable = true;
        project.Production.Prerequisites.Add(new() { Name = "Example prerequisite", Installer = executable,
            Kind = PrerequisiteKind.Executable, Arguments = "--test", Elevate = false });
        string output = InstallerBuild.Build(project, sample, Path.Combine(fixture, "Production.msi"));
        Require(Path.GetExtension(output) == ".exe", "The production build produced the wrong artifact type.");
        string extractedMsi = Path.Combine(fixture, "Extracted.msi");
        using (var bundle = File.OpenRead(output))
        {
            var index = BundleArchive.Read(bundle);
            var step = index.Steps.Single();
            Require(index.Product == project.Product.Name && index.Ui.Title.StartsWith("Instalación", StringComparison.Ordinal) && step.Arguments == "--test", "The bootstrapper index lost project settings.");
            BundleArchive.Extract(bundle, extractedMsi, index.MsiOffset, index.MsiLength);
        }
        using (var launch = Process.Start(new ProcessStartInfo(output, "--verify-bundle") { UseShellExecute = false })!)
        {
            Require(launch.WaitForExit(15000), "The native bootstrapper did not finish its verification mode.");
            Require(launch.ExitCode == 0, $"The native bootstrapper could not read its bundle (exit {launch.ExitCode}).");
        }

        using var database = new MsiDatabase(extractedMsi, create: false);
        foreach (string table in new[] { "Property", "Dialog", "CustomAction", "ServiceInstall", "ServiceControl", "LaunchCondition", "Registry" })
            database.Export(table, fixture);
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Require(File.ReadAllText(Path.Combine(fixture, "Property.idt")).Contains("ProductLanguage\t3082", StringComparison.Ordinal),
            "The Spanish MSI product language was not set.");
        Require(File.ReadAllText(Path.Combine(fixture, "Dialog.idt"), Encoding.GetEncoding(1252)).Contains("Instalación", StringComparison.Ordinal),
            "The Spanish MSI dialog text did not round-trip.");
        Require(File.ReadAllText(Path.Combine(fixture, "CustomAction.idt")).Contains("SF_RB_Configure", StringComparison.Ordinal),
            "The rollback action is missing.");
        Require(File.ReadAllText(Path.Combine(fixture, "ServiceControl.idt")).Contains("FieldNotesWorker", StringComparison.Ordinal),
            "The service removal record is missing.");
        Require(File.ReadAllText(Path.Combine(fixture, "LaunchCondition.idt")).Contains("WindowsBuild >= 19041", StringComparison.Ordinal),
            "The Windows requirement is missing.");
        Require(File.ReadAllText(Path.Combine(fixture, "Registry.idt")).Contains("OpenWithProgids", StringComparison.Ordinal),
            "The file association is missing.");
    }
}

static void VerifyCabinet(string package, string sample, string fixture)
{
    string cabinet = Path.Combine(fixture, "payload.cab");
    string expanded = Directory.CreateDirectory(Path.Combine(fixture, "expanded")).FullName;
    using (var database = new MsiDatabase(package, create: false))
    using (var output = File.Create(cabinet))
        database.CopyStream("payload.cab", output);

    var start = new ProcessStartInfo(Path.Combine(System.Environment.SystemDirectory, "expand.exe"))
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
    start.ArgumentList.Add(cabinet);
    start.ArgumentList.Add("-F:Notes");
    start.ArgumentList.Add("-R");
    start.ArgumentList.Add(expanded);
    using var expand = Process.Start(start)!;
    var outputText = expand.StandardOutput.ReadToEndAsync();
    var errorText = expand.StandardError.ReadToEndAsync();
    string extracted = Path.Combine(expanded, "Notes");
    Require(expand.WaitForExit(15000) && expand.ExitCode == 0 && File.Exists(extracted),
        expand.HasExited ? $"Windows could not expand the MSI cabinet. {outputText.GetAwaiter().GetResult()} {errorText.GetAwaiter().GetResult()}"
            : "Expanding the MSI cabinet timed out.");
    Require(File.ReadAllBytes(extracted).SequenceEqual(File.ReadAllBytes(Path.Combine(sample, "notes.txt"))),
        "The compressed MSI payload differs from the original.");
}

static void TestHardening(string fixture, string samplePath)
{
    var project = ProjectFile.Load(samplePath);
    string path = Path.Combine(fixture, "Saved.sfproj");
    ProjectFile.Save(path, project);
    string original = File.ReadAllText(path);
    project.Product.Name = "A revised product";
    using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
    {
        try
        {
            ProjectFile.Save(path, project);
            throw new InvalidOperationException("Replacing a locked project unexpectedly succeeded.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Require(File.ReadAllText(path) == original, "A failed save changed the original file.");
        }
    }
    ProjectFile.Save(path, project);
    Require(ProjectFile.Load(path).Product.Name == project.Product.Name, "The atomic replacement lost project changes.");
    Require(!Directory.EnumerateFiles(fixture, "*.sfproj.tmp").Any(), "Project save left temporary files behind.");

    var files = project.Features[0].Components[0].Files;
    files[0].Source = "notes.txt:alternate";
    project.Product.Name = "Unsupported \U0001F4E6";
    var rejected = ProjectValidator.Validate(project, fixture);
    Require(rejected.Any(issue => issue.Location.EndsWith("/Notes", StringComparison.Ordinal))
        && rejected.Any(issue => issue.Location == "general/name"), "Path or MSI code-page validation accepted invalid data.");

    project = new SetupProject { Features = [new Feature { Components = [new Component { Directory = "Long payload names" }] }] };
    string source = Directory.CreateDirectory(Path.Combine(fixture, "large-source")).FullName;
    const int count = 10_000;
    var watch = Stopwatch.StartNew();
    for (int i = 0; i < count; i++)
    {
        string name = $"Long payload file {i:D5}.txt";
        File.WriteAllText(Path.Combine(source, name), "payload");
        project.Features[0].Components[0].Files.Add(new() { Id = $"File_{i:D5}", Source = Path.Combine("large-source", name) });
    }
    ProjectFile.Save(path, project);
    project = ProjectFile.Load(path);
    string package = InstallerBuild.Build(project, fixture, Path.Combine(fixture, "Large.msi"));
    using var database = new MsiDatabase(package, create: false);
    database.Export("File", fixture);
    var fileRows = File.ReadLines(Path.Combine(fixture, "File.idt")).Skip(3).ToArray();
    Require(fileRows.Length == count, "The MSI lost payload files in a large project.");
    var names = fileRows.Select(row => row.Split('\t')[2].Split('|')[0]).ToHashSet(StringComparer.OrdinalIgnoreCase);
    Require(names.Count == count && names.All(name => Path.GetFileNameWithoutExtension(name).Length <= 8 && Path.GetExtension(name).Length <= 4),
        "Short file names are invalid or collide in a large project.");
    Console.WriteLine($"PASS 10,000 files authored, saved, reopened and built in {watch.Elapsed.TotalSeconds:F1} seconds");
}
