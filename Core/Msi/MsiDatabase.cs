using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Forge.Core.Msi;

internal sealed class MsiHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    private MsiHandle() : base(true) { }

    [DllImport("msi.dll", ExactSpelling = true)]
    private static extern uint MsiCloseHandle(nint handle);

    protected override bool ReleaseHandle() => MsiCloseHandle(handle) == 0;
}

internal sealed class MsiDatabase : IDisposable
{
    private readonly MsiHandle handle;
    internal sealed record StreamFile(string Path);

    internal MsiDatabase(string path, bool create)
    {
        Check(Native.MsiOpenDatabaseW(path, create ? 3 : 0, out handle), $"Open MSI '{path}'");
    }

    internal void Execute(string sql)
    {
        using var view = OpenView(sql);
        Check(Native.MsiViewExecute(view, 0), sql);
    }

    internal void Create(string table, string definition, IEnumerable<object?[]> rows)
    {
        Execute($"CREATE TABLE `{table}` ({definition})");
        Insert(table, rows);
    }

    internal void Insert(string table, IEnumerable<object?[]> rows)
    {
        using var view = OpenView($"SELECT * FROM `{table}`");
        Check(Native.MsiViewExecute(view, 0), $"Read {table}");
        foreach (var row in rows)
        {
            using var record = Native.MsiCreateRecord((uint)row.Length);
            for (int i = 0; i < row.Length; i++)
            {
                uint field = (uint)i + 1;
                uint result = row[i] switch
                {
                    null => 0,
                    int value => Native.MsiRecordSetInteger(record, field, value),
                    string value => Native.MsiRecordSetStringW(record, field, value),
                    StreamFile value => Native.MsiRecordSetStreamW(record, field, value.Path),
                    _ => throw new ArgumentException($"Unsupported value in {table} field {field}.")
                };
                Check(result, $"Set {table} field {field}");
            }
            Check(Native.MsiViewModify(view, 1, record), $"Insert into {table} ({row[0]})");
        }
    }

    private MsiHandle OpenView(string sql)
    {
        Check(Native.MsiDatabaseOpenViewW(handle, sql, out var view), sql);
        return view;
    }

    internal void Export(string table, string directory) =>
        Check(Native.MsiDatabaseExportW(handle, table, directory, table + ".idt"), $"Export {table}");

    internal void CopyStream(string name, Stream destination)
    {
        using var view = OpenView("SELECT `Data` FROM `_Streams` WHERE `Name` = ?");
        using var parameter = Native.MsiCreateRecord(1);
        Check(Native.MsiRecordSetStringW(parameter, 1, name), "Set MSI stream name");
        Check(Native.MsiViewExecuteWithRecord(view, parameter), "Read MSI streams");
        Check(Native.MsiViewFetch(view, out var record), $"Find MSI stream '{name}'");
        using (record)
        {
            byte[] buffer = new byte[128 * 1024];
            while (true)
            {
                uint size = (uint)buffer.Length;
                Check(Native.MsiRecordReadStream(record, 1, buffer, ref size), $"Read MSI stream '{name}'");
                if (size == 0)
                    return;
                destination.Write(buffer.AsSpan(0, (int)size));
            }
        }
    }

    internal void SetCodePage(string directory, int codePage)
    {
        const string file = "CodePage.idt";
        File.WriteAllText(Path.Combine(directory, file), $"\r\n\r\n{codePage}\t_ForceCodepage\r\n", Encoding.ASCII);
        Check(Native.MsiDatabaseImportW(handle, directory, file), "Set MSI code page");
    }

    internal void SetSummary(Product product, int language, int codePage, bool winUi)
    {
        Check(Native.MsiGetSummaryInformationW(handle, null, 10, out var summary), "Open MSI summary");
        using (summary)
        {
            Number(1, codePage, 2);
            Text(2, "Installation Database");
            Text(3, product.Name);
            Text(4, product.Manufacturer);
            Text(7, $"{(winUi ? "x64" : "Intel")};{language}");
            Text(9, Guid.NewGuid().ToString("B").ToUpperInvariant());
            Number(14, winUi ? 500 : 200);
            Number(15, product.Scope == InstallScope.PerUser ? 10 : 2);
            Number(19, 2);
            Check(Native.MsiSummaryInfoPersist(summary), "Persist MSI summary");
        }

        void Number(uint field, int value, uint type = 3) =>
            Check(Native.MsiSummaryInfoSetPropertyW(summary, field, type, value, 0, null), $"Set summary field {field}");
        void Text(uint field, string value) =>
            Check(Native.MsiSummaryInfoSetPropertyW(summary, field, 30, 0, 0, value), $"Set summary field {field}");
    }

    internal void Commit() => Check(Native.MsiDatabaseCommit(handle), "Commit MSI");

    public void Dispose() => handle.Dispose();

    private static void Check(uint result, string operation)
    {
        if (result != 0)
            throw new IOException($"{operation} failed (Windows Installer error {result}).");
    }

    internal static (string? Version, string? Language) FileVersion(string path)
    {
        var version = new StringBuilder(64);
        var language = new StringBuilder(40);
        uint versionLength = (uint)version.Capacity;
        uint languageLength = (uint)language.Capacity;
        return Native.MsiGetFileVersionW(path, version, ref versionLength, language, ref languageLength) == 0
            ? (version.Length == 0 ? null : version.ToString(), language.Length == 0 ? null : language.ToString())
            : (null, null);
    }

    private static class Native
    {
        [DllImport("msi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        internal static extern uint MsiOpenDatabaseW(string path, nint mode, out MsiHandle database);

        [DllImport("msi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        internal static extern uint MsiDatabaseOpenViewW(MsiHandle database, string sql, out MsiHandle view);

        [DllImport("msi.dll", ExactSpelling = true)]
        internal static extern uint MsiViewExecute(MsiHandle view, nint record);

        [DllImport("msi.dll", ExactSpelling = true, EntryPoint = "MsiViewExecute")]
        internal static extern uint MsiViewExecuteWithRecord(MsiHandle view, MsiHandle record);

        [DllImport("msi.dll", ExactSpelling = true)]
        internal static extern uint MsiViewFetch(MsiHandle view, out MsiHandle record);

        [DllImport("msi.dll", ExactSpelling = true)]
        internal static extern uint MsiRecordReadStream(MsiHandle record, uint field, [Out] byte[] buffer, ref uint size);

        [DllImport("msi.dll", ExactSpelling = true)]
        internal static extern uint MsiViewModify(MsiHandle view, int mode, MsiHandle record);

        [DllImport("msi.dll", ExactSpelling = true)]
        internal static extern MsiHandle MsiCreateRecord(uint fields);

        [DllImport("msi.dll", ExactSpelling = true)]
        internal static extern uint MsiRecordSetInteger(MsiHandle record, uint field, int value);

        [DllImport("msi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        internal static extern uint MsiRecordSetStringW(MsiHandle record, uint field, string value);

        [DllImport("msi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        internal static extern uint MsiRecordSetStreamW(MsiHandle record, uint field, string path);

        [DllImport("msi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        internal static extern uint MsiDatabaseExportW(MsiHandle database, string table, string folder, string file);

        [DllImport("msi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        internal static extern uint MsiDatabaseImportW(MsiHandle database, string folder, string file);

        [DllImport("msi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        internal static extern uint MsiGetSummaryInformationW(MsiHandle database, string? path, uint fields, out MsiHandle summary);

        [DllImport("msi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        internal static extern uint MsiSummaryInfoSetPropertyW(MsiHandle summary, uint field, uint type, int integer, nint time, string? value);

        [DllImport("msi.dll", ExactSpelling = true)]
        internal static extern uint MsiSummaryInfoPersist(MsiHandle summary);

        [DllImport("msi.dll", ExactSpelling = true)]
        internal static extern uint MsiDatabaseCommit(MsiHandle database);

        [DllImport("msi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        internal static extern uint MsiGetFileVersionW(string path, StringBuilder version, ref uint versionLength, StringBuilder language, ref uint languageLength);
    }
}
