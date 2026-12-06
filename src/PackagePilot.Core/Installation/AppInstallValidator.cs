// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.RegularExpressions;
using PackagePilot.Core.Models;
using PackagePilot.Core.Validation;

namespace PackagePilot.Core.Installation;

/// <summary>
/// Validates an <see cref="AppInstallDefinition"/>. Everything entered here ends up in a script that runs as SYSTEM on
/// managed devices, so values are checked strictly before any script is generated (the generator also quotes every
/// value as a PowerShell literal).
/// </summary>
public static partial class AppInstallValidator
{
    public const int MaxArgumentsLength = 2048;
    public const int MaxLicenseKeyLength = 1024;

    public static readonly IReadOnlyList<string> Tokens = ["{Package}", "{LogFolder}", "{InstallerLog}", "{LicenseKey}"];

    /// <summary>System tools that a step may run by name, without a path.</summary>
    public static readonly IReadOnlyList<string> AllowedProgramNames =
        ["msiexec.exe", "cmd.exe", "powershell.exe", "reg.exe", "sc.exe", "net.exe", "netsh.exe", "icacls.exe", "regsvr32.exe", "rundll32.exe", "certutil.exe", "schtasks.exe"];

    [GeneratedRegex(@"\{[^{}]*\}")]
    private static partial Regex TokenPattern();

    [GeneratedRegex(@"^[A-Za-z0-9 ._*?\-]+$")]
    private static partial Regex ProcessNamePattern();

    [GeneratedRegex(@"^[^\\/""]+$")]
    private static partial Regex ServiceNamePattern();

    [GeneratedRegex(@"^\{[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}\}$")]
    private static partial Regex ProductCodePattern();

    public static IReadOnlyList<ValidationIssue> Validate(AppInstallDefinition definition, string? outputFolder = null)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var issues = new List<ValidationIssue>();
        void Error(PackageField field, string? message)
        {
            if (message is not null)
            {
                issues.Add(new ValidationIssue(field, ValidationSeverity.Error, message));
            }
        }

        Error(PackageField.Name, PackageValidator.ValidateName(definition.Name));
        Error(PackageField.Version, PackageValidator.ValidateVersion(definition.Version));
        Error(PackageField.Publisher, PackageValidator.ValidatePublisher(definition.Publisher));
        Error(PackageField.Installer, ValidateInstaller(definition));
        Error(PackageField.Installer, ValidateText(definition.InstallerArguments, "Installer arguments", MaxArgumentsLength));
        issues.AddRange(ValidateSupportingItems(definition));

        for (var i = 0; i < definition.BeforeSteps.Count; i++)
        {
            Error(PackageField.BeforeSteps, Prefix($"Before step {i + 1}", ValidateStep(definition.BeforeSteps[i], definition)));
        }

        for (var i = 0; i < definition.AfterSteps.Count; i++)
        {
            Error(PackageField.AfterSteps, Prefix($"After step {i + 1}", ValidateStep(definition.AfterSteps[i], definition)));
        }

        Error(PackageField.ExitCodes, ValidateExitCodes(definition.SuccessExitCodes));
        Error(PackageField.LicenseKey, ValidateText(definition.LicenseKey, "The licence key", MaxLicenseKeyLength));
        if (definition.LicenseKey.Length > 0 && !UsesToken(definition, "{LicenseKey}"))
        {
            issues.Add(new ValidationIssue(PackageField.LicenseKey, ValidationSeverity.Warning,
                "The licence key is not used. Add {LicenseKey} to the installer arguments or to a command."));
        }

        Error(PackageField.Detection, ValidateDetection(definition.Detection));
        Error(PackageField.Uninstall, ValidateUninstall(definition.Uninstall));

        if (outputFolder is not null)
        {
            issues.AddRange(PackageValidator.ValidateOutputFolder(outputFolder, definition.SupportingItems));
        }

        return issues;
    }

    public static string? ValidateInstaller(AppInstallDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (string.IsNullOrWhiteSpace(definition.InstallerPath))
        {
            return "Choose the installer to package.";
        }

        if (InstallerInspector.KindFromPath(definition.InstallerPath) is null)
        {
            return "Choose an .exe, .msi, .ps1, .cmd or .bat installer.";
        }

        if (!File.Exists(definition.InstallerPath))
        {
            return $"'{definition.InstallerPath}' no longer exists.";
        }

        return PackageValidator.IsReparsePoint(definition.InstallerPath)
            ? "The installer is a link. Select the real file."
            : PackageValidator.ValidateSegment(definition.InstallerFileName);
    }

    private static IEnumerable<ValidationIssue> ValidateSupportingItems(AppInstallDefinition definition)
    {
        if (definition.SupportingItems.Count == 0)
        {
            yield break;
        }

        foreach (var issue in PackageValidator.ValidateItems(definition.SupportingItems))
        {
            yield return issue with { Field = PackageField.SupportingFiles };
        }

        if (definition.SupportingItems.Any(i => string.Equals(i.Name, definition.InstallerFileName, StringComparison.OrdinalIgnoreCase)))
        {
            yield return new ValidationIssue(PackageField.SupportingFiles, ValidationSeverity.Error,
                $"A supporting item has the same name as the installer ('{definition.InstallerFileName}').");
        }
    }

    public static string? ValidateStep(InstallStep step, AppInstallDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(step);
        ArgumentNullException.ThrowIfNull(definition);
        var textError = ValidateText(step.Names, "The list", MaxArgumentsLength, allowNewLines: true);
        foreach (var value in new[] { step.Path, step.Arguments, step.Destination })
        {
            textError ??= ValidateText(value, "A value", MaxArgumentsLength);
        }

        if (textError is not null)
        {
            return textError;
        }

        switch (step.Kind)
        {
            case InstallStepKind.StopProcesses:
                return ValidateNames(step.NameList, "process", n => ProcessNamePattern().IsMatch(n), "Use process names such as fabrikam* (letters, numbers, . _ - * ?).");

            case InstallStepKind.StopServices:
            case InstallStepKind.RestartServices:
            case InstallStepKind.StartServices:
                return ValidateNames(step.NameList, "service", n => ServiceNamePattern().IsMatch(n) && n.Length <= 256, "Service names cannot contain \\, / or quotes.");

            case InstallStepKind.UninstallByName:
                return step.NameList.Count == 0 ? "Enter the app name to uninstall, for example Fabrikam or Fabrikam*." : null;

            case InstallStepKind.RunUninstaller:
                return ValidateDevicePath(step.Path, "the uninstaller") ?? ValidateStepExitCodes(step);

            case InstallStepKind.RemoveFolders:
                if (step.NameList.Count == 0)
                {
                    return "Enter at least one folder to remove.";
                }

                foreach (var folder in step.NameList)
                {
                    var error = ValidateRemovableFolder(folder);
                    if (error is not null)
                    {
                        return error;
                    }
                }

                return null;

            case InstallStepKind.RunCommand:
                return ValidateProgram(step.Path, definition) ?? ValidateStepExitCodes(step);

            case InstallStepKind.CopyFiles:
                if (string.IsNullOrWhiteSpace(step.Path))
                {
                    return "Choose the package file or folder to copy.";
                }

                var item = step.Path.Trim();
                var known = item == InstallStep.EntirePackage
                            || definition.SupportingItems.Any(i => string.Equals(i.Name, item, StringComparison.OrdinalIgnoreCase))
                            || string.Equals(definition.InstallerFileName, item, StringComparison.OrdinalIgnoreCase);
                return known ? ValidateDevicePath(step.Destination, "the destination folder") : $"'{item}' is not part of the package.";

            case InstallStepKind.Wait:
                return step.Seconds is < 1 or > 600 ? "Wait between 1 and 600 seconds." : null;

            default:
                return "Unknown step.";
        }
    }

    private static string? ValidateStepExitCodes(InstallStep step) =>
        string.IsNullOrWhiteSpace(step.SuccessExitCodes) ? null : ValidateExitCodes(step.SuccessExitCodes);

    public static string? ValidateDetection(AppDetection detection)
    {
        ArgumentNullException.ThrowIfNull(detection);
        var versionError = ValidateVersionText(detection.MinimumVersion);
        return detection.Kind switch
        {
            DetectionKind.InstalledApp => string.IsNullOrWhiteSpace(detection.DisplayName)
                ? "Enter the installed app's name for detection, for example Fabrikam."
                : ValidateText(detection.DisplayName, "The app name", 256) ?? versionError,
            DetectionKind.File => detection.FilePath.Contains('{', StringComparison.Ordinal)
                ? "Detection runs on its own, so tokens such as {Package} cannot be used. Enter the installed file's path."
                : ValidateDevicePath(detection.FilePath, "the file to detect") ?? versionError,
            DetectionKind.MsiProductCode => ValidateProductCode(detection.ProductCode),
            _ => "Choose a detection method.",
        };
    }

    public static string? ValidateUninstall(AppUninstall uninstall)
    {
        ArgumentNullException.ThrowIfNull(uninstall);
        var processError = ValidateNames(uninstall.StopProcesses.Split(['\r', '\n', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            "process", n => ProcessNamePattern().IsMatch(n), "Use process names such as fabrikam* (letters, numbers, . _ - * ?).", allowEmpty: true);
        if (processError is not null)
        {
            return processError;
        }

        return uninstall.Kind switch
        {
            UninstallKind.InstalledApp => string.IsNullOrWhiteSpace(uninstall.DisplayName)
                ? "Enter the installed app's name to uninstall."
                : ValidateText(uninstall.DisplayName, "The app name", 256) ?? ValidateText(uninstall.Arguments, "Uninstall arguments", MaxArgumentsLength),
            UninstallKind.RunUninstaller => ValidateDevicePath(uninstall.Path, "the uninstaller") ?? ValidateText(uninstall.Arguments, "Uninstall arguments", MaxArgumentsLength),
            UninstallKind.MsiProductCode => ValidateProductCode(uninstall.ProductCode),
            _ => "Choose how the app is uninstalled.",
        };
    }

    public static string? ValidateExitCodes(string codes)
    {
        var parts = (codes ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
        {
            return "Enter at least one success exit code, for example 0.";
        }

        return parts.All(p => int.TryParse(p, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _))
            ? null
            : "Exit codes must be whole numbers separated by commas, for example 0, 3010, 1641.";
    }

    public static IReadOnlyList<int> ParseExitCodes(string codes) =>
        (codes ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => int.Parse(p, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture))
            .Distinct()
            .ToList();

    public static string? ValidateVersionText(string version) =>
        string.IsNullOrWhiteSpace(version) || Version.TryParse(version.Trim(), out _)
            ? null
            : "Enter the version as numbers separated by dots, for example 4.10.0.0.";

    public static string? ValidateProductCode(string code) =>
        ProductCodePattern().IsMatch((code ?? string.Empty).Trim())
            ? null
            : "Enter the product code in the form {12345678-1234-1234-1234-123456789ABC}.";

    /// <summary>A path on the device: an allowed environment variable or drive, plus folders (tokens resolved first).</summary>
    public static string? ValidateDevicePath(string path, string what)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return $"Enter {what}.";
        }

        var tokenError = ValidateTokens(path);
        if (tokenError is not null)
        {
            return tokenError;
        }

        var trimmed = path.Trim();
        if (trimmed.StartsWith("{Package}", StringComparison.Ordinal))
        {
            return ValidatePackageRelative(trimmed);
        }

        return PackageValidator.ValidateFixedPath(trimmed);
    }

    /// <summary>A program to run: a file in the package, a full device path, or an allowed Windows tool by name.</summary>
    public static string? ValidateProgram(string path, AppInstallDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (string.IsNullOrWhiteSpace(path))
        {
            return "Enter the program to run.";
        }

        var trimmed = path.Trim();
        if (AllowedProgramNames.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
        {
            return null;
        }

        return ValidateDevicePath(trimmed, "the program");
    }

    /// <summary>Folders that a step may delete: never a drive root, a top-level system folder or the Windows folder.</summary>
    public static string? ValidateRemovableFolder(string folder)
    {
        var error = ValidateDevicePath(folder, "the folder");
        if (error is not null)
        {
            return error;
        }

        var path = PackageValidator.NormaliseFixedPath(folder.Trim());
        if (path.StartsWith("%SystemDrive%", StringComparison.OrdinalIgnoreCase))
        {
            path = "C:" + path["%SystemDrive%".Length..];
        }

        var segments = path.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (path.Length >= 2 && path[1] == ':')
        {
            if (segments.Length >= 2 && segments[1].Equals("Windows", StringComparison.OrdinalIgnoreCase))
            {
                return "Deleting from the Windows folder is not allowed.";
            }

            // C:\Program Files\X is fine; C:\Program Files, C:\Users and C:\ProgramData alone are not.
            if (segments.Length < 3 && segments.Length >= 2 && IsProtectedTopLevel(segments[1]))
            {
                return $"Deleting '{path}' is not allowed. Choose a folder below it.";
            }

            if (segments.Length >= 2 && segments[1].Equals("Users", StringComparison.OrdinalIgnoreCase) && segments.Length < 4)
            {
                return "Deleting user profiles is not allowed.";
            }
        }

        return null;
    }

    private static bool IsProtectedTopLevel(string name) =>
        name.Equals("Program Files", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Program Files (x86)", StringComparison.OrdinalIgnoreCase)
        || name.Equals("ProgramData", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Users", StringComparison.OrdinalIgnoreCase);

    private static string? ValidatePackageRelative(string path)
    {
        var rest = path["{Package}".Length..].Replace('/', '\\');
        if (rest.Length == 0)
        {
            return null;
        }

        if (rest[0] != '\\')
        {
            return "Add a backslash after {Package}, for example {Package}\\config.json.";
        }

        foreach (var segment in rest.Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            var error = PackageValidator.ValidateSegment(segment);
            if (error is not null)
            {
                return error;
            }
        }

        return null;
    }

    public static string? ValidateTokens(string value)
    {
        foreach (Match match in TokenPattern().Matches(value ?? string.Empty))
        {
            if (!Tokens.Contains(match.Value, StringComparer.Ordinal))
            {
                return $"Unknown token {match.Value}. Use {string.Join(", ", Tokens)}.";
            }
        }

        return null;
    }

    private static string? ValidateText(string value, string what, int maxLength, bool allowNewLines = false)
    {
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        if (value.Length > maxLength)
        {
            return $"{what} is too long ({maxLength} characters at most).";
        }

        if (value.Any(c => char.IsControl(c) && !(allowNewLines && c is '\r' or '\n')))
        {
            return allowNewLines || !value.Any(c => c is '\r' or '\n')
                ? $"{what} contains control characters."
                : $"{what} must be on a single line.";
        }

        return ValidateTokens(value);
    }

    private static string? ValidateNames(IReadOnlyList<string> names, string kind, Func<string, bool> valid, string hint, bool allowEmpty = false)
    {
        if (names.Count == 0)
        {
            return allowEmpty ? null : $"Enter at least one {kind} name.";
        }

        var bad = names.FirstOrDefault(n => !valid(n));
        return bad is null ? null : $"'{bad}' is not a valid {kind} name. {hint}";
    }

    private static bool UsesToken(AppInstallDefinition definition, string token) =>
        definition.InstallerArguments.Contains(token, StringComparison.Ordinal)
        || definition.BeforeSteps.Concat(definition.AfterSteps).Any(s => s.Arguments.Contains(token, StringComparison.Ordinal));

    private static string? Prefix(string prefix, string? message) => message is null ? null : $"{prefix}: {message}";
}
