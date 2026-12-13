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
        "InstallExecuteSequence", "Registry", "Shortcut", "Environment", "Upgrade", "LaunchCondition"];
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
        Console.WriteLine("PASS project round trip, validation, sample build and MSI table snapshot");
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
