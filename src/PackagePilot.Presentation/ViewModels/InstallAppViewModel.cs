// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using PackagePilot.Core;
using PackagePilot.Core.Installation;
using PackagePilot.Core.Models;
using PackagePilot.Core.Packaging;
using PackagePilot.Core.Scripts;
using PackagePilot.Core.Settings;
using PackagePilot.Core.Tooling;
using PackagePilot.Core.Validation;
using PackagePilot.Presentation.Services;

namespace PackagePilot.Presentation.ViewModels;

/// <summary>A file in the review list.</summary>
public sealed record ReviewFile(string Name, string Detail, string Glyph);

/// <summary>State and commands for the Install app page: wraps an installer with configurable steps.</summary>
public sealed partial class InstallAppViewModel : StatusViewModelBase
{
    private readonly IAppPackageBuilder _builder;
    private readonly IDialogService _dialogs;
    private readonly IShellService _shell;
    private readonly IClipboardService _clipboard;
    private readonly INavigationService _navigation;
    private readonly ISettingsStore _settings;
    private readonly IAuthenticodeVerifier _verifier;
    private readonly ILogger<InstallAppViewModel> _logger;
    private readonly Dictionary<string, string> _autoFilled = new(StringComparer.Ordinal);
    private bool _suspend;

    public InstallAppViewModel(
        IAppPackageBuilder builder,
        IDialogService dialogs,
        IShellService shell,
        IClipboardService clipboard,
        INavigationService navigation,
        ISettingsStore settings,
        IAuthenticodeVerifier verifier,
        ToolStateViewModel toolState,
        ILogger<InstallAppViewModel> logger)
    {
        _builder = builder;
        _dialogs = dialogs;
        _shell = shell;
        _clipboard = clipboard;
        _navigation = navigation;
        _settings = settings;
        _verifier = verifier;
        _logger = logger;
        ToolState = toolState;
        ToolState.PropertyChanged += (_, _) => OnPropertyChanged(nameof(ShowToolWarning));

        SupportingItems.CollectionChanged += (_, _) => OnContentChanged();
        BeforeSteps.CollectionChanged += OnStepsChanged;
        AfterSteps.CollectionChanged += OnStepsChanged;
        _suspend = true;
        OutputFolder = settings.Current.OutputFolder ?? AppPaths.DefaultOutputDirectory;
        _suspend = false;
        Revalidate();
    }

    public ToolStateViewModel ToolState { get; }

    public bool ShowToolWarning => ToolState.Status is not null && !ToolState.IsReady;

    /// <summary>Always System (standard users are often blocked from running PowerShell).</summary>
    public static string InstallBehavior => "System";

    // ---- App details ---------------------------------------------------------------------------------------

    [ObservableProperty]
    public partial string Name { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Version { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Publisher { get; set; } = string.Empty;

    // ---- Installer -----------------------------------------------------------------------------------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasInstaller), nameof(InstallerFileName), nameof(IsMsiInstaller))]
    public partial string InstallerPath { get; private set; } = string.Empty;

    public bool HasInstaller => InstallerPath.Length > 0;

    /// <summary>The installer path as typed or pasted; a complete path to a supported file selects it.</summary>
    [ObservableProperty]
    public partial string InstallerPathInput { get; set; } = string.Empty;

    partial void OnInstallerPathInputChanged(string value)
    {
        var path = value.Trim().Trim('"');
        if (path.Length == 0)
        {
            InstallerPath = string.Empty;
            InstallerDetails = "Choose an .exe, .msi, .ps1, .cmd or .bat installer.";
            InstallerSignature = string.Empty;
            return;
        }

        try
        {
            if (Path.IsPathFullyQualified(path) && File.Exists(path) && InstallerInspector.KindFromPath(path) is not null
                && !string.Equals(Path.GetFullPath(path), InstallerPath, StringComparison.OrdinalIgnoreCase))
            {
                _ = SetInstallerAsync(path);
            }
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
        {
            // Not a usable path yet (the user is still typing).
        }
    }

    public string InstallerFileName => HasInstaller ? System.IO.Path.GetFileName(InstallerPath) : "No installer selected";

    public bool IsMsiInstaller => InstallerInspector.KindFromPath(InstallerPath) == InstallerKind.Msi;

    [ObservableProperty]
    public partial string InstallerDetails { get; private set; } = "Choose an .exe, .msi, .ps1, .cmd or .bat installer.";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasInstallerSignature))]
    public partial string InstallerSignature { get; private set; } = string.Empty;

    public bool HasInstallerSignature => InstallerSignature.Length > 0;

    [ObservableProperty]
    public partial bool IsInstallerSigned { get; private set; }

    [ObservableProperty]
    public partial bool IsInspecting { get; private set; }

    [ObservableProperty]
    public partial string InstallerArguments { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSuggestedArguments))]
    public partial string SuggestedArguments { get; private set; } = string.Empty;

    public bool HasSuggestedArguments => SuggestedArguments.Length > 0;

    [ObservableProperty]
    public partial bool WriteInstallerLog { get; set; } = true;

    public ObservableCollection<ContentItemViewModel> SupportingItems { get; } = [];

    public bool HasSupportingItems => SupportingItems.Count > 0;

    // ---- Steps ---------------------------------------------------------------------------------------------

    public ObservableCollection<InstallStepViewModel> BeforeSteps { get; } = [];

    public ObservableCollection<InstallStepViewModel> AfterSteps { get; } = [];

    public bool HasBeforeSteps => BeforeSteps.Count > 0;

    public bool HasAfterSteps => AfterSteps.Count > 0;

    public static IReadOnlyList<Choice<InstallStepKind>> StepKinds => InstallStepViewModel.Kinds;

    // ---- Options -------------------------------------------------------------------------------------------

    [ObservableProperty]
    public partial string SuccessExitCodes { get; set; } = "0, 3010, 1641";

    public IReadOnlyList<Choice<RestartBehavior>> RestartBehaviors { get; } =
    [
        new(RestartBehavior.FollowInstaller, "Restart only if the installer asks", "Passes on 3010 or 1641 from the installer; otherwise 0."),
        new(RestartBehavior.None, "Never restart", "Always returns 0."),
        new(RestartBehavior.RequestRestart, "Restart the device (soft, 3010)", "Intune restarts the device under the assignment's restart settings, with the user's grace period."),
        new(RestartBehavior.ForceRestart, "Force a device restart (hard, 1641)", "Intune restarts the device straight after installation."),
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RestartDescription))]
    public partial int RestartBehaviorIndex { get; set; }

    public string RestartDescription => RestartBehaviors[Math.Clamp(RestartBehaviorIndex, 0, RestartBehaviors.Count - 1)].Description ?? string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLicenseKey))]
    public partial string LicenseKey { get; set; } = string.Empty;

    public bool HasLicenseKey => LicenseKey.Length > 0;

    // ---- Detection -----------------------------------------------------------------------------------------

    public IReadOnlyList<Choice<DetectionKind>> DetectionKinds { get; } =
    [
        new(DetectionKind.InstalledApp, "Installed app (Apps & features)"),
        new(DetectionKind.File, "File exists"),
        new(DetectionKind.MsiProductCode, "MSI product code"),
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDetectionInstalledApp), nameof(IsDetectionFile), nameof(IsDetectionMsi), nameof(ShowDetectionVersion))]
    public partial int DetectionKindIndex { get; set; }

    public bool IsDetectionInstalledApp => DetectionKindIndex == 0;

    public bool IsDetectionFile => DetectionKindIndex == 1;

    public bool IsDetectionMsi => DetectionKindIndex == 2;

    public bool ShowDetectionVersion => DetectionKindIndex != 2;

    [ObservableProperty]
    public partial string DetectionDisplayName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string DetectionMinimumVersion { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string DetectionFilePath { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string DetectionProductCode { get; set; } = string.Empty;

    // ---- Uninstall -----------------------------------------------------------------------------------------

    public IReadOnlyList<Choice<UninstallKind>> UninstallKinds { get; } =
    [
        new(UninstallKind.InstalledApp, "Use the app's registered uninstaller"),
        new(UninstallKind.RunUninstaller, "Run a specific uninstaller"),
        new(UninstallKind.MsiProductCode, "Remove an MSI product code"),
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUninstallInstalledApp), nameof(IsUninstallRun), nameof(IsUninstallMsi), nameof(ShowUninstallArguments))]
    public partial int UninstallKindIndex { get; set; }

    public bool IsUninstallInstalledApp => UninstallKindIndex == 0;

    public bool IsUninstallRun => UninstallKindIndex == 1;

    public bool IsUninstallMsi => UninstallKindIndex == 2;

    public bool ShowUninstallArguments => UninstallKindIndex != 2;

    [ObservableProperty]
    public partial string UninstallDisplayName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string UninstallArguments { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string UninstallPath { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string UninstallProductCode { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string UninstallStopProcesses { get; set; } = string.Empty;

    // ---- Output --------------------------------------------------------------------------------------------

    [ObservableProperty]
    public partial string OutputFolder { get; set; } = string.Empty;

    // ---- Validation ----------------------------------------------------------------------------------------

    [ObservableProperty]
    public partial bool HasAttemptedBuild { get; private set; }

    public IReadOnlyList<ValidationIssue> Issues { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNameError))]
    public partial string? NameError { get; private set; }

    public bool HasNameError => NameError is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasVersionError))]
    public partial string? VersionError { get; private set; }

    public bool HasVersionError => VersionError is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPublisherError))]
    public partial string? PublisherError { get; private set; }

    public bool HasPublisherError => PublisherError is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasInstallerError))]
    public partial string? InstallerError { get; private set; }

    public bool HasInstallerError => InstallerError is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSupportingFilesError))]
    public partial string? SupportingFilesError { get; private set; }

    public bool HasSupportingFilesError => SupportingFilesError is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasExitCodesError))]
    public partial string? ExitCodesError { get; private set; }

    public bool HasExitCodesError => ExitCodesError is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLicenseKeyWarning))]
    public partial string? LicenseKeyWarning { get; private set; }

    public bool HasLicenseKeyWarning => LicenseKeyWarning is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDetectionError))]
    public partial string? DetectionError { get; private set; }

    public bool HasDetectionError => DetectionError is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUninstallError))]
    public partial string? UninstallError { get; private set; }

    public bool HasUninstallError => UninstallError is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOutputFolderError))]
    public partial string? OutputFolderError { get; private set; }

    public bool HasOutputFolderError => OutputFolderError is not null;

    // ---- Review --------------------------------------------------------------------------------------------

    [ObservableProperty]
    public partial IReadOnlyList<ReviewFile> ReviewFiles { get; private set; } = [];

    [ObservableProperty]
    public partial string ReviewFilesSummary { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial IReadOnlyList<string> ReviewSteps { get; private set; } = [];

    [ObservableProperty]
    public partial string ReviewDetection { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string ReviewUninstall { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReviewProblems))]
    public partial string ReviewProblems { get; private set; } = string.Empty;

    public bool HasReviewProblems => ReviewProblems.Length > 0;

    [ObservableProperty]
    public partial string InstallScriptPreview { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string DetectionScriptPreview { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string UninstallScriptPreview { get; private set; } = string.Empty;

    /// <summary>0 = Install.ps1, 1 = Detect.ps1, 2 = Uninstall.ps1.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedScript), nameof(SelectedScriptName))]
    public partial int SelectedScriptIndex { get; set; }

    public string SelectedScript => SelectedScriptIndex switch
    {
        1 => DetectionScriptPreview,
        2 => UninstallScriptPreview,
        _ => InstallScriptPreview,
    };

    public string SelectedScriptName => SelectedScriptIndex switch
    {
        1 => IntuneCommands.DetectionScriptName,
        2 => IntuneCommands.UninstallScriptName,
        _ => IntuneCommands.InstallScriptName,
    };

    public static string InstallCommand => IntuneCommands.Install;

    public static string UninstallCommand => IntuneCommands.Uninstall;

    // ---- Build state ---------------------------------------------------------------------------------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    public partial bool IsBuilding { get; private set; }

    public bool IsIdle => !IsBuilding;

    [ObservableProperty]
    public partial double BuildProgress { get; private set; }

    [ObservableProperty]
    public partial bool IsBuildProgressIndeterminate { get; private set; }

    [ObservableProperty]
    public partial string BuildStatusText { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasResult))]
    public partial BuildResultViewModel? LastResult { get; private set; }

    public bool HasResult => LastResult is not null;

    // ---- Change tracking -----------------------------------------------------------------------------------

    private static readonly HashSet<string> TrackedProperties = new(StringComparer.Ordinal)
    {
        nameof(Name), nameof(Version), nameof(Publisher), nameof(InstallerPath), nameof(InstallerArguments), nameof(WriteInstallerLog),
        nameof(SuccessExitCodes), nameof(RestartBehaviorIndex), nameof(LicenseKey), nameof(DetectionKindIndex), nameof(DetectionDisplayName),
        nameof(DetectionMinimumVersion), nameof(DetectionFilePath), nameof(DetectionProductCode), nameof(UninstallKindIndex),
        nameof(UninstallDisplayName), nameof(UninstallArguments), nameof(UninstallPath), nameof(UninstallProductCode),
        nameof(UninstallStopProcesses), nameof(OutputFolder),
    };

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is { } name && TrackedProperties.Contains(name))
        {
            // The output folder is a preference and the licence key is never saved, so neither makes the definition unsaved.
            if (name is not nameof(OutputFolder) and not nameof(LicenseKey))
            {
                MarkDirty();
            }

            Revalidate();
        }

        if (e.PropertyName is nameof(InstallScriptPreview) or nameof(DetectionScriptPreview) or nameof(UninstallScriptPreview))
        {
            OnPropertyChanged(nameof(SelectedScript));
        }
    }

    private void OnContentChanged()
    {
        OnPropertyChanged(nameof(HasSupportingItems));
        MarkDirty();
        Revalidate();
    }

    private void OnStepsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (var step in e.OldItems?.OfType<InstallStepViewModel>() ?? [])
        {
            step.PropertyChanged -= OnStepPropertyChanged;
        }

        foreach (var step in e.NewItems?.OfType<InstallStepViewModel>() ?? [])
        {
            step.PropertyChanged += OnStepPropertyChanged;
        }

        if (e.Action == NotifyCollectionChangedAction.Reset && sender is ObservableCollection<InstallStepViewModel> list)
        {
            foreach (var step in list)
            {
                step.PropertyChanged -= OnStepPropertyChanged;
                step.PropertyChanged += OnStepPropertyChanged;
            }
        }

        OnPropertyChanged(nameof(HasBeforeSteps));
        OnPropertyChanged(nameof(HasAfterSteps));
        MarkDirty();
        Revalidate();
    }

    private void OnStepPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(InstallStepViewModel.Names) or nameof(InstallStepViewModel.Path) or nameof(InstallStepViewModel.Arguments)
            or nameof(InstallStepViewModel.Destination) or nameof(InstallStepViewModel.Seconds) or nameof(InstallStepViewModel.ContinueOnError)
            or nameof(InstallStepViewModel.OnlyIfExists) or nameof(InstallStepViewModel.SuccessExitCodes)
            or nameof(InstallStepViewModel.CopyContents))
        {
            MarkDirty();
            Revalidate();
        }
    }

    public AppInstallDefinition ToDefinition() => new()
    {
        Name = Name.Trim(),
        Version = Version.Trim(),
        Publisher = Publisher.Trim(),
        InstallerPath = InstallerPath,
        InstallerKind = InstallerInspector.KindFromPath(InstallerPath) ?? InstallerKind.Exe,
        InstallerArguments = InstallerArguments.Trim(),
        SupportingItems = SupportingItems.Select(i => i.Item).ToList(),
        BeforeSteps = BeforeSteps.Select(s => s.ToStep()).ToList(),
        AfterSteps = AfterSteps.Select(s => s.ToStep()).ToList(),
        SuccessExitCodes = SuccessExitCodes,
        RestartBehavior = RestartBehaviors[Math.Clamp(RestartBehaviorIndex, 0, RestartBehaviors.Count - 1)].Value,
        WriteInstallerLog = WriteInstallerLog,
        LicenseKey = LicenseKey.Trim(),
        Detection = new AppDetection
        {
            Kind = DetectionKinds[Math.Clamp(DetectionKindIndex, 0, DetectionKinds.Count - 1)].Value,
            DisplayName = DetectionDisplayName.Trim(),
            MinimumVersion = DetectionMinimumVersion.Trim(),
            FilePath = DetectionFilePath.Trim(),
            ProductCode = DetectionProductCode.Trim(),
        },
        Uninstall = new AppUninstall
        {
            Kind = UninstallKinds[Math.Clamp(UninstallKindIndex, 0, UninstallKinds.Count - 1)].Value,
            DisplayName = UninstallDisplayName.Trim(),
            Arguments = UninstallArguments.Trim(),
            Path = UninstallPath.Trim(),
            ProductCode = UninstallProductCode.Trim(),
            StopProcesses = UninstallStopProcesses,
        },
    };

    /// <summary>Recomputes validation, the review panel and the script previews. Empty required fields are flagged after a build attempt.</summary>
    public void Revalidate()
    {
        if (_suspend)
        {
            return;
        }

        var definition = ToDefinition();
        Issues = AppInstallValidator.Validate(definition, OutputFolder);

        string? First(PackageField field, ValidationSeverity severity = ValidationSeverity.Error) =>
            Issues.FirstOrDefault(i => i.Field == field && i.Severity == severity)?.Message;

        NameError = HasAttemptedBuild || Name.Length > 0 ? First(PackageField.Name) : null;
        VersionError = First(PackageField.Version);
        PublisherError = First(PackageField.Publisher);
        InstallerError = HasAttemptedBuild || HasInstaller ? First(PackageField.Installer) : null;
        SupportingFilesError = First(PackageField.SupportingFiles);
        ExitCodesError = First(PackageField.ExitCodes);
        LicenseKeyWarning = First(PackageField.LicenseKey) ?? First(PackageField.LicenseKey, ValidationSeverity.Warning);
        var detectionStarted = HasAttemptedBuild || DetectionDisplayName.Length > 0 || DetectionFilePath.Length > 0 || DetectionProductCode.Length > 0 || DetectionMinimumVersion.Length > 0;
        DetectionError = detectionStarted ? First(PackageField.Detection) : null;
        var uninstallStarted = HasAttemptedBuild || UninstallDisplayName.Length > 0 || UninstallPath.Length > 0 || UninstallProductCode.Length > 0 || UninstallStopProcesses.Length > 0;
        UninstallError = uninstallStarted ? First(PackageField.Uninstall) : null;
        OutputFolderError = First(PackageField.OutputFolder);

        UpdateSteps(BeforeSteps, definition);
        UpdateSteps(AfterSteps, definition);
        UpdateReview(definition);
    }

    private static void UpdateSteps(ObservableCollection<InstallStepViewModel> steps, AppInstallDefinition definition)
    {
        for (var i = 0; i < steps.Count; i++)
        {
            var step = steps[i].ToStep();
            steps[i].Number = i + 1;
            steps[i].Error = AppInstallValidator.ValidateStep(step, definition);
            steps[i].Summary = AppInstallScriptGenerator.DescribeStep(step, definition);
        }
    }

    private void UpdateReview(AppInstallDefinition definition)
    {
        var files = new List<ReviewFile>();
        long total = 0;
        if (HasInstaller)
        {
            var size = TryGetLength(InstallerPath);
            total += size ?? 0;
            files.Add(new ReviewFile(definition.InstallerFileName, "Installer" + (size is null ? string.Empty : " · " + PackageBuilder.FormatBytes(size.Value)), FileGlyph));
        }

        foreach (var item in SupportingItems)
        {
            if (item.IsDirectory)
            {
                files.Add(new ReviewFile(item.Name + "\\", "Folder and everything in it", item.Glyph));
                continue;
            }

            var size = TryGetLength(item.SourcePath);
            total += size ?? 0;
            files.Add(new ReviewFile(item.Name, "Supporting file" + (size is null ? string.Empty : " · " + PackageBuilder.FormatBytes(size.Value)), item.Glyph));
        }

        ReviewFiles = files;
        ReviewFilesSummary = files.Count == 0
            ? "Nothing selected yet."
            : string.Format(CultureInfo.CurrentCulture, "{0} item{1} in Files\\ plus Install.ps1 and Uninstall.ps1{2}",
                files.Count, files.Count == 1 ? string.Empty : "s",
                SupportingItems.Any(i => i.IsDirectory) ? string.Empty : " · " + PackageBuilder.FormatBytes(total));
        ReviewSteps = AppInstallScriptGenerator.DescribeInstall(definition).Select((s, i) => $"{i + 1}. {s}").ToList();
        ReviewDetection = AppInstallScriptGenerator.DescribeDetection(definition.Detection);
        ReviewUninstall = AppInstallScriptGenerator.DescribeUninstall(definition.Uninstall);

        var problems = Issues.Count(i => i.Severity == ValidationSeverity.Error);
        ReviewProblems = problems == 0 ? string.Empty : $"{problems} setting{(problems == 1 ? " needs" : "s need")} attention before you can build.";

        var preview = AppInstallScriptGenerator.Preview(definition, AppInfo.Version);
        InstallScriptPreview = preview.Install;
        DetectionScriptPreview = preview.Detection;
        UninstallScriptPreview = preview.Uninstall;
    }

    private static long? TryGetLength(string path)
    {
        try
        {
            return File.Exists(path) ? new FileInfo(path).Length : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static readonly string FileGlyph = char.ConvertFromUtf32(0xE8A5);

    // ---- Installer commands --------------------------------------------------------------------------------

    [RelayCommand]
    private async Task BrowseInstallerAsync()
    {
        var path = await _dialogs.PickInstallerAsync();
        if (path is not null)
        {
            await SetInstallerAsync(path);
        }
    }

    /// <summary>
    /// Selects the installer and shows what can be learned from it. With <paramref name="applySuggestions"/>, also fills in
    /// fields that are empty or were filled automatically (not when reopening a saved definition).
    /// </summary>
    public async Task SetInstallerAsync(string path, bool applySuggestions = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (InstallerInspector.KindFromPath(path) is null)
        {
            Status = new StatusMessage(StatusSeverity.Warning, "Unsupported installer", "Choose an .exe, .msi, .ps1, .cmd or .bat file.");
            return;
        }

        InstallerPath = Path.GetFullPath(path);
        if (!string.Equals(InstallerPathInput.Trim().Trim('"'), InstallerPath, StringComparison.OrdinalIgnoreCase))
        {
            InstallerPathInput = InstallerPath;
        }

        IsInspecting = true;
        InstallerDetails = "Reading the installer…";
        try
        {
            var (info, signature) = await Task.Run(() => (InstallerInspector.Inspect(InstallerPath), _verifier.Verify(InstallerPath)));
            ApplyInspection(info, applySuggestions);
            IsInstallerSigned = signature.IsValid;
            InstallerSignature = signature.IsValid
                ? "Signed by " + (signature.SignerOrganisation ?? signature.SignerSubject ?? "a trusted publisher")
                : "Not signed or the signature is not valid: " + signature.Message;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            InstallerDetails = "The installer could not be read: " + ex.Message;
            InstallerSignature = string.Empty;
        }
        finally
        {
            IsInspecting = false;
        }
    }

    private void ApplyInspection(InstallerInfo info, bool applySuggestions)
    {
        var parts = new List<string> { info.FrameworkDescription };
        if (info.ProductName is not null)
        {
            parts.Add(info.ProductName + (info.ProductVersion is null ? string.Empty : " " + info.ProductVersion));
        }

        if (info.Publisher is not null)
        {
            parts.Add(info.Publisher);
        }

        InstallerDetails = string.Join(" · ", parts);

        var suggested = info.SuggestedArguments;
        if (suggested.Length > 0 && WriteInstallerLog)
        {
            suggested += info.Framework switch
            {
                InstallerFramework.InnoSetup => " /LOG=\"{InstallerLog}\"",
                InstallerFramework.WixBurn => " /log \"{InstallerLog}\"",
                _ => string.Empty,
            };
        }

        SuggestedArguments = suggested;
        if (!applySuggestions)
        {
            return;
        }

        var name = CleanName(info.ProductName);
        var version = info.ProductVersion is not null && System.Version.TryParse(info.ProductVersion.Split(' ')[0], out var parsed) ? parsed.ToString() : null;

        AutoFill(nameof(Name), Name, name, v => Name = v);
        AutoFill(nameof(Version), Version, version is null ? null : CleanVersion(version), v => Version = v);
        AutoFill(nameof(Publisher), Publisher, info.Publisher, v => Publisher = v);
        AutoFill(nameof(InstallerArguments), InstallerArguments, suggested.Length > 0 ? suggested : null, v => InstallerArguments = v);

        if (info.Framework == InstallerFramework.Msi && info.MsiProductCode is not null)
        {
            if (!IsUserSet(nameof(DetectionProductCode), DetectionProductCode))
            {
                DetectionKindIndex = 2;
            }

            if (!IsUserSet(nameof(UninstallProductCode), UninstallProductCode))
            {
                UninstallKindIndex = 2;
            }

            AutoFill(nameof(DetectionProductCode), DetectionProductCode, info.MsiProductCode, v => DetectionProductCode = v);
            AutoFill(nameof(UninstallProductCode), UninstallProductCode, info.MsiProductCode, v => UninstallProductCode = v);
            return;
        }

        if (info.Kind != InstallerKind.Exe)
        {
            return;
        }

        AutoFill(nameof(UninstallArguments), UninstallArguments, SuggestedUninstallArguments(info.Framework), v => UninstallArguments = v);
        if (info.ProductName is not null)
        {
            var pattern = info.ProductName.Trim() + "*";
            AutoFill(nameof(DetectionDisplayName), DetectionDisplayName, pattern, v => DetectionDisplayName = v);
            AutoFill(nameof(DetectionMinimumVersion), DetectionMinimumVersion, version, v => DetectionMinimumVersion = v);
            AutoFill(nameof(UninstallDisplayName), UninstallDisplayName, pattern, v => UninstallDisplayName = v);
        }
    }

    /// <summary>Silent switches for an app's registered (non-quiet) uninstall command.</summary>
    public static string? SuggestedUninstallArguments(InstallerFramework framework) => framework switch
    {
        InstallerFramework.Nsis => "/S",
        InstallerFramework.InnoSetup => "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART",
        InstallerFramework.WixBurn => "/quiet /norestart",
        _ => null,
    };

    private bool IsUserSet(string key, string current) =>
        current.Length > 0 && !(_autoFilled.TryGetValue(key, out var auto) && auto == current);

    private void AutoFill(string key, string current, string? value, Action<string> set)
    {
        if (value is null || IsUserSet(key, current))
        {
            return;
        }

        _autoFilled[key] = value;
        set(value);
    }

    private static string? CleanName(string? productName)
    {
        if (productName is null)
        {
            return null;
        }

        var cleaned = new string(productName.Where(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_' or '.' or '(' or ')' or '+').ToArray()).Trim().Trim('.');
        if (cleaned.Length > PackageValidator.MaxNameLength)
        {
            cleaned = cleaned[..PackageValidator.MaxNameLength].Trim();
        }

        return cleaned.Length == 0 ? null : cleaned;
    }

    private static string CleanVersion(string version) =>
        version.Length > PackageValidator.MaxVersionLength ? version[..PackageValidator.MaxVersionLength] : version;

    [RelayCommand]
    private void UseSuggestedArguments() => InstallerArguments = SuggestedArguments;

    [RelayCommand]
    private void InsertToken(string? token)
    {
        if (!string.IsNullOrEmpty(token) && AppInstallValidator.Tokens.Contains(token))
        {
            InstallerArguments = (InstallerArguments.TrimEnd() + " " + token).Trim();
        }
    }

    [RelayCommand]
    private async Task AddSupportingFilesAsync() => AddSupportingPaths(await _dialogs.PickFilesAsync());

    [RelayCommand]
    private async Task AddSupportingFolderAsync()
    {
        var folder = await _dialogs.PickFolderAsync();
        if (folder is not null)
        {
            AddSupportingPaths([folder]);
        }
    }

    public void AddSupportingPaths(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var skipped = new List<string>();
        foreach (var path in paths)
        {
            ContentItem item;
            try
            {
                item = ContentItem.FromPath(path);
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
            {
                skipped.Add(path);
                continue;
            }

            if (SupportingItems.Any(i => string.Equals(i.SourcePath, item.SourcePath, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            SupportingItems.Add(new ContentItemViewModel(item));
        }

        if (skipped.Count > 0)
        {
            Status = new StatusMessage(StatusSeverity.Warning, "Some items were not added", string.Join(Environment.NewLine, skipped));
        }
    }

    [RelayCommand]
    private void RemoveSupportingItem(ContentItemViewModel? item)
    {
        if (item is not null)
        {
            SupportingItems.Remove(item);
        }
    }

    // ---- Step commands -------------------------------------------------------------------------------------

    [RelayCommand]
    private void AddBeforeStep(string? kind) => AddStep(BeforeSteps, kind);

    [RelayCommand]
    private void AddAfterStep(string? kind) => AddStep(AfterSteps, kind);

    private void AddStep(ObservableCollection<InstallStepViewModel> list, string? kind)
    {
        if (!Enum.TryParse<InstallStepKind>(kind, out var parsed))
        {
            return;
        }

        list.Add(new InstallStepViewModel(DefaultStep(parsed)));
    }

    private InstallStep DefaultStep(InstallStepKind kind) => kind switch
    {
        InstallStepKind.UninstallByName => new InstallStep
        {
            Kind = kind,
            Names = UninstallDisplayName.Length > 0 ? UninstallDisplayName : DetectionDisplayName,
            Arguments = UninstallArguments,
        },
        InstallStepKind.StopProcesses => new InstallStep { Kind = kind, Names = UninstallStopProcesses },
        InstallStepKind.CopyFiles => new InstallStep { Kind = kind, Path = SupportingItems.FirstOrDefault()?.Name ?? string.Empty },
        _ => new InstallStep { Kind = kind },
    };

    /// <summary>Adds the usual "replace an older version" steps: close the app, then uninstall it.</summary>
    [RelayCommand]
    private void AddReplacePreviousVersionSteps()
    {
        var name = UninstallDisplayName.Length > 0 ? UninstallDisplayName : DetectionDisplayName;
        var processes = UninstallStopProcesses.Length > 0
            ? UninstallStopProcesses
            : name.Length > 0 ? name.TrimEnd('*').Split(' ')[0].ToLowerInvariant() + "*" : string.Empty;
        BeforeSteps.Insert(0, new InstallStepViewModel(new InstallStep { Kind = InstallStepKind.StopProcesses, Names = processes }));
        BeforeSteps.Insert(1, new InstallStepViewModel(new InstallStep { Kind = InstallStepKind.UninstallByName, Names = name, Arguments = UninstallArguments }));
    }

    [RelayCommand]
    private void RemoveStep(InstallStepViewModel? step)
    {
        if (step is not null && !BeforeSteps.Remove(step))
        {
            AfterSteps.Remove(step);
        }
    }

    [RelayCommand]
    private void MoveStepUp(InstallStepViewModel? step) => Move(step, -1);

    [RelayCommand]
    private void MoveStepDown(InstallStepViewModel? step) => Move(step, 1);

    private void Move(InstallStepViewModel? step, int offset)
    {
        if (step is null)
        {
            return;
        }

        var list = BeforeSteps.Contains(step) ? BeforeSteps : AfterSteps.Contains(step) ? AfterSteps : null;
        if (list is null)
        {
            return;
        }

        var index = list.IndexOf(step);
        var target = index + offset;
        if (target >= 0 && target < list.Count)
        {
            list.Move(index, target);
        }
        else if (offset < 0 && list == AfterSteps)
        {
            // Moving the first "after" step up puts it last before the installer.
            AfterSteps.Remove(step);
            BeforeSteps.Add(step);
        }
        else if (offset > 0 && list == BeforeSteps)
        {
            BeforeSteps.Remove(step);
            AfterSteps.Insert(0, step);
        }
    }

    // ---- Other commands ------------------------------------------------------------------------------------

    [RelayCommand]
    private async Task BrowseOutputFolderAsync()
    {
        var folder = await _dialogs.PickFolderAsync();
        if (folder is not null)
        {
            OutputFolder = folder;
            _settings.Save(_settings.Current with { OutputFolder = folder });
        }
    }

    [RelayCommand]
    private void CopySelectedScript()
    {
        _clipboard.SetText(SelectedScript);
        Status = new StatusMessage(StatusSeverity.Informational, SelectedScriptName + " copied",
            HasLicenseKey ? "The licence key is hidden in the copied preview." : "The script preview is on the clipboard.");
    }

    [RelayCommand]
    private void CopyInstallCommand() => CopyText(InstallCommand, "Install command copied");

    [RelayCommand]
    private void CopyUninstallCommand() => CopyText(UninstallCommand, "Uninstall command copied");

    private void CopyText(string text, string title)
    {
        _clipboard.SetText(text);
        Status = new StatusMessage(StatusSeverity.Informational, title, text);
    }

    [RelayCommand]
    private void OpenOutputFolder()
    {
        if (LastResult is not null)
        {
            _shell.RevealFile(LastResult.PackageFile);
        }
    }

    [RelayCommand]
    private void RevealDetectionScript()
    {
        if (LastResult is not null)
        {
            _shell.RevealFile(LastResult.DetectionScript);
        }
    }

    [RelayCommand]
    private void GoToSettings() => _navigation.NavigateToSettings();

    [RelayCommand]
    private void DismissStatus() => Status = null;

    // ---- Saved definitions (*.pkgapp) ----------------------------------------------------------------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProjectDisplayName))]
    public partial string? ProjectPath { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProjectDisplayName))]
    public partial bool IsDirty { get; private set; }

    public string ProjectDisplayName =>
        (ProjectPath is null ? "Untitled app" : Path.GetFileNameWithoutExtension(ProjectPath)) + (IsDirty ? " •" : string.Empty);

    private void MarkDirty()
    {
        if (!_suspend)
        {
            IsDirty = true;
        }
    }

    /// <summary>Clears the page for a new app (after confirming if there are unsaved changes).</summary>
    [RelayCommand]
    private async Task StartOverAsync()
    {
        if (await ConfirmDiscardAsync())
        {
            await ApplyAsync(new AppInstallDefinition(), null, usesLicenseKey: false);
        }
    }

    [RelayCommand]
    private async Task OpenProjectAsync()
    {
        if (!await ConfirmDiscardAsync())
        {
            return;
        }

        var path = await _dialogs.PickAppProjectToOpenAsync();
        if (path is not null)
        {
            await OpenProjectFileAsync(path);
        }
    }

    /// <summary>Opens a saved install-app definition (*.pkgapp). The licence key is never stored, so it is asked for again.</summary>
    public async Task OpenProjectFileAsync(string path)
    {
        try
        {
            var loaded = await AppProjectSerializer.LoadAsync(path);
            await ApplyAsync(loaded.Definition, path, loaded.UsesLicenseKey);
            Status = loaded.Warnings.Count == 0
                ? new StatusMessage(StatusSeverity.Informational, "App definition opened", Path.GetFileName(path))
                : new StatusMessage(StatusSeverity.Warning, "App definition opened, with notes", string.Join(Environment.NewLine, loaded.Warnings));
        }
        catch (Exception ex) when (ex is Core.Projects.ProjectFormatException or IOException or UnauthorizedAccessException)
        {
            Status = new StatusMessage(StatusSeverity.Error, "The app definition could not be opened", ex.Message);
        }
    }

    [RelayCommand]
    private async Task SaveProjectAsync()
    {
        if (ProjectPath is null)
        {
            await SaveProjectAsAsync();
            return;
        }

        await SaveToAsync(ProjectPath);
    }

    [RelayCommand]
    private async Task SaveProjectAsAsync()
    {
        var suggested = string.IsNullOrWhiteSpace(Name) || PackageValidator.ValidateName(Name.Trim()) is not null ? "App" : Name.Trim();
        var path = await _dialogs.PickAppProjectSaveLocationAsync(suggested);
        if (path is not null)
        {
            await SaveToAsync(path);
        }
    }

    private async Task SaveToAsync(string path)
    {
        try
        {
            await AppProjectSerializer.SaveAsync(path, ToDefinition());
            ProjectPath = path;
            IsDirty = false;
            Status = new StatusMessage(StatusSeverity.Success, "App definition saved",
                HasLicenseKey ? path + Environment.NewLine + "The licence key was not saved. You will be asked for it when you open this file again." : path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status = new StatusMessage(StatusSeverity.Error, "The app definition could not be saved", ex.Message);
        }
    }

    /// <summary>Returns true when there are no unsaved changes or the user agrees to discard them.</summary>
    public async Task<bool> ConfirmDiscardAsync() =>
        !IsDirty || await _dialogs.ConfirmAsync("Discard unsaved changes?", "The app on the Install app page has changes that have not been saved.", "Discard");

    private async Task ApplyAsync(AppInstallDefinition definition, string? path, bool usesLicenseKey)
    {
        _suspend = true;
        try
        {
            Name = definition.Name;
            Version = definition.Version;
            Publisher = definition.Publisher;
            LicenseKey = string.Empty;
            InstallerPath = definition.InstallerPath;
            InstallerPathInput = definition.InstallerPath;
            InstallerDetails = "Choose an .exe, .msi, .ps1, .cmd or .bat installer.";
            InstallerSignature = string.Empty;
            SuggestedArguments = string.Empty;
            InstallerArguments = definition.InstallerArguments;
            SupportingItems.Clear();
            foreach (var item in definition.SupportingItems)
            {
                SupportingItems.Add(new ContentItemViewModel(item));
            }

            BeforeSteps.Clear();
            foreach (var step in definition.BeforeSteps)
            {
                BeforeSteps.Add(new InstallStepViewModel(step));
            }

            AfterSteps.Clear();
            foreach (var step in definition.AfterSteps)
            {
                AfterSteps.Add(new InstallStepViewModel(step));
            }

            SuccessExitCodes = definition.SuccessExitCodes;
            RestartBehaviorIndex = Math.Max(0, RestartBehaviors.ToList().FindIndex(r => r.Value == definition.RestartBehavior));
            WriteInstallerLog = definition.WriteInstallerLog;
            DetectionKindIndex = Math.Max(0, DetectionKinds.ToList().FindIndex(k => k.Value == definition.Detection.Kind));
            DetectionDisplayName = definition.Detection.DisplayName;
            DetectionMinimumVersion = definition.Detection.MinimumVersion;
            DetectionFilePath = definition.Detection.FilePath;
            DetectionProductCode = definition.Detection.ProductCode;
            UninstallKindIndex = Math.Max(0, UninstallKinds.ToList().FindIndex(k => k.Value == definition.Uninstall.Kind));
            UninstallDisplayName = definition.Uninstall.DisplayName;
            UninstallArguments = definition.Uninstall.Arguments;
            UninstallPath = definition.Uninstall.Path;
            UninstallProductCode = definition.Uninstall.ProductCode;
            UninstallStopProcesses = definition.Uninstall.StopProcesses;
            _autoFilled.Clear();
            HasAttemptedBuild = false;
            LastResult = null;
            Status = null;
            ProjectPath = path;
            NeedsLicenseKey = usesLicenseKey;
        }
        finally
        {
            _suspend = false;
        }

        IsDirty = false;
        Revalidate();

        // Show the installer's details and signature again, without changing any saved value.
        if (definition.InstallerPath.Length > 0)
        {
            await SetInstallerAsync(definition.InstallerPath, applySuggestions: false);
        }
    }

    /// <summary>The opened definition used a licence key that has not been entered again yet.</summary>
    [ObservableProperty]
    public partial bool NeedsLicenseKey { get; private set; }

    partial void OnLicenseKeyChanged(string value)
    {
        if (value.Length > 0)
        {
            NeedsLicenseKey = false;
        }
    }

    // ---- Build ---------------------------------------------------------------------------------------------

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task BuildAsync(CancellationToken cancellationToken)
    {
        HasAttemptedBuild = true;
        Revalidate();
        var errors = Issues.Where(i => i.Severity == ValidationSeverity.Error).ToList();
        if (errors.Count > 0)
        {
            Status = new StatusMessage(StatusSeverity.Error,
                errors.Count == 1 ? "1 setting needs attention" : $"{errors.Count} settings need attention",
                string.Join(Environment.NewLine, errors.Select(e => e.Message)));
            return;
        }

        if (NeedsLicenseKey)
        {
            Status = new StatusMessage(StatusSeverity.Error, "Enter the licence key",
                "This app definition used a licence key. Keys are never saved, so enter it again before building.");
            return;
        }

        if (ToolState.Status is null)
        {
            await ToolState.RefreshAsync();
        }

        if (!ToolState.IsReady)
        {
            Status = new StatusMessage(StatusSeverity.Warning, "Content Prep Tool required",
                "PackagePilot uses the Microsoft Win32 Content Prep Tool to create .intunewin files. Set it up in Settings.");
            return;
        }

        var definition = ToDefinition();
        var paths = _builder.GetOutputPaths(definition.Name, OutputFolder);
        var exists = File.Exists(paths.PackageFile);
        if (!await _dialogs.ConfirmAsync(exists ? "Replace the existing package?" : "Build this package?", ConfirmationText(definition, paths, exists), exists ? "Replace and build" : "Build"))
        {
            return;
        }

        IsBuilding = true;
        Status = null;
        LastResult = null;
        BuildProgress = 0;
        IsBuildProgressIndeterminate = true;
        BuildStatusText = "Starting…";
        var progress = new Progress<PackageBuildProgress>(p =>
        {
            BuildStatusText = p.Message;
            IsBuildProgressIndeterminate = p.Fraction is null;
            BuildProgress = (p.Fraction ?? 0) * 100;
        });

        try
        {
            var request = new AppPackageBuildRequest(definition, OutputFolder, exists);
            var result = await Task.Run(() => _builder.BuildAsync(request, progress, cancellationToken), cancellationToken);
            LastResult = new BuildResultViewModel(
                result.Paths.PackageFile,
                result.Paths.Folder,
                result.Paths.DetectionScript,
                result.InstallCommand,
                result.UninstallCommand,
                InstallBehavior,
                string.Format(CultureInfo.CurrentCulture, "{0:N0} file{1} · {2} · built in {3:N1} s",
                    result.FileCount, result.FileCount == 1 ? string.Empty : "s", PackageBuilder.FormatBytes(result.TotalBytes), result.Duration.TotalSeconds));
            Status = new StatusMessage(StatusSeverity.Success, "Package created", $"{Path.GetFileName(result.Paths.PackageFile)} is ready to upload to Intune.");
        }
        catch (OperationCanceledException)
        {
            Status = new StatusMessage(StatusSeverity.Informational, "Build cancelled", "No package was created.");
        }
        catch (PackageBuildException ex)
        {
            Status = new StatusMessage(StatusSeverity.Error, "The package could not be created", ex.Message);
        }
#pragma warning disable CA1031 // Unexpected failures are logged and reported instead of crashing the app.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _logger.LogError(ex, "Unexpected app package build failure");
            Status = new StatusMessage(StatusSeverity.Error, "Something went wrong", "An unexpected error occurred. Details were written to the log file.");
        }
        finally
        {
            IsBuilding = false;
            BuildStatusText = string.Empty;
        }
    }

    internal string ConfirmationText(AppInstallDefinition definition, PackageOutputPaths paths, bool exists)
    {
        var s = new StringBuilder();
        s.Append(CultureInfo.CurrentCulture, $"{Path.GetFileName(paths.PackageFile)} will contain {ReviewFilesSummary.TrimEnd('.')}.");
        s.AppendLine().AppendLine();
        s.AppendLine("The install script will:");
        foreach (var line in ReviewSteps)
        {
            s.AppendLine(line);
        }

        s.AppendLine();
        s.AppendLine("Detected when: " + ReviewDetection + ".");
        s.AppendLine("Uninstall: " + ReviewUninstall + ".");
        if (definition.LicenseKey.Length > 0)
        {
            s.AppendLine();
            s.AppendLine("The licence key is stored in plain text inside the package's Install.ps1.");
        }

        if (exists)
        {
            s.AppendLine();
            s.Append(CultureInfo.CurrentCulture, $"The package and scripts already in {paths.Folder} will be replaced.");
        }

        return s.ToString().TrimEnd();
    }
}
