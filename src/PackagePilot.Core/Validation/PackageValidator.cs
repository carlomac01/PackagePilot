// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

using PackagePilot.Core.Models;

namespace PackagePilot.Core.Validation;

public enum PackageField
{
    Name,
    Version,
    Publisher,
    Items,
    Destination,
    OutputFolder,
    Installer,
    SupportingFiles,
    BeforeSteps,
    AfterSteps,
    ExitCodes,
    LicenseKey,
    Detection,
    Uninstall,
}

public enum ValidationSeverity
{
    Warning,
    Error,
}

public sealed record ValidationIssue(PackageField Field, ValidationSeverity Severity, string Message);

/// <summary>
/// Validates user input before any file is staged or any script is generated. Every value that ends up in a
/// generated PowerShell script or a file-system path passes through here first (defence in depth: the script
/// generator also escapes every literal).
/// </summary>
public static class PackageValidator
{
    public const int MaxNameLength = 64;
    public const int MaxVersionLength = 32;
    public const int MaxPublisherLength = 128;
    public const int MaxPathLength = 200;

    /// <summary>Environment variables that may start a fixed destination path. All are machine-wide.</summary>
    public static readonly IReadOnlyList<string> AllowedPathVariables =
    [
        "ProgramFiles",
        "ProgramFiles(x86)",
        "ProgramW6432",
        "ProgramData",
        "PUBLIC",
        "ALLUSERSPROFILE",
        "SystemDrive",
        "CommonProgramFiles",
        "CommonProgramFiles(x86)",
    ];

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    private static readonly char[] InvalidFileNameChars = Path.GetInvalidFileNameChars();

    public static IReadOnlyList<ValidationIssue> Validate(PackageDefinition definition, string? outputFolder = null)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var issues = new List<ValidationIssue>();

        AddIfError(issues, PackageField.Name, ValidateName(definition.Name));
        AddIfError(issues, PackageField.Version, ValidateVersion(definition.Version));
        AddIfError(issues, PackageField.Publisher, ValidatePublisher(definition.Publisher));
        issues.AddRange(ValidateItems(definition.Items));
        issues.AddRange(ValidateDestination(definition.Destination));

        if (outputFolder is not null)
        {
            issues.AddRange(ValidateOutputFolder(outputFolder, definition.Items));
        }

        return issues;
    }

    public static string? ValidateName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "Enter a package name.";
        }

        if (name.Length > MaxNameLength)
        {
            return $"Use {MaxNameLength} characters or fewer.";
        }

        if (name != name.Trim())
        {
            return "Remove leading or trailing spaces.";
        }

        foreach (var c in name)
        {
            if (!(char.IsLetterOrDigit(c) || c is ' ' or '-' or '_' or '.' or '(' or ')' or '+'))
            {
                return $"The character '{c}' is not allowed. Use letters, numbers, spaces and - _ . ( ) +";
            }
        }

        if (name.StartsWith('.') || name.EndsWith('.'))
        {
            return "The name cannot start or end with a full stop.";
        }

        if (ReservedNames.Contains(name) || ReservedNames.Contains(name.Split('.')[0]))
        {
            return $"'{name}' is a reserved Windows device name.";
        }

        return null;
    }

    public static string? ValidateVersion(string? version)
    {
        if (string.IsNullOrEmpty(version))
        {
            return null;
        }

        if (version.Length > MaxVersionLength)
        {
            return $"Use {MaxVersionLength} characters or fewer.";
        }

        foreach (var c in version)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '+' or '_'))
            {
                return "Use letters, numbers and . - + _ only (for example 1.2.0).";
            }
        }

        return null;
    }

    public static string? ValidatePublisher(string? publisher)
    {
        if (string.IsNullOrEmpty(publisher))
        {
            return null;
        }

        if (publisher.Length > MaxPublisherLength)
        {
            return $"Use {MaxPublisherLength} characters or fewer.";
        }

        if (publisher.Any(char.IsControl))
        {
            return "The publisher contains control characters.";
        }

        return null;
    }

    /// <summary>Validates a single path segment (file or folder name) as it will exist on the target device.</summary>
    public static string? ValidateSegment(string segment)
    {
        if (string.IsNullOrWhiteSpace(segment))
        {
            return "Folder names cannot be empty.";
        }

        if (segment is "." or "..")
        {
            return "Relative segments such as '.' and '..' are not allowed.";
        }

        if (segment.IndexOfAny(InvalidFileNameChars) >= 0 || segment.Any(char.IsControl))
        {
            return $"'{segment}' contains characters that are not valid in a Windows file name.";
        }

        if (segment.EndsWith(' ') || segment.EndsWith('.'))
        {
            return $"'{segment}' cannot end with a space or full stop.";
        }

        if (segment.StartsWith(' '))
        {
            return $"'{segment}' cannot start with a space.";
        }

        if (ReservedNames.Contains(segment) || ReservedNames.Contains(segment.Split('.')[0]))
        {
            return $"'{segment}' is a reserved Windows device name.";
        }

        return null;
    }

    /// <summary>Validates an optional relative sub-folder such as "Tools\Contoso".</summary>
    public static string? ValidateSubPath(string? subPath)
    {
        if (string.IsNullOrEmpty(subPath))
        {
            return null;
        }

        var normalised = NormaliseSeparators(subPath).Trim('\\');
        if (normalised.Length == 0)
        {
            return null;
        }

        if (normalised.Length > MaxPathLength)
        {
            return $"Use {MaxPathLength} characters or fewer.";
        }

        if (Path.IsPathRooted(normalised) || normalised.Contains(':', StringComparison.Ordinal))
        {
            return "Enter a folder relative to the selected location, for example Tools\\Contoso.";
        }

        foreach (var segment in normalised.Split('\\'))
        {
            var error = ValidateSegment(segment);
            if (error is not null)
            {
                return error;
            }
        }

        return null;
    }

    /// <summary>Validates a fixed device path such as %ProgramFiles%\Contoso or C:\Tools.</summary>
    public static string? ValidateFixedPath(string? fixedPath)
    {
        if (string.IsNullOrWhiteSpace(fixedPath))
        {
            return "Enter the folder the content is copied to on each device.";
        }

        var path = NormaliseSeparators(fixedPath.Trim()).TrimEnd('\\');
        if (path.Length > MaxPathLength)
        {
            return $"Use {MaxPathLength} characters or fewer.";
        }

        if (path.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return "Network (UNC) paths are not supported. Choose a folder on the device.";
        }

        string remainder;
        if (path.StartsWith('%'))
        {
            var end = path.IndexOf('%', 1);
            if (end < 0)
            {
                return "The environment variable is missing its closing %.";
            }

            var variable = path[1..end];
            if (!AllowedPathVariables.Contains(variable, StringComparer.OrdinalIgnoreCase))
            {
                return $"%{variable}% is not supported. Use one of: {string.Join(", ", AllowedPathVariables.Select(v => "%" + v + "%"))}.";
            }

            remainder = path[(end + 1)..];
            if (remainder.Length > 0 && remainder[0] != '\\')
            {
                return "Add a backslash after the environment variable.";
            }
        }
        else if (path.Length >= 2 && char.IsAsciiLetter(path[0]) && path[1] == ':')
        {
            remainder = path[2..];
            if (remainder.Length == 0 || remainder[0] != '\\')
            {
                return "Enter a full path such as C:\\Tools\\Contoso.";
            }
        }
        else
        {
            return "Enter a full path such as %ProgramFiles%\\Contoso or C:\\Tools.";
        }

        if (remainder.Contains('%', StringComparison.Ordinal))
        {
            return "Only one environment variable, at the start of the path, is supported.";
        }

        var segments = remainder.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            return "Choose a folder below the root, for example %ProgramFiles%\\Contoso.";
        }

        foreach (var segment in segments)
        {
            var error = ValidateSegment(segment);
            if (error is not null)
            {
                return error;
            }
        }

        if (!path.StartsWith('%') && segments[0].Equals("Windows", StringComparison.OrdinalIgnoreCase))
        {
            return "Deploying into the Windows folder is not allowed.";
        }

        return null;
    }

    public static IEnumerable<ValidationIssue> ValidateDestination(PackageDestination destination)
    {
        ArgumentNullException.ThrowIfNull(destination);

        if (destination.Kind == DestinationKind.UserFolder)
        {
            if (!Enum.IsDefined(destination.UserFolder))
            {
                yield return new(PackageField.Destination, ValidationSeverity.Error, "Choose a user folder.");
            }

            var error = ValidateSubPath(destination.SubPath);
            if (error is not null)
            {
                yield return new(PackageField.Destination, ValidationSeverity.Error, error);
            }

            yield break;
        }

        var fixedError = ValidateFixedPath(destination.FixedPath);
        if (fixedError is not null)
        {
            yield return new(PackageField.Destination, ValidationSeverity.Error, fixedError);
            yield break;
        }

        var path = NormaliseSeparators(destination.FixedPath.Trim());
        if (char.IsAsciiLetter(path[0]) && char.ToUpperInvariant(path[0]) != 'C')
        {
            yield return new(PackageField.Destination, ValidationSeverity.Warning,
                $"Drive {char.ToUpperInvariant(path[0])}: may not exist on every device. Consider %ProgramFiles% or %ProgramData%.");
        }
    }

    public static IEnumerable<ValidationIssue> ValidateItems(IReadOnlyList<ContentItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        if (items.Count == 0)
        {
            yield return new(PackageField.Items, ValidationSeverity.Error, "Add at least one file or folder to package.");
            yield break;
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            var name = item.Name;
            if (string.IsNullOrEmpty(name))
            {
                yield return new(PackageField.Items, ValidationSeverity.Error, $"'{item.SourcePath}' is a drive root and cannot be packaged. Select a folder instead.");
                continue;
            }

            var exists = item.IsDirectory ? Directory.Exists(item.SourcePath) : File.Exists(item.SourcePath);
            if (!exists)
            {
                yield return new(PackageField.Items, ValidationSeverity.Error, $"'{item.SourcePath}' no longer exists.");
                continue;
            }

            if (IsReparsePoint(item.SourcePath))
            {
                yield return new(PackageField.Items, ValidationSeverity.Error, $"'{name}' is a link or junction. Select the target folder or file directly.");
                continue;
            }

            var segmentError = ValidateSegment(name);
            if (segmentError is not null)
            {
                yield return new(PackageField.Items, ValidationSeverity.Error, segmentError);
            }

            if (!names.Add(name))
            {
                yield return new(PackageField.Items, ValidationSeverity.Error, $"More than one item is named '{name}'. Item names must be unique.");
            }
        }
    }

    public static IEnumerable<ValidationIssue> ValidateOutputFolder(string outputFolder, IReadOnlyList<ContentItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        if (string.IsNullOrWhiteSpace(outputFolder))
        {
            yield return new(PackageField.OutputFolder, ValidationSeverity.Error, "Choose an output folder.");
            yield break;
        }

        var full = TryGetFullyQualifiedPath(outputFolder);
        if (full is null)
        {
            yield return new(PackageField.OutputFolder, ValidationSeverity.Error, "Enter a full folder path for the output.");
            yield break;
        }

        foreach (var item in items.Where(i => i.IsDirectory))
        {
            var source = Path.TrimEndingDirectorySeparator(item.SourcePath);
            if (IsSameOrChildPath(full, source))
            {
                yield return new(PackageField.OutputFolder, ValidationSeverity.Error,
                    $"The output folder is inside '{item.Name}', so packages would include previous output. Choose another folder.");
            }
        }
    }

    private static string? TryGetFullyQualifiedPath(string path)
    {
        try
        {
            return Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\", StringComparison.Ordinal)
                ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(path))
                : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    public static bool IsSameOrChildPath(string candidate, string parent)
    {
        var c = Path.TrimEndingDirectorySeparator(candidate);
        var p = Path.TrimEndingDirectorySeparator(parent);
        return c.Equals(p, StringComparison.OrdinalIgnoreCase)
               || c.StartsWith(p + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    public static string NormaliseSeparators(string path) => path.Replace('/', '\\');

    /// <summary>Returns the sub-path normalised to backslashes with no leading or trailing separators.</summary>
    public static string NormaliseSubPath(string? subPath) =>
        string.IsNullOrEmpty(subPath) ? string.Empty : NormaliseSeparators(subPath).Trim().Trim('\\');

    /// <summary>Returns the fixed path normalised to backslashes with no trailing separator.</summary>
    public static string NormaliseFixedPath(string? fixedPath) =>
        string.IsNullOrEmpty(fixedPath) ? string.Empty : NormaliseSeparators(fixedPath.Trim()).TrimEnd('\\');

    internal static bool IsReparsePoint(string path)
    {
        try
        {
            return File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static bool HasErrors(this IEnumerable<ValidationIssue> issues) =>
        issues.Any(i => i.Severity == ValidationSeverity.Error);

    private static void AddIfError(List<ValidationIssue> issues, PackageField field, string? error)
    {
        if (error is not null)
        {
            issues.Add(new ValidationIssue(field, ValidationSeverity.Error, error));
        }
    }
}
