// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

using CommunityToolkit.Mvvm.ComponentModel;
using PackagePilot.Core.Installation;

namespace PackagePilot.Presentation.ViewModels;

/// <summary>One editable step before or after the installer. Which fields show depends on the kind.</summary>
public sealed partial class InstallStepViewModel : ObservableObject
{
    public static IReadOnlyList<Choice<InstallStepKind>> Kinds { get; } =
    [
        new(InstallStepKind.StopProcesses, "Force-close apps", "Ends running processes so files are not in use."),
        new(InstallStepKind.StopServices, "Stop services", "Stops Windows services; ends a service's own process if it will not stop."),
        new(InstallStepKind.UninstallByName, "Uninstall previous version", "Finds installed apps by name and runs their uninstaller."),
        new(InstallStepKind.RunUninstaller, "Run an uninstaller", "Runs a specific uninstaller when it exists."),
        new(InstallStepKind.RemoveFolders, "Delete folders", "Removes leftover folders of an old version."),
        new(InstallStepKind.RunCommand, "Run a command", "Runs a program, for example to import configuration or a licence."),
        new(InstallStepKind.CopyFiles, "Copy package files", "Copies a supporting file or folder to a folder on the device."),
        new(InstallStepKind.StartServices, "Start services", "Starts services that are stopped; running and disabled ones are left alone."),
        new(InstallStepKind.RestartServices, "Restart services", "Restarts (or starts) Windows services."),
        new(InstallStepKind.Wait, "Wait", "Pauses for a few seconds."),
    ];

    public InstallStepViewModel(InstallStep step)
    {
        ArgumentNullException.ThrowIfNull(step);
        Kind = step.Kind;
        Names = step.Names;
        Path = step.Path;
        Arguments = step.Arguments;
        Destination = step.Destination;
        Seconds = step.Seconds;
        ContinueOnError = step.ContinueOnError;
        OnlyIfExists = step.OnlyIfExists;
        SuccessExitCodes = step.SuccessExitCodes;
        CopyContents = step.CopyContents;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KindLabel), nameof(KindDescription), nameof(Glyph), nameof(ShowNames), nameof(NamesLabel), nameof(NamesPlaceholder),
        nameof(ShowPath), nameof(PathLabel), nameof(PathPlaceholder), nameof(ShowArguments), nameof(ShowDestination), nameof(ShowSeconds), nameof(ShowOnlyIfExists), nameof(ShowSuccessExitCodes), nameof(SuccessExitCodesPlaceholder), nameof(ShowCopyContents))]
    public partial InstallStepKind Kind { get; set; }

    [ObservableProperty]
    public partial string Names { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Path { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Arguments { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Destination { get; set; } = string.Empty;

    [ObservableProperty]
    public partial double Seconds { get; set; }

    [ObservableProperty]
    public partial bool ContinueOnError { get; set; }

    [ObservableProperty]
    public partial bool OnlyIfExists { get; set; }

    /// <summary>Success exit codes for programs; empty means the default shown as the placeholder.</summary>
    [ObservableProperty]
    public partial string SuccessExitCodes { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool CopyContents { get; set; }

    /// <summary>Position in its list (1-based), for the step header.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Header))]
    public partial int Number { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? Error { get; set; }

    /// <summary>For x:Bind visibility (binding functions are not called with null).</summary>
    public bool HasError => Error is not null;

    [ObservableProperty]
    public partial string Summary { get; set; } = string.Empty;

    public string Header => $"{Number}. {KindLabel}";

    public string KindLabel => Kinds.First(k => k.Value == Kind).Label;

    public string KindDescription => Kinds.First(k => k.Value == Kind).Description ?? string.Empty;

    /// <summary>Segoe Fluent Icons glyph for the step kind.</summary>
    public string Glyph => char.ConvertFromUtf32(Kind switch
    {
        InstallStepKind.StopProcesses => 0xE711,
        InstallStepKind.StopServices => 0xE71A,
        InstallStepKind.UninstallByName => 0xE74D,
        InstallStepKind.RunUninstaller => 0xE74D,
        InstallStepKind.RemoveFolders => 0xE8B7,
        InstallStepKind.RunCommand => 0xE756,
        InstallStepKind.CopyFiles => 0xE8C8,
        InstallStepKind.RestartServices => 0xE72C,
        InstallStepKind.StartServices => 0xE768,
        _ => 0xE916,
    });

    public bool ShowNames => Kind is InstallStepKind.StopProcesses or InstallStepKind.StopServices or InstallStepKind.RestartServices or InstallStepKind.StartServices
        or InstallStepKind.UninstallByName or InstallStepKind.RemoveFolders;

    public string NamesLabel => Kind switch
    {
        InstallStepKind.StopProcesses => "Process names (one per line, * allowed)",
        InstallStepKind.StopServices or InstallStepKind.RestartServices or InstallStepKind.StartServices => "Service names (one per line, * allowed)",
        InstallStepKind.UninstallByName => "Installed app names (one per line, * allowed)",
        InstallStepKind.RemoveFolders => "Folders (one per line)",
        _ => string.Empty,
    };

    public string NamesPlaceholder => Kind switch
    {
        InstallStepKind.StopProcesses => "fabrikam*",
        InstallStepKind.StopServices or InstallStepKind.RestartServices or InstallStepKind.StartServices => "FabrikamService, *Adobe*",
        InstallStepKind.UninstallByName => "Fabrikam*",
        InstallStepKind.RemoveFolders => "%ProgramFiles%\\Fabrikam",
        _ => string.Empty,
    };

    public bool ShowPath => Kind is InstallStepKind.RunUninstaller or InstallStepKind.RunCommand or InstallStepKind.CopyFiles;

    public string PathLabel => Kind switch
    {
        InstallStepKind.RunUninstaller => "Uninstaller",
        InstallStepKind.RunCommand => "Program",
        InstallStepKind.CopyFiles => "Supporting file or folder (its name, or * for everything in the package)",
        _ => string.Empty,
    };

    public string PathPlaceholder => Kind switch
    {
        InstallStepKind.RunUninstaller => "%ProgramFiles%\\Fabrikam\\uninstall.exe",
        InstallStepKind.RunCommand => "%ProgramFiles%\\Fabrikam\\fabrikam-cli.exe",
        InstallStepKind.CopyFiles => "config.json",
        _ => string.Empty,
    };

    public bool ShowArguments => Kind is InstallStepKind.RunUninstaller or InstallStepKind.RunCommand or InstallStepKind.UninstallByName;

    public bool ShowDestination => Kind == InstallStepKind.CopyFiles;

    public bool ShowSeconds => Kind == InstallStepKind.Wait;

    public bool ShowOnlyIfExists => Kind == InstallStepKind.RunCommand;

    public bool ShowSuccessExitCodes => Kind is InstallStepKind.RunCommand or InstallStepKind.RunUninstaller;

    public string SuccessExitCodesPlaceholder => InstallStep.DefaultSuccessExitCodes(Kind);

    public bool ShowCopyContents => Kind == InstallStepKind.CopyFiles;

    public string AutomationName => $"Step {Header}";

    public InstallStep ToStep() => new()
    {
        Kind = Kind,
        Names = Names,
        Path = Path.Trim(),
        Arguments = Arguments.Trim(),
        Destination = Destination.Trim(),
        Seconds = double.IsNaN(Seconds) ? 0 : (int)Math.Round(Seconds),
        ContinueOnError = ContinueOnError,
        OnlyIfExists = OnlyIfExists,
        SuccessExitCodes = SuccessExitCodes.Trim(),
        CopyContents = CopyContents,
    };
}
