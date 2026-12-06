// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;
using PackagePilot.Core.Content;
using PackagePilot.Core.Diagnostics;
using PackagePilot.Core.Packaging;
using PackagePilot.Core.Scripts;
using PackagePilot.Core.Tooling;
using PackagePilot.Core.Validation;

namespace PackagePilot.Core.Installation;

public sealed record AppPackageBuildRequest(AppInstallDefinition Definition, string OutputRoot, bool OverwriteExisting);

public interface IAppPackageBuilder
{
    PackageOutputPaths GetOutputPaths(string name, string outputRoot);

    Task<PackageBuildResult> BuildAsync(AppPackageBuildRequest request, IProgress<PackageBuildProgress>? progress, CancellationToken cancellationToken);
}

/// <summary>
/// Wraps an installer in an .intunewin package:
/// <c>Install.ps1</c> and <c>Uninstall.ps1</c> at the root and the installer plus supporting files in <c>Files\</c>.
/// </summary>
public sealed class AppPackageBuilder(
    IContentPrepToolService toolService,
    IProcessRunner processRunner,
    AppPaths paths,
    TimeProvider timeProvider,
    ILogger<AppPackageBuilder> logger) : IAppPackageBuilder
{
    public PackageOutputPaths GetOutputPaths(string name, string outputRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var folder = Path.Combine(Path.GetFullPath(outputRoot), name);
        return new PackageOutputPaths(
            folder,
            Path.Combine(folder, name + ".intunewin"),
            Path.Combine(folder, "Scripts"),
            Path.Combine(folder, PackageBuilder.SummaryFileName));
    }

    public async Task<PackageBuildResult> BuildAsync(
        AppPackageBuildRequest request,
        IProgress<PackageBuildProgress>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var definition = request.Definition;
        var started = timeProvider.GetTimestamp();

        progress?.Report(new(BuildStage.Validating, "Checking the app settings…"));
        var issues = AppInstallValidator.Validate(definition, request.OutputRoot);
        if (issues.HasErrors())
        {
            throw new PackageBuildException("Fix the following before building:" + Environment.NewLine +
                string.Join(Environment.NewLine, issues.Where(i => i.Severity == ValidationSeverity.Error).Select(i => "• " + i.Message)));
        }

        IntunewinPackager.RequireTool(toolService);
        var output = GetOutputPaths(definition.Name, request.OutputRoot);
        if (File.Exists(output.PackageFile) && !request.OverwriteExisting)
        {
            throw new PackageBuildException($"'{output.PackageFile}' already exists.");
        }

        var workDirectory = Path.Combine(paths.WorkDirectory,
            timeProvider.GetUtcNow().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..8]);
        var sourceDirectory = Path.Combine(workDirectory, "Source");
        var filesDirectory = Path.Combine(sourceDirectory, AppInstallScriptGenerator.FilesFolderName);
        Log.BuildStarted(logger, definition.Name, workDirectory);

        try
        {
            // 1. Stage the installer and the supporting files.
            progress?.Report(new(BuildStage.Staging, "Copying the installer…", 0));
            Directory.CreateDirectory(filesDirectory);
            var manifest = definition.SupportingItems.Count > 0
                ? await PayloadStager.StageAsync(
                    definition.SupportingItems,
                    filesDirectory,
                    computeHashes: false,
                    new Progress<double>(f => progress?.Report(new(BuildStage.Staging, "Copying supporting files…", f * 0.5))),
                    cancellationToken).ConfigureAwait(false)
                : null;

            var installerTarget = Path.Combine(filesDirectory, definition.InstallerFileName);
            await CopyFileAsync(definition.InstallerPath, installerTarget, cancellationToken).ConfigureAwait(false);
            var installerBytes = new FileInfo(installerTarget).Length;

            // 2. Scripts. The copies saved next to the package hide the licence key; the packaged ones contain it.
            progress?.Report(new(BuildStage.GeneratingScripts, "Generating PowerShell scripts…"));
            var scripts = AppInstallScriptGenerator.Generate(definition, AppInfo.Version);
            var reviewCopies = definition.LicenseKey.Length > 0 ? AppInstallScriptGenerator.Preview(definition, AppInfo.Version) : scripts;
            var installScript = Path.Combine(sourceDirectory, IntuneCommands.InstallScriptName);
            await File.WriteAllTextAsync(installScript, scripts.Install, ScriptGenerator.ScriptEncoding, cancellationToken).ConfigureAwait(false);
            await File.WriteAllTextAsync(Path.Combine(sourceDirectory, IntuneCommands.UninstallScriptName), scripts.Uninstall, ScriptGenerator.ScriptEncoding, cancellationToken).ConfigureAwait(false);

            // 3. Package.
            progress?.Report(new(BuildStage.Packaging, "Creating the .intunewin package…"));
            var producedFile = await IntunewinPackager.PackageAsync(
                toolService, processRunner, logger, workDirectory, sourceDirectory, installScript, cancellationToken).ConfigureAwait(false);

            // 4. Publish.
            progress?.Report(new(BuildStage.Finishing, "Saving the package…"));
            Directory.CreateDirectory(output.Folder);
            Directory.CreateDirectory(output.ScriptsFolder);
            File.Move(producedFile, output.PackageFile, overwrite: true);
            await File.WriteAllTextAsync(Path.Combine(output.ScriptsFolder, IntuneCommands.InstallScriptName), reviewCopies.Install, ScriptGenerator.ScriptEncoding, cancellationToken).ConfigureAwait(false);
            await File.WriteAllTextAsync(Path.Combine(output.ScriptsFolder, IntuneCommands.UninstallScriptName), reviewCopies.Uninstall, ScriptGenerator.ScriptEncoding, cancellationToken).ConfigureAwait(false);
            await File.WriteAllTextAsync(output.DetectionScript, scripts.Detection, ScriptGenerator.ScriptEncoding, cancellationToken).ConfigureAwait(false);

            var files = new List<(string Path, long Length)> { (definition.InstallerFileName, installerBytes) };
            if (manifest is not null)
            {
                files.AddRange(manifest.Files.Select(f => (f.RelativePath, f.Length)));
            }

            var elapsed = timeProvider.GetElapsedTime(started);
            var result = new PackageBuildResult(
                output,
                IntuneCommands.Install,
                IntuneCommands.Uninstall,
                files.Count,
                files.Sum(f => f.Length),
                manifest?.SkippedLinks ?? [],
                elapsed);

            await File.WriteAllTextAsync(output.SummaryFile, BuildSummary(definition, files, result), Encoding.UTF8, cancellationToken).ConfigureAwait(false);
            Log.BuildCompleted(logger, output.PackageFile, files.Count, elapsed);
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
            PackageBuilder.TryDeleteDirectory(workDirectory);
        }
    }

    private static async Task CopyFileAsync(string source, string destination, CancellationToken cancellationToken)
    {
        var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        await using (input.ConfigureAwait(false))
        {
            var target = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
            await using (target.ConfigureAwait(false))
            {
                await input.CopyToAsync(target, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>The Intune settings to enter for the app, plus what the package contains.</summary>
    internal static string BuildSummary(AppInstallDefinition definition, IReadOnlyList<(string Path, long Length)> files, PackageBuildResult result)
    {
        var s = new StringBuilder();
        var culture = CultureInfo.InvariantCulture;
        s.AppendLine("PackagePilot app package summary");
        s.AppendLine("================================");
        s.AppendLine(culture, $"Name:          {definition.Name}");
        s.AppendLine(culture, $"Version:       {(definition.Version.Length > 0 ? definition.Version : "(not set)")}");
        s.AppendLine(culture, $"Publisher:     {(definition.Publisher.Length > 0 ? definition.Publisher : "(not set)")}");
        s.AppendLine(culture, $"Package file:  {Path.GetFileName(result.Paths.PackageFile)}");
        s.AppendLine(culture, $"Installer:     {definition.InstallerFileName}");
        s.AppendLine(culture, $"Content:       {files.Count} file(s), {PackageBuilder.FormatBytes(result.TotalBytes)}");
        s.AppendLine(culture, $"Generated by:  PackagePilot {AppInfo.Version}");
        s.AppendLine();
        s.AppendLine("Intune Win32 app - Program");
        s.AppendLine("--------------------------");
        s.AppendLine(culture, $"Install command:          {result.InstallCommand}");
        s.AppendLine(culture, $"Uninstall command:        {result.UninstallCommand}");
        s.AppendLine("Install behavior:         System");
        s.AppendLine(definition.RestartBehavior == RestartBehavior.None
            ? "Device restart behavior:  No specific action"
            : "Device restart behavior:  Determine behavior based on return codes");
        s.AppendLine("Return codes:             0 = Success, 1707 = Success, 3010 = Soft reboot, 1641 = Hard reboot, 1618 = Retry");
        s.AppendLine();
        s.AppendLine("Intune Win32 app - Detection rules");
        s.AppendLine("----------------------------------");
        s.AppendLine("Rules format:                                   Use a custom detection script");
        s.AppendLine(culture, $"Script file:                                    Scripts\\{IntuneCommands.DetectionScriptName}");
        s.AppendLine("Run script as 32-bit process on 64-bit clients: No");
        s.AppendLine("Enforce script signature check:                 No (unless you sign the scripts)");
        s.AppendLine(culture, $"Detected when:                                  {AppInstallScriptGenerator.DescribeDetection(definition.Detection)}");
        s.AppendLine();
        s.AppendLine("What the install script does");
        s.AppendLine("----------------------------");
        var number = 1;
        foreach (var line in AppInstallScriptGenerator.DescribeInstall(definition))
        {
            s.AppendLine(culture, $"{number++}. {line}");
        }

        s.AppendLine();
        s.AppendLine("Uninstall");
        s.AppendLine("---------");
        s.AppendLine(AppInstallScriptGenerator.DescribeUninstall(definition.Uninstall));
        s.AppendLine();
        s.AppendLine("Logs on the device");
        s.AppendLine("------------------");
        s.AppendLine("%ProgramData%\\Microsoft\\IntuneManagementExtension\\Logs\\PackagePilot_<name>_Install.log (and _Uninstall.log, _Installer.log)");
        s.AppendLine();
        if (definition.LicenseKey.Length > 0)
        {
            s.AppendLine("Licence key");
            s.AppendLine("-----------");
            s.AppendLine("The packaged Install.ps1 contains the licence key in plain text. Anyone who can download the app");
            s.AppendLine("content from Intune, or read the device's IME cache while it installs, can read it. The copies in");
            s.AppendLine("the Scripts folder have the key hidden. The key is masked in the logs the script writes.");
            s.AppendLine();
        }

        s.AppendLine("Packaged files (Files\\)");
        s.AppendLine("-----------------------");
        foreach (var file in files)
        {
            s.AppendLine(culture, $"{file.Path}  ({PackageBuilder.FormatBytes(file.Length)})");
        }

        return s.ToString();
    }
}
