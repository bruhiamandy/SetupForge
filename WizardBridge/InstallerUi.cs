using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Forge.Wizard;
using Microsoft.Win32;

[SupportedOSPlatform("windows")]
internal static class InstallerUi
{
    private static Process? wizard;
    private static BinaryWriter? messages;
    private static string productCode = "";
    private static string error = "";
    private static int result = 1603;
    private static bool completeSent;

    [UnmanagedCallersOnly(EntryPoint = "InitializeEmbeddedUI")]
    internal static unsafe int Initialize(uint installer, char* resourcePath, uint* uiLevel)
    {
        try
        {
            const uint PinModuleFromAddress = 0x5;
            if (GetModuleHandleExW(PinModuleFromAddress, (nint)(delegate* unmanaged<uint, char*, uint*, int>)&Initialize, out _) == 0)
                return 1603;

            if ((*uiLevel & 7) != 5 || HasExplicitOperation(installer))
                return 0;

            string directory = new(resourcePath);
            productCode = Property(installer, "ProductCode");
            bool installed = Property(installer, "Installed").Length != 0;
            string previous = installed ? productCode : FindPreviousProduct(installer);
            var (folder, folderHint, desktop, startMenu) = InitialOptions(installer, previous);
            error = "";
            result = 1603;
            completeSent = false;
            var start = new ProcessStartInfo(Path.Combine(directory, WizardContract.Executable))
            {
                WorkingDirectory = directory,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true
            };
            wizard = Process.Start(start) ?? throw new IOException("The installer wizard could not start.");
            messages = new BinaryWriter(wizard.StandardInput.BaseStream, Encoding.UTF8, leaveOpen: true);
            messages.Write(installed);
            messages.Write(folder);
            messages.Write(folderHint);
            messages.Write(desktop);
            messages.Write(startMenu);
            messages.Flush();

            using var reply = new BinaryReader(wizard.StandardOutput.BaseStream, Encoding.UTF8, leaveOpen: true);
            byte choice = reply.ReadByte();
            if (choice == WizardContract.Cancel)
            {
                CloseWizard();
                return 1602;
            }
            switch (choice)
            {
                case WizardContract.Install when !installed:
                    string path = reply.ReadString();
                    if (!Path.IsPathFullyQualified(path) || path.Length > 240)
                        throw new InvalidDataException("The selected installation folder is invalid.");
                    SetProperty(installer, WizardContract.InstallDirectory, path);
                    SetProperty(installer, WizardContract.DesktopProperty, reply.ReadBoolean() ? "1" : "0");
                    SetProperty(installer, WizardContract.StartMenuProperty, reply.ReadBoolean() ? "1" : "0");
                    break;
                case WizardContract.Repair when installed:
                    SetMaintenanceFolder();
                    SetProperty(installer, "REINSTALLMODE", "amus");
                    SetProperty(installer, "REINSTALL", "ALL");
                    break;
                case WizardContract.Remove when installed:
                    SetMaintenanceFolder();
                    SetProperty(installer, "REMOVE", "ALL");
                    break;
                default:
                    throw new InvalidDataException("Invalid installer wizard response.");
            }

            *uiLevel = 2;
            return 0;

            void SetMaintenanceFolder()
            {
                if (folder.Length != 0)
                    SetProperty(installer, WizardContract.InstallDirectory, folder);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or InvalidOperationException
            or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            Complete(1603, ex.Message);
            CloseWizard();
            return 1603;
        }
    }

    private static bool HasExplicitOperation(uint installer) =>
        Property(installer, "REMOVE").Length != 0 || Property(installer, "REINSTALL").Length != 0
        || Property(installer, "ADDLOCAL").Length != 0 || Property(installer, "ADDSOURCE").Length != 0
        || Property(installer, "ADVERTISE").Length != 0;

    private static string FindPreviousProduct(uint installer)
    {
        if (!Version.TryParse(Property(installer, "ProductVersion"), out var version))
            return "";
        string upgradeCode = Property(installer, "UpgradeCode");
        var product = new StringBuilder(39);
        Version? newestPrevious = null;
        string previous = "";
        for (uint index = 0; MsiEnumRelatedProductsW(upgradeCode, 0, index, product) == 0; index++)
        {
            string code = product.ToString();
            if (Version.TryParse(ProductInfo(code, "VersionString"), out var candidate)
                && candidate < version && (newestPrevious is null || candidate > newestPrevious))
            {
                newestPrevious = candidate;
                previous = code;
            }
        }
        return previous;
    }

    private static (string Folder, string Hint, bool Desktop, bool StartMenu) InitialOptions(uint installer, string previous)
    {
        string folder = ReadOption(WizardContract.InstallDirectory, "INSTALLFOLDER");
        string desktop = ReadOption(WizardContract.DesktopProperty, "CREATEDESKTOP");
        string startMenu = ReadOption(WizardContract.StartMenuProperty, "CREATESTARTMENU");
        string stateKey = Property(installer, WizardContract.UpgradeStateKey);

        if (previous.Length != 0 && stateKey.Length != 0)
        {
            var hive = Property(installer, "ALLUSERS") == "1" ? RegistryHive.LocalMachine : RegistryHive.CurrentUser;
            using var registry = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
            using var state = registry.OpenSubKey(stateKey);
            if (folder.Length == 0)
                folder = state?.GetValue("InstallFolder") as string ?? "";
            if (desktop.Length == 0)
                desktop = state?.GetValue("DesktopShortcut") is 1 ? "1" : "0";
            if (startMenu.Length == 0)
                startMenu = state?.GetValue("StartMenuShortcut") is 1 ? "1" : "0";
        }
        if (folder.Length == 0 && previous.Length != 0)
            folder = ProductInfo(previous, "InstallLocation");

        string hint = "";
        string legacyComponent = Property(installer, WizardContract.LegacyComponent);
        if (folder.Length == 0 && previous.Length != 0 && legacyComponent.Length != 0)
        {
            var path = new StringBuilder(1024);
            uint capacity = (uint)path.Capacity;
            if (MsiGetComponentPathW(previous, legacyComponent, path, ref capacity) == 3)
                hint = Path.GetDirectoryName(path.ToString()) ?? "";
        }
        return (folder, hint, desktop == "1", startMenu == "1" || (stateKey.Length != 0 && startMenu.Length == 0));

        string ReadOption(string property, string legacy)
        {
            string value = Property(installer, property);
            return value.Length != 0 ? value : Property(installer, legacy);
        }
    }

    private static string ProductInfo(string product, string property)
    {
        var value = new StringBuilder(1024);
        uint size = (uint)value.Capacity;
        return MsiGetProductInfoW(product, property, value, ref size) == 0 ? value.ToString() : "";
    }

    private static void SetProperty(uint installer, string name, string value)
    {
        if (MsiSetPropertyW(installer, name, value) != 0)
            throw new InvalidDataException($"The installer could not set {name}.");
    }

    [UnmanagedCallersOnly(EntryPoint = "RestoreInstallFolder")]
    internal static unsafe int RestoreInstallFolder(uint installer)
    {
        const uint PinModuleFromAddress = 0x5;
        if (GetModuleHandleExW(PinModuleFromAddress, (nint)(delegate* unmanaged<uint, int>)&RestoreInstallFolder, out _) == 0)
            return 1603;

        string folder = ProductInfo(Property(installer, "ProductCode"), "InstallLocation");
        return folder.Length != 0 && Path.IsPathFullyQualified(folder)
            ? (int)MsiSetPropertyW(installer, WizardContract.InstallDirectory, folder)
            : 0;
    }

    [UnmanagedCallersOnly(EntryPoint = "EmbeddedUIHandler")]
    internal static int Message(uint message, uint record)
    {
        if (messages is null)
            return 0;

        try
        {
            switch (message & 0xFF000000)
            {
                case 0x00000000:
                case 0x01000000:
                    var text = new StringBuilder(2048);
                    uint length = (uint)text.Capacity;
                    if (MsiFormatRecordW(0, record, text, ref length) == 0)
                        error = text.ToString();
                    return 1;
                case 0x1B000000:
                    if (string.Equals(RecordString(record, 2), productCode, StringComparison.OrdinalIgnoreCase))
                    {
                        // INSTALLEND uses the installer action status rather than the process exit code.
                        result = MsiRecordGetInteger(record, 3) switch
                        {
                            1 or 5 => 0,
                            2 => 1602,
                            3 => 1603,
                            4 => 1604,
                            6 => 1609,
                            0 or 7 => 1626,
                            8 => 1618,
                            int status when status >= 1600 => status,
                            _ => 1603
                        };
                        Complete(result, error);
                    }
                    break;
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            return 0;
        }

        return 0;
    }

    [UnmanagedCallersOnly(EntryPoint = "ShutdownEmbeddedUI")]
    internal static int Shutdown()
    {
        Complete(result, error);
        CloseWizard();
        return 0;
    }

    private static void Complete(int status, string message)
    {
        if (completeSent || messages is null)
            return;
        try
        {
            messages.Write(WizardContract.Complete);
            messages.Write(status);
            messages.Write(message);
            messages.Flush();
            completeSent = true;
        }
        catch (IOException) { }
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern int GetModuleHandleExW(uint flags, nint address, out nint module);

    private static void CloseWizard()
    {
        try
        {
            if (wizard is not null)
            {
                wizard.StandardInput.Close();
                wizard.WaitForExit();
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { }
        finally
        {
            messages = null;
            wizard?.Dispose();
            wizard = null;
        }
    }

    private static string Property(uint installer, string name)
    {
        var value = new StringBuilder(1024);
        uint size = (uint)value.Capacity;
        return MsiGetPropertyW(installer, name, value, ref size) == 0 ? value.ToString() : "";
    }

    private static string RecordString(uint record, uint field)
    {
        var value = new StringBuilder(256);
        uint size = (uint)value.Capacity;
        return MsiRecordGetStringW(record, field, value, ref size) == 0 ? value.ToString() : "";
    }

    [DllImport("msi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint MsiGetPropertyW(uint installer, string name, StringBuilder value, ref uint length);

    [DllImport("msi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint MsiSetPropertyW(uint installer, string name, string value);

    [DllImport("msi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint MsiEnumRelatedProductsW(string upgradeCode, uint reserved, uint index, StringBuilder product);

    [DllImport("msi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint MsiGetProductInfoW(string product, string property, StringBuilder value, ref uint length);

    [DllImport("msi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int MsiGetComponentPathW(string product, string component, StringBuilder value, ref uint length);

    [DllImport("msi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint MsiFormatRecordW(uint installer, uint record, StringBuilder value, ref uint length);

    [DllImport("msi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint MsiRecordGetStringW(uint record, uint field, StringBuilder value, ref uint length);

    [DllImport("msi.dll", ExactSpelling = true)]
    private static extern int MsiRecordGetInteger(uint record, uint field);
}
