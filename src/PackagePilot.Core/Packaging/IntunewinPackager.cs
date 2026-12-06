// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Microsoft.Extensions.Logging;
using PackagePilot.Core.Diagnostics;
using PackagePilot.Core.Tooling;

namespace PackagePilot.Core.Packaging;

/// <summary>
/// Runs the Microsoft Win32 Content Prep Tool on a staged source folder. Shared by the file-distribution and the
/// install-app builders. The tool's signature is re-checked immediately before it runs.
/// </summary>
internal static class IntunewinPackager
{
    /// <summary>Throws a <see cref="PackageBuildException"/> unless the tool is present and correctly signed.</summary>
    public static ToolStatus RequireTool(IContentPrepToolService toolService)
    {
        var tool = toolService.GetStatus();
        if (!tool.IsReady)
        {
            throw new PackageBuildException(tool.Exists
                ? $"The Content Prep Tool failed its signature check ({tool.Signature?.Message}). Download it again from Settings."
                : "The Microsoft Win32 Content Prep Tool is not set up. Download it from Settings.");
        }

        return tool;
    }

    /// <summary>Packages <paramref name="sourceDirectory"/> with <paramref name="setupFile"/> as the setup file and returns the produced file.</summary>
    public static async Task<string> PackageAsync(
        IContentPrepToolService toolService,
        IProcessRunner processRunner,
        ILogger logger,
        string workDirectory,
        string sourceDirectory,
        string setupFile,
        CancellationToken cancellationToken)
    {
        var tool = toolService.GetStatus();
        if (!tool.IsReady)
        {
            throw new PackageBuildException("The Content Prep Tool failed its signature check. Download it again from Settings.");
        }

        var toolOutputDirectory = Path.Combine(workDirectory, "Out");
        Directory.CreateDirectory(toolOutputDirectory);
        var toolLog = new StringBuilder();
        var exitCode = await processRunner.RunAsync(
            tool.Path,
            ["-c", sourceDirectory, "-s", setupFile, "-o", toolOutputDirectory, "-q"],
            workDirectory,
            line =>
            {
                lock (toolLog)
                {
                    toolLog.AppendLine(line);
                }

                Log.ToolOutput(logger, line);
            },
            cancellationToken).ConfigureAwait(false);

        var producedFile = Path.Combine(toolOutputDirectory, Path.GetFileNameWithoutExtension(setupFile) + ".intunewin");
        if (exitCode != 0 || !File.Exists(producedFile))
        {
            Log.ToolFailed(logger, exitCode, toolLog.ToString());
            throw new PackageBuildException($"The Content Prep Tool failed (exit code {exitCode}). See the log for details.");
        }

        PackageBuilder.EnsureLooksLikeIntunewin(producedFile);
        return producedFile;
    }
}
