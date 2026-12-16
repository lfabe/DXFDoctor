using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace Desktop;

internal static class WindowsInstaller
{
    const string UpgradeCode = "{88F17F97-B32A-4080-ABFA-C5703B2F358B}";

    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern uint MsiEnumRelatedProducts(string upgradeCode, uint reserved, uint index, StringBuilder code);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern uint MsiGetProductInfo(string product, string property, StringBuilder value, ref uint length);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern uint MsiOpenDatabase(string file, nint readOnly, out uint db);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern uint MsiDatabaseOpenView(uint db, string query, out uint view);
    [DllImport("msi.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern uint MsiViewExecute(uint view, uint record);
    [DllImport("msi.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern uint MsiViewFetch(uint view, out uint row);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern uint MsiRecordGetString(uint record, uint field, StringBuilder value, ref uint length);
    [DllImport("msi.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern uint MsiCloseHandle(uint handle);

    internal static bool Installed(string root, Version current)
    {
        string standard = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs", "DXF Doctor");
        if (!root.Equals(standard, StringComparison.OrdinalIgnoreCase))
            return false; // A portable copy and a registered installation may coexist.

        using var key = Registry.CurrentUser.OpenSubKey(@"Software\DXFDoctor\Installer");
        StringBuilder code = new(39), version = new(64);
        uint length = (uint)version.Capacity;
        if (key?.GetValue("Payload__") as string != current.ToString() ||
            MsiEnumRelatedProducts(UpgradeCode, 0, 0, code) != 0 ||
            MsiGetProductInfo(code.ToString(), "VersionString", version, ref length) != 0 ||
            version.ToString() != current.ToString() || MsiEnumRelatedProducts(UpgradeCode, 0, 1, code) != 259)
            throw new InvalidDataException("Не удалось подтвердить установку DXF Doctor для текущего пользователя. Восстановите установку через MSI.");
        return true;
    }

    // The pinned MSI identifies the expected installed inventory independently of the destination.
    internal static string ReadExpectedDigest(string path, Version target)
    {
        static InvalidDataException Invalid() => new("Не удалось подтвердить версию и состав установщика DXF Doctor.");
        if (MsiOpenDatabase(path, 0, out uint db) != 0)
            throw Invalid();
        try
        {
            string Get(string name)
            {
                uint row = 0;
                if (MsiDatabaseOpenView(db, $"SELECT `Value` FROM `Property` WHERE `Property`='{name}'", out uint view) != 0)
                    throw Invalid();
                try
                {
                    StringBuilder text = new(256);
                    uint length = (uint)text.Capacity;
                    if (MsiViewExecute(view, 0) != 0 || MsiViewFetch(view, out row) != 0 ||
                        MsiRecordGetString(row, 1, text, ref length) != 0)
                        throw Invalid();
                    return text.ToString();
                }
                finally
                {
                    if (row != 0) MsiCloseHandle(row);
                    MsiCloseHandle(view);
                }
            }

            if (!Get("UpgradeCode").Equals(UpgradeCode, StringComparison.OrdinalIgnoreCase) ||
                Get("ProductName") != "DXF Doctor" || Get("Manufacturer") != "lfabe" ||
                Get("ProductVersion") != target.ToString())
                throw Invalid();
            var digest = Get("DXFDoctorPayloadHash");
            if (digest.Length != 64 || !digest.All(char.IsAsciiHexDigit))
                throw Invalid();
            return digest;
        }
        finally { MsiCloseHandle(db); }
    }

    internal static bool Install(string path)
    {
        ProcessStartInfo start = new(Path.Combine(Environment.SystemDirectory, "msiexec.exe"))
        {
            UseShellExecute = false, WorkingDirectory = Environment.SystemDirectory,
            ArgumentList = { "/i", path, "/passive", "/norestart", "MSIRESTARTMANAGERCONTROL=DisableShutdown" }
        };
        using var installer = Process.Start(start) ?? throw new IOException("Не удалось запустить установщик Windows.");
        installer.WaitForExit();
        return installer.ExitCode switch
        {
            0 => true,
            3010 or 1641 => false, // Never reopen a mixed image pending restart.
            1602 => throw new IOException("Пользователь отменил установку."),
            1618 => throw new IOException("Другой установщик уже работает. Повторите попытку позже."),
            var code => throw new IOException($"Установщик Windows завершился с кодом {code}.")
        };
    }
}
