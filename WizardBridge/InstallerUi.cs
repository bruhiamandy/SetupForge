using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Forge.Wizard;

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

            if ((*uiLevel & 7) != 5 || Property(installer, "Installed").Length != 0
                || Property(installer, "REMOVE").Length != 0 || Property(installer, "REINSTALL").Length != 0)
                return 0;

            string directory = new(resourcePath);
            productCode = Property(installer, "ProductCode");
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
            messages.Write(Property(installer, WizardContract.InstallDirectory));
            messages.Write(Property(installer, WizardContract.DesktopProperty) == "1");
            messages.Write(Property(installer, WizardContract.StartMenuProperty) == "1");
            messages.Flush();

            using var reply = new BinaryReader(wizard.StandardOutput.BaseStream, Encoding.UTF8, leaveOpen: true);
            byte choice = reply.ReadByte();
            if (choice == WizardContract.Cancel)
            {
                CloseWizard();
                return 1602;
            }
            if (choice != WizardContract.Install)
                throw new InvalidDataException("Invalid installer wizard response.");

            string path = reply.ReadString();
            bool desktop = reply.ReadBoolean();
            bool startMenu = reply.ReadBoolean();
            if (!Path.IsPathFullyQualified(path) || path.Length > 240
                || MsiSetPropertyW(installer, WizardContract.InstallDirectory, path) != 0
                || MsiSetPropertyW(installer, WizardContract.DesktopProperty, desktop ? "1" : "0") != 0
                || MsiSetPropertyW(installer, WizardContract.StartMenuProperty, startMenu ? "1" : "0") != 0)
                throw new InvalidDataException("The selected installation options could not be applied.");

            *uiLevel = 2;
            return 0;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException
            or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            Complete(1603, ex.Message);
            CloseWizard();
            return 1603;
        }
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
    private static extern uint MsiFormatRecordW(uint installer, uint record, StringBuilder value, ref uint length);

    [DllImport("msi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint MsiRecordGetStringW(uint record, uint field, StringBuilder value, ref uint length);

    [DllImport("msi.dll", ExactSpelling = true)]
    private static extern int MsiRecordGetInteger(uint record, uint field);
}
