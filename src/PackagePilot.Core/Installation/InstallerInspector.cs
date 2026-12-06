// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Reflection;
using System.Text;

namespace PackagePilot.Core.Installation;

/// <summary>What could be learned about an installer file without running it.</summary>
public sealed record InstallerInfo(
    InstallerKind Kind,
    InstallerFramework Framework,
    string? ProductName,
    string? ProductVersion,
    string? Publisher,
    string? MsiProductCode,
    string SuggestedArguments)
{
    public string FrameworkDescription => Framework switch
    {
        InstallerFramework.Msi => "Windows Installer (MSI)",
        InstallerFramework.Nsis => "NSIS installer",
        InstallerFramework.InnoSetup => "Inno Setup installer",
        InstallerFramework.InstallShield => "InstallShield installer",
        InstallerFramework.WixBurn => "WiX bundle (Burn)",
        _ => Kind switch
        {
            InstallerKind.PowerShell => "PowerShell script",
            InstallerKind.Batch => "Batch file",
            _ => "Setup program (type not recognised)",
        },
    };
}

/// <summary>
/// Inspects an installer: version resource, setup technology (from well-known markers in the first part of the file)
/// and, for MSI packages, the Property table through the Windows Installer automation interface. Never runs it.
/// </summary>
public static class InstallerInspector
{
    private const int ScanBytes = 4 * 1024 * 1024;

    public static readonly IReadOnlyList<string> SupportedExtensions = [".exe", ".msi", ".ps1", ".cmd", ".bat"];

    public static InstallerKind? KindFromPath(string path) => Path.GetExtension(path).ToUpperInvariant() switch
    {
        ".MSI" => InstallerKind.Msi,
        ".EXE" => InstallerKind.Exe,
        ".PS1" => InstallerKind.PowerShell,
        ".CMD" or ".BAT" => InstallerKind.Batch,
        _ => null,
    };

    public static string SuggestedArguments(InstallerFramework framework) => framework switch
    {
        InstallerFramework.Msi => "/qn /norestart",
        InstallerFramework.Nsis => "/S",
        InstallerFramework.InnoSetup => "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-",
        InstallerFramework.InstallShield => "/s /v\"/qn /norestart\"",
        InstallerFramework.WixBurn => "/quiet /norestart",
        _ => string.Empty,
    };

    public static InstallerInfo Inspect(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var kind = KindFromPath(path) ?? throw new ArgumentException("Unsupported installer type.", nameof(path));

        if (kind == InstallerKind.Msi)
        {
            var properties = ReadMsiProperties(path);
            properties.TryGetValue("ProductName", out var name);
            properties.TryGetValue("ProductVersion", out var version);
            properties.TryGetValue("Manufacturer", out var publisher);
            properties.TryGetValue("ProductCode", out var code);
            return new InstallerInfo(kind, InstallerFramework.Msi, name, version, publisher, code, SuggestedArguments(InstallerFramework.Msi));
        }

        if (kind != InstallerKind.Exe)
        {
            return new InstallerInfo(kind, InstallerFramework.Unknown, Path.GetFileNameWithoutExtension(path), null, null, null, string.Empty);
        }

        var info = FileVersionInfo.GetVersionInfo(path);
        var framework = DetectFramework(path);
        return new InstallerInfo(
            kind,
            framework,
            Clean(info.ProductName),
            Clean(info.ProductVersion) ?? Clean(info.FileVersion),
            Clean(info.CompanyName),
            null,
            SuggestedArguments(framework));
    }

    internal static InstallerFramework DetectFramework(string path)
    {
        var buffer = new byte[ScanBytes];
        int read;
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        }

        var text = Encoding.Latin1.GetString(buffer, 0, read);
        if (text.Contains(".wixburn", StringComparison.Ordinal))
        {
            return InstallerFramework.WixBurn;
        }

        if (text.Contains("Inno Setup", StringComparison.Ordinal))
        {
            return InstallerFramework.InnoSetup;
        }

        if (text.Contains("Nullsoft", StringComparison.Ordinal) || text.Contains("NSIS Error", StringComparison.Ordinal))
        {
            return InstallerFramework.Nsis;
        }

        return text.Contains("InstallShield", StringComparison.Ordinal) ? InstallerFramework.InstallShield : InstallerFramework.Unknown;
    }

    /// <summary>Reads ProductName, ProductVersion, Manufacturer and ProductCode from an MSI (read-only).</summary>
    internal static Dictionary<string, string> ReadMsiProperties(string path)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var installerType = Type.GetTypeFromProgID("WindowsInstaller.Installer");
        if (installerType is null)
        {
            return result;
        }

        object? installer = null;
        object? database = null;
        try
        {
            installer = Activator.CreateInstance(installerType);
            database = installerType.InvokeMember("OpenDatabase", BindingFlags.InvokeMethod, null, installer, [path, 0], System.Globalization.CultureInfo.InvariantCulture);
            foreach (var property in new[] { "ProductName", "ProductVersion", "Manufacturer", "ProductCode" })
            {
                var view = database!.GetType().InvokeMember("OpenView", BindingFlags.InvokeMethod, null, database,
                    [$"SELECT `Value` FROM `Property` WHERE `Property`='{property}'"], System.Globalization.CultureInfo.InvariantCulture);
                view!.GetType().InvokeMember("Execute", BindingFlags.InvokeMethod, null, view, null, System.Globalization.CultureInfo.InvariantCulture);
                var record = view.GetType().InvokeMember("Fetch", BindingFlags.InvokeMethod, null, view, null, System.Globalization.CultureInfo.InvariantCulture);
                if (record is not null)
                {
                    var value = record.GetType().InvokeMember("StringData", BindingFlags.GetProperty, null, record, [1], System.Globalization.CultureInfo.InvariantCulture) as string;
                    if (!string.IsNullOrWhiteSpace(value))
                    {
                        result[property] = value.Trim();
                    }

                    System.Runtime.InteropServices.Marshal.FinalReleaseComObject(record);
                }

                view.GetType().InvokeMember("Close", BindingFlags.InvokeMethod, null, view, null, System.Globalization.CultureInfo.InvariantCulture);
                System.Runtime.InteropServices.Marshal.FinalReleaseComObject(view);
            }
        }
        catch (Exception ex) when (ex is TargetInvocationException or System.Runtime.InteropServices.COMException or MissingMethodException)
        {
            // Not a readable MSI; the user can fill in the details.
        }
        finally
        {
            if (database is not null)
            {
                System.Runtime.InteropServices.Marshal.FinalReleaseComObject(database);
            }

            if (installer is not null)
            {
                System.Runtime.InteropServices.Marshal.FinalReleaseComObject(installer);
            }
        }

        return result;
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
