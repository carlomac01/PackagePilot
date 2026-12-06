// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.IO.Compression;
using System.Text;
using Microsoft.Extensions.Logging;
using PackagePilot.Core.Diagnostics;
using PackagePilot.Core.Content;
using PackagePilot.Core.Models;
using PackagePilot.Core.Scripts;
using PackagePilot.Core.Tooling;
using PackagePilot.Core.Validation;

namespace PackagePilot.Core.Packaging;

public enum BuildStage
{
    Validating,
    Staging,
    GeneratingScripts,
    Packaging,
    Finishing,
}

public sealed record PackageBuildProgress(BuildStage Stage, string Message, double? Fraction = null);

public sealed record PackageBuildRequest(PackageDefinition Definition, string OutputRoot, bool OverwriteExisting);

public sealed record PackageOutputPaths(string Folder, string PackageFile, string ScriptsFolder, string SummaryFile)
{
    public string DetectionScript => Path.Combine(ScriptsFolder, IntuneCommands.DetectionScriptName);
}

public sealed record PackageBuildResult(
    PackageOutputPaths Paths,
    string InstallCommand,
    string UninstallCommand,
    int FileCount,
    long TotalBytes,
    IReadOnlyList<string> SkippedLinks,
    TimeSpan Duration);

/// <summary>A build failure with a message that is safe and useful to show to the user.</summary>
public sealed class PackageBuildException(string message, Exception? inner = null) : Exception(message, inner);

public interface IPackageBuilder
{
    PackageOutputPaths GetOutputPaths(PackageDefinition definition, string outputRoot);

    Task<PackageBuildResult> BuildAsync(PackageBuildRequest request, IProgress<PackageBuildProgress>? progress, CancellationToken cancellationToken);
}

/// <summary>Orchestrates staging, script generation and the Content Prep Tool to produce an .intunewin package.</summary>
public sealed class PackageBuilder(
    IContentPrepToolService toolService,
    IProcessRunner processRunner,
    AppPaths paths,
    TimeProvider timeProvider,
    ILogger<PackageBuilder> logger) : IPackageBuilder
{
    private const string MetadataEntry = "IntuneWinPackage/Metadata/Detection.xml";
    public const string SummaryFileName = "Intune settings.txt";

    public PackageOutputPaths GetOutputPaths(PackageDefinition definition, string outputRoot)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var folder = Path.Combine(Path.GetFullPath(outputRoot), definition.Name);
        return new PackageOutputPaths(
            folder,
            Path.Combine(folder, definition.Name + ".intunewin"),
            Path.Combine(folder, "Scripts"),
            Path.Combine(folder, SummaryFileName));
    }

    public async Task<PackageBuildResult> BuildAsync(
        PackageBuildRequest request,
        IProgress<PackageBuildProgress>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var definition = request.Definition;
        var started = timeProvider.GetTimestamp();

        progress?.Report(new(BuildStage.Validating, "Checking the package settings…"));
        var issues = PackageValidator.Validate(definition, request.OutputRoot);
        if (issues.HasErrors())
        {
            throw new PackageBuildException("Fix the following before building:" + Environment.NewLine +
                string.Join(Environment.NewLine, issues.Where(i => i.Severity == ValidationSeverity.Error).Select(i => "• " + i.Message)));
        }

        IntunewinPackager.RequireTool(toolService);

        var output = GetOutputPaths(definition, request.OutputRoot);
        if (File.Exists(output.PackageFile) && !request.OverwriteExisting)
        {
            throw new PackageBuildException($"'{output.PackageFile}' already exists.");
        }

        var workDirectory = Path.Combine(paths.WorkDirectory,
            timeProvider.GetUtcNow().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..8]);
        var sourceDirectory = Path.Combine(workDirectory, "Source");
        Log.BuildStarted(logger, definition.Name, workDirectory);

        try
        {
            // 1. Stage content.
            progress?.Report(new(BuildStage.Staging, "Copying content…", 0));
            var manifest = await PayloadStager.StageAsync(
                definition.Items,
                Path.Combine(sourceDirectory, IntuneCommands.PayloadFolderName),
                definition.DetectionMode == DetectionMode.FileHash,
                new Progress<double>(f => progress?.Report(new(BuildStage.Staging, "Copying content…", f))),
                cancellationToken).ConfigureAwait(false);

            if (manifest.Files.Count == 0 && manifest.Directories.Count == 0)
            {
                throw new PackageBuildException("The selected content is empty.");
            }

            // 2. Scripts.
            progress?.Report(new(BuildStage.GeneratingScripts, "Generating PowerShell scripts…"));
            var scripts = ScriptGenerator.Generate(definition, manifest, AppInfo.Version);
            var installScript = Path.Combine(sourceDirectory, IntuneCommands.InstallScriptName);
            await File.WriteAllTextAsync(installScript, scripts.Install, ScriptGenerator.ScriptEncoding, cancellationToken).ConfigureAwait(false);
            await File.WriteAllTextAsync(Path.Combine(sourceDirectory, IntuneCommands.UninstallScriptName), scripts.Uninstall, ScriptGenerator.ScriptEncoding, cancellationToken).ConfigureAwait(false);

            // 3. Package with the Microsoft tool (signature re-checked immediately before running).
            progress?.Report(new(BuildStage.Packaging, "Creating the .intunewin package…"));
            var producedFile = await IntunewinPackager.PackageAsync(
                toolService, processRunner, logger, workDirectory, sourceDirectory, installScript, cancellationToken).ConfigureAwait(false);

            // 4. Publish to the output folder.
            progress?.Report(new(BuildStage.Finishing, "Saving the package…"));
            Directory.CreateDirectory(output.Folder);
            Directory.CreateDirectory(output.ScriptsFolder);
            File.Move(producedFile, output.PackageFile, overwrite: true);
            await File.WriteAllTextAsync(Path.Combine(output.ScriptsFolder, IntuneCommands.InstallScriptName), scripts.Install, ScriptGenerator.ScriptEncoding, cancellationToken).ConfigureAwait(false);
            await File.WriteAllTextAsync(Path.Combine(output.ScriptsFolder, IntuneCommands.UninstallScriptName), scripts.Uninstall, ScriptGenerator.ScriptEncoding, cancellationToken).ConfigureAwait(false);
            await File.WriteAllTextAsync(output.DetectionScript, scripts.Detection, ScriptGenerator.ScriptEncoding, cancellationToken).ConfigureAwait(false);

            var elapsed = timeProvider.GetElapsedTime(started);
            var result = new PackageBuildResult(
                output,
                IntuneCommands.Install,
                IntuneCommands.Uninstall,
                manifest.Files.Count,
                manifest.TotalBytes,
                manifest.SkippedLinks,
                elapsed);

            await File.WriteAllTextAsync(output.SummaryFile, BuildSummary(definition, manifest, result), Encoding.UTF8, cancellationToken).ConfigureAwait(false);
            Log.BuildCompleted(logger, output.PackageFile, manifest.Files.Count, elapsed);
            return result;
        }
        catch (OperationCanceledException)
        {
            Log.BuildCancelled(logger, definition.Name);
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.BuildFailed(logger, ex, definition.Name);
            throw new PackageBuildException($"A file could not be read or written: {ex.Message}", ex);
        }
        finally
        {
            TryDeleteDirectory(workDirectory);
        }
    }

    /// <summary>Removes work folders left behind by builds that were interrupted (for example by a crash).</summary>
    public static void CleanupStaleWorkDirectories(AppPaths paths, TimeSpan olderThan, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (!Directory.Exists(paths.WorkDirectory))
        {
            return;
        }

        foreach (var directory in new DirectoryInfo(paths.WorkDirectory).EnumerateDirectories())
        {
            if (now - directory.CreationTimeUtc > olderThan)
            {
                TryDeleteDirectory(directory.FullName);
            }
        }
    }

    internal static void EnsureLooksLikeIntunewin(string file)
    {
        try
        {
            using var archive = ZipFile.OpenRead(file);
            if (archive.GetEntry(MetadataEntry) is null)
            {
                throw new PackageBuildException("The Content Prep Tool produced an unexpected file (package metadata is missing).");
            }
        }
        catch (InvalidDataException ex)
        {
            throw new PackageBuildException("The Content Prep Tool produced a file that is not a valid package.", ex);
        }
    }

    internal static string DescribeDestination(PackageDestination destination) =>
        destination.Kind == DestinationKind.FixedPath
            ? PackageValidator.NormaliseFixedPath(destination.FixedPath)
            : Path.Combine("<" + destination.UserFolder + ">", PackageValidator.NormaliseSubPath(destination.SubPath)).TrimEnd('\\');

    private static string BuildSummary(PackageDefinition definition, PayloadManifest manifest, PackageBuildResult result)
    {
        var s = new StringBuilder();
        var culture = CultureInfo.InvariantCulture;
        s.AppendLine("PackagePilot package summary");
        s.AppendLine("============================");
        s.AppendLine(culture, $"Name:          {definition.Name}");
        s.AppendLine(culture, $"Version:       {(definition.Version.Length > 0 ? definition.Version : "(not set)")}");
        s.AppendLine(culture, $"Publisher:     {(definition.Publisher.Length > 0 ? definition.Publisher : "(not set)")}");
        s.AppendLine(culture, $"Package file:  {Path.GetFileName(result.Paths.PackageFile)}");
        s.AppendLine(culture, $"Content:       {manifest.Files.Count} file(s), {FormatBytes(manifest.TotalBytes)}");
        s.AppendLine(culture, $"Destination:   {DescribeDestination(definition.Destination)}");
        s.AppendLine(culture, $"Generated by:  PackagePilot {AppInfo.Version}");
        s.AppendLine();
        s.AppendLine("Intune Win32 app - Program");
        s.AppendLine("--------------------------");
        s.AppendLine(culture, $"Install command:    {result.InstallCommand}");
        s.AppendLine(culture, $"Uninstall command:  {result.UninstallCommand}");
        s.AppendLine("Install behavior:   System");
        s.AppendLine(definition.Destination.Kind == DestinationKind.UserFolder
            ? "Return codes:       0 = Success, 1 = Failed, 1618 = Retry (no user signed in; an Intune default code)"
            : "Return codes:       0 = Success, 1 = Failed");
        s.AppendLine();
        s.AppendLine("Intune Win32 app - Detection rules");
        s.AppendLine("----------------------------------");
        s.AppendLine("Rules format:                                   Use a custom detection script");
        s.AppendLine(culture, $"Script file:                                    Scripts\\{IntuneCommands.DetectionScriptName}");
        s.AppendLine("Run script as 32-bit process on 64-bit clients: No");
        s.AppendLine("Enforce script signature check:                 No (unless you sign the scripts)");
        s.AppendLine(culture, $"Detection method:                               {(definition.DetectionMode == DetectionMode.FileHash ? "All files present with matching SHA-256 hashes" : "All files present")}");
        s.AppendLine();
        if (manifest.SkippedLinks.Count > 0)
        {
            s.AppendLine("Skipped links and junctions (not packaged)");
            s.AppendLine("------------------------------------------");
            foreach (var link in manifest.SkippedLinks)
            {
                s.AppendLine(link);
            }

            s.AppendLine();
        }

        s.AppendLine("Deployed files");
        s.AppendLine("--------------");
        foreach (var file in manifest.Files)
        {
            s.AppendLine(file.RelativePath);
        }

        return s.ToString();
    }

    public static string FormatBytes(long bytes)
    {
        string[] units = ["bytes", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0
            ? string.Format(CultureInfo.CurrentCulture, "{0:N0} {1}", bytes, units[0])
            : string.Format(CultureInfo.CurrentCulture, "{0:N1} {1}", value, units[unit]);
    }

    internal static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort: stale folders are removed on the next start-up.
        }
    }
}
