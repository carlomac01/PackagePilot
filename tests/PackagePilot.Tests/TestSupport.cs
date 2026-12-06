// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using PackagePilot.Core;
using PackagePilot.Core.Tooling;

namespace PackagePilot.Tests;

/// <summary>A unique temporary directory that is deleted when disposed.</summary>
internal sealed class TempDirectory : IDisposable
{
    public TempDirectory()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "PackagePilotTests", Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string Combine(params string[] parts) => System.IO.Path.Combine([Path, .. parts]);

    public string CreateFile(string relativePath, string content = "content")
    {
        var full = Combine(relativePath);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
        return full;
    }

    public string CreateDirectory(string relativePath)
    {
        var full = Combine(relativePath);
        Directory.CreateDirectory(full);
        return full;
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Path))
            {
                foreach (var file in Directory.EnumerateFiles(Path, "*", SearchOption.AllDirectories))
                {
                    File.SetAttributes(file, FileAttributes.Normal);
                }

                Directory.Delete(Path, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

internal sealed record PowerShellResult(int ExitCode, string StandardOutput, string StandardError);

internal static class PowerShellHost
{
    public static string Executable =>
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");

    public static PowerShellResult RunFile(string scriptPath, IReadOnlyDictionary<string, string>? environment = null)
    {
        var info = new ProcessStartInfo(Executable)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = System.IO.Path.GetDirectoryName(scriptPath)!,
            StandardOutputEncoding = Encoding.UTF8,
        };

        // Mimic the Intune Management Extension: a clean Windows PowerShell module path, not one inherited
        // from PowerShell 7 if the tests were started from pwsh.
        info.Environment.Remove("PSModulePath");
        foreach (var (name, value) in environment ?? new Dictionary<string, string>())
        {
            info.Environment[name] = value;
        }

        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", scriptPath })
        {
            info.ArgumentList.Add(argument);
        }

        using var process = Process.Start(info)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(TimeSpan.FromMinutes(2)))
        {
            process.Kill(true);
            throw new TimeoutException("PowerShell did not finish.");
        }

        return new PowerShellResult(process.ExitCode, stdout.Result, stderr.Result);
    }

    /// <summary>Parses a script with the PowerShell language parser and returns any syntax errors.</summary>
    public static string ParseErrors(string scriptPath)
    {
        var temp = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(scriptPath)!, "parse-check.ps1");
        File.WriteAllText(temp,
            "$errors = $null; $tokens = $null\r\n" +
            "[void][System.Management.Automation.Language.Parser]::ParseFile($args[0], [ref]$tokens, [ref]$errors)\r\n" +
            "$errors | ForEach-Object { $_.Message }\r\n");
        var info = new ProcessStartInfo(Executable)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            CreateNoWindow = true,
        };
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", temp, scriptPath })
        {
            info.ArgumentList.Add(argument);
        }

        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        File.Delete(temp);
        return output.Trim();
    }

    /// <summary>
    /// Loads only the function definitions of a generated script (without running its install logic) and returns the
    /// output of <c>Get-PackageDestination</c>, so the destination resolution can be tested in isolation.
    /// </summary>
    public static string ResolveDestination(string scriptPath)
    {
        var temp = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(scriptPath)!, "resolve.ps1");
        File.WriteAllText(temp,
            "$ast = [System.Management.Automation.Language.Parser]::ParseFile($args[0], [ref]$null, [ref]$null)\r\n" +
            "foreach ($function in $ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $false)) {\r\n" +
            "    . ([scriptblock]::Create($function.Extent.Text))\r\n" +
            "}\r\n" +
            "$script:SignedInUser = $null\r\n" +
            "Get-PackageDestination\r\n");
        var info = new ProcessStartInfo(Executable)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        info.Environment.Remove("PSModulePath");
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", temp, scriptPath })
        {
            info.ArgumentList.Add(argument);
        }

        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        File.Delete(temp);
        return output.Trim().Length > 0 ? output.Trim() : throw new InvalidOperationException("No destination resolved. " + error);
    }

    /// <summary>
    /// Loads only the function definitions of a generated script, then runs <paramref name="body"/> (which may replace
    /// cmdlets such as Get-Service with fakes by defining functions of the same name). Returns standard output.
    /// </summary>
    public static string RunWithFunctions(string scriptPath, string body)
    {
        var temp = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(scriptPath)!, "functions-" + Guid.NewGuid().ToString("N")[..6] + ".ps1");
        File.WriteAllText(temp,
            "$ast = [System.Management.Automation.Language.Parser]::ParseFile($args[0], [ref]$null, [ref]$null)\r\n" +
            "foreach ($function in $ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $false)) {\r\n" +
            "    . ([scriptblock]::Create($function.Extent.Text))\r\n" +
            "}\r\n" + body + "\r\n", new UTF8Encoding(true));
        var info = new ProcessStartInfo(Executable)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        info.Environment.Remove("PSModulePath");
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", temp, scriptPath })
        {
            info.ArgumentList.Add(argument);
        }

        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        File.Delete(temp);
        return output.Result + error.Result;
    }

    /// <summary>Returns every string constant in a script, as PowerShell itself interprets it.</summary>
    public static IReadOnlyList<string> StringConstants(string scriptPath)
    {
        var temp = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(scriptPath)!, "constants.ps1");
        File.WriteAllText(temp,
            "$ast = [System.Management.Automation.Language.Parser]::ParseFile($args[0], [ref]$null, [ref]$null)\r\n" +
            "$ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.StringConstantExpressionAst] }, $true) | " +
            "ForEach-Object { [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($_.Value)) }\r\n");
        var info = new ProcessStartInfo(Executable)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            CreateNoWindow = true,
        };
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", temp, scriptPath })
        {
            info.ArgumentList.Add(argument);
        }

        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        File.Delete(temp);
        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(b => Encoding.UTF8.GetString(Convert.FromBase64String(b)))
            .ToList();
    }
}

internal sealed class FakeVerifier(bool trusted, string organisation = SignatureCheckResult.MicrosoftOrganisation) : IAuthenticodeVerifier
{
    public SignatureCheckResult Verify(string filePath) =>
        trusted
            ? new SignatureCheckResult(true, "CN=" + organisation + ", O=" + organisation, organisation, "Signed")
            : new SignatureCheckResult(false, null, null, "The file is not signed.");
}

internal sealed class FakeToolService(bool ready, string? path = null) : IContentPrepToolService
{
    public string ToolPath { get; } = path ?? "C:\\fake\\IntuneWinAppUtil.exe";

    public ToolStatus GetStatus() => new(
        ToolPath,
        ready,
        "1.0",
        ContentPrepToolInfo.PinnedSha256,
        ready ? new SignatureCheckResult(true, "O=Microsoft Corporation", SignatureCheckResult.MicrosoftOrganisation, "ok") : null);

    public Task<ToolStatus> DownloadAsync(IProgress<double>? progress, CancellationToken cancellationToken) => Task.FromResult(GetStatus());

    public Task<ToolStatus> ImportAsync(string sourcePath, CancellationToken cancellationToken) => Task.FromResult(GetStatus());
}

internal static class TestPaths
{
    public static AppPaths Create(TempDirectory temp) => new(temp.Combine("appdata"));

    public static NullLogger<T> Logger<T>() => NullLogger<T>.Instance;

    /// <summary>Path to a genuine copy of IntuneWinAppUtil.exe for end-to-end tests, if one is available.</summary>
    public static string? RealToolPath()
    {
        var fromEnvironment = Environment.GetEnvironmentVariable("PACKAGEPILOT_TEST_TOOL");
        if (!string.IsNullOrEmpty(fromEnvironment) && File.Exists(fromEnvironment))
        {
            return fromEnvironment;
        }

        var installed = new AppPaths().ContentPrepToolPath;
        return File.Exists(installed) ? installed : null;
    }
}
