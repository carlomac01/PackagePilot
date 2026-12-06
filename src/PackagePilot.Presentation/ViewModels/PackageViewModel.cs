// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using PackagePilot.Core;
using PackagePilot.Core.Content;
using PackagePilot.Core.Models;
using PackagePilot.Core.Packaging;
using PackagePilot.Core.Projects;
using PackagePilot.Core.Settings;
using PackagePilot.Core.Validation;
using PackagePilot.Presentation.Services;

namespace PackagePilot.Presentation.ViewModels;

/// <summary>State and commands for the package builder page.</summary>
public sealed partial class PackageViewModel : StatusViewModelBase, IDisposable
{
    private readonly IPackageBuilder _builder;
    private readonly IDialogService _dialogs;
    private readonly IShellService _shell;
    private readonly IClipboardService _clipboard;
    private readonly INavigationService _navigation;
    private readonly ISettingsStore _settings;
    private readonly ILogger<PackageViewModel> _logger;
    private CancellationTokenSource? _summaryCancellation;
    private bool _suspendTracking;

    public PackageViewModel(
        IPackageBuilder builder,
        IDialogService dialogs,
        IShellService shell,
        IClipboardService clipboard,
        INavigationService navigation,
        ISettingsStore settings,
        ToolStateViewModel toolState,
        ILogger<PackageViewModel> logger)
    {
        _builder = builder;
        _dialogs = dialogs;
        _shell = shell;
        _clipboard = clipboard;
        _navigation = navigation;
        _settings = settings;
        _logger = logger;
        ToolState = toolState;
        ToolState.PropertyChanged += (_, _) => OnPropertyChanged(nameof(ShowToolWarning));

        Items.CollectionChanged += OnItemsChanged;
        _suspendTracking = true;
        SelectedUserFolder = UserFolders[0];
        OutputFolder = settings.Current.OutputFolder ?? AppPaths.DefaultOutputDirectory;
        _suspendTracking = false;
        IsDirty = false;
        Revalidate();
    }

    public ToolStateViewModel ToolState { get; }

    public bool ShowToolWarning => ToolState.Status is not null && !ToolState.IsReady;

    // ---- Application details -------------------------------------------------------------------------------

    [ObservableProperty]
    public partial string Name { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Version { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Publisher { get; set; } = string.Empty;

    // ---- Content -------------------------------------------------------------------------------------------

    public ObservableCollection<ContentItemViewModel> Items { get; } = [];

    public bool HasItems => Items.Count > 0;

    [ObservableProperty]
    public partial string ContentSummary { get; private set; } = "No content added yet.";

    // ---- Destination ---------------------------------------------------------------------------------------

    public IReadOnlyList<Choice<KnownUserFolder>> UserFolders { get; } =
    [
        new(KnownUserFolder.Desktop, "Desktop"),
        new(KnownUserFolder.Documents, "Documents"),
        new(KnownUserFolder.Downloads, "Downloads"),
        new(KnownUserFolder.Pictures, "Pictures"),
        new(KnownUserFolder.Music, "Music"),
        new(KnownUserFolder.Videos, "Videos"),
        new(KnownUserFolder.LocalAppData, "AppData\\Local"),
        new(KnownUserFolder.RoamingAppData, "AppData\\Roaming"),
        new(KnownUserFolder.UserProfile, "User profile (home folder)"),
    ];

    public IReadOnlyList<Choice<string>> FixedPathPresets { get; } =
    [
        new("%ProgramFiles%\\", "Program Files", "%ProgramFiles%"),
        new("%ProgramFiles(x86)%\\", "Program Files (x86)", "%ProgramFiles(x86)%"),
        new("%ProgramData%\\", "ProgramData", "%ProgramData%"),
        new("%PUBLIC%\\Desktop", "Public Desktop (all users)", "%PUBLIC%\\Desktop"),
        new("%PUBLIC%\\Documents\\", "Public Documents", "%PUBLIC%\\Documents"),
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFixedPathDestination), nameof(InstallBehaviorDescription))]
    public partial bool IsUserFolderDestination { get; set; } = true;

    public bool IsFixedPathDestination
    {
        get => !IsUserFolderDestination;
        set => IsUserFolderDestination = !value;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedUserFolderIndex))]
    public partial Choice<KnownUserFolder> SelectedUserFolder { get; set; }

    /// <summary>Index into <see cref="UserFolders"/>, for list controls that bind by position.</summary>
    public int SelectedUserFolderIndex
    {
        get => UserFolders.ToList().IndexOf(SelectedUserFolder);
        set
        {
            if (value >= 0 && value < UserFolders.Count)
            {
                SelectedUserFolder = UserFolders[value];
            }
        }
    }

    [ObservableProperty]
    public partial string SubPath { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string FixedPath { get; set; } = "%ProgramFiles%\\";

    [ObservableProperty]
    public partial string DestinationPreview { get; private set; } = string.Empty;

    /// <summary>Always System: scripts must not run as the user (standard users are often blocked from PowerShell).</summary>
    public static string InstallBehavior => "System";

    public string InstallBehaviorDescription => IsUserFolderDestination
        ? "Set the Intune install behavior to System. The script runs as SYSTEM and copies the content into the profile of the user signed in at the time. If nobody is signed in, it returns 1618 so Intune retries later."
        : "Set the Intune install behavior to System. Content is copied once for every user of the device.";

    // ---- Detection & output --------------------------------------------------------------------------------

    [ObservableProperty]
    public partial bool UseHashDetection { get; set; }

    [ObservableProperty]
    public partial string OutputFolder { get; set; } = string.Empty;

    // ---- Validation ----------------------------------------------------------------------------------------

    [ObservableProperty]
    public partial bool HasAttemptedBuild { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNameError))]
    public partial string? NameError { get; private set; }

    /// <summary>For x:Bind visibility (binding functions are not called with null).</summary>
    public bool HasNameError => NameError is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasVersionError))]
    public partial string? VersionError { get; private set; }

    /// <summary>For x:Bind visibility (binding functions are not called with null).</summary>
    public bool HasVersionError => VersionError is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPublisherError))]
    public partial string? PublisherError { get; private set; }

    /// <summary>For x:Bind visibility (binding functions are not called with null).</summary>
    public bool HasPublisherError => PublisherError is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasItemsError))]
    public partial string? ItemsError { get; private set; }

    /// <summary>For x:Bind visibility (binding functions are not called with null).</summary>
    public bool HasItemsError => ItemsError is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDestinationError))]
    public partial string? DestinationError { get; private set; }

    /// <summary>For x:Bind visibility (binding functions are not called with null).</summary>
    public bool HasDestinationError => DestinationError is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDestinationWarning))]
    public partial string? DestinationWarning { get; private set; }

    /// <summary>For x:Bind visibility (binding functions are not called with null).</summary>
    public bool HasDestinationWarning => DestinationWarning is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOutputFolderError))]
    public partial string? OutputFolderError { get; private set; }

    /// <summary>For x:Bind visibility (binding functions are not called with null).</summary>
    public bool HasOutputFolderError => OutputFolderError is not null;

    public IReadOnlyList<ValidationIssue> Issues { get; private set; } = [];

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

    // ---- Project file --------------------------------------------------------------------------------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProjectDisplayName))]
    public partial string? ProjectPath { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProjectDisplayName))]
    public partial bool IsDirty { get; private set; }

    public string ProjectDisplayName =>
        (ProjectPath is null ? "Untitled package" : Path.GetFileNameWithoutExtension(ProjectPath)) + (IsDirty ? " •" : string.Empty);

    // ---- Change tracking -----------------------------------------------------------------------------------

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        switch (e.PropertyName)
        {
            case nameof(Name):
            case nameof(Version):
            case nameof(Publisher):
            case nameof(IsUserFolderDestination):
            case nameof(SelectedUserFolder):
            case nameof(SubPath):
            case nameof(FixedPath):
            case nameof(UseHashDetection):
                MarkDirty();
                Revalidate();
                break;
            case nameof(OutputFolder):
                Revalidate();
                break;
        }
    }

    private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        OnPropertyChanged(nameof(HasItems));
        MarkDirty();
        Revalidate();
        _ = RefreshSummaryAsync();
    }

    private void MarkDirty()
    {
        if (!_suspendTracking)
        {
            IsDirty = true;
        }
    }

    public PackageDefinition ToDefinition() => new()
    {
        Name = Name.Trim(),
        Version = Version.Trim(),
        Publisher = Publisher.Trim(),
        Items = Items.Select(i => i.Item).ToList(),
        Destination = new PackageDestination
        {
            Kind = IsUserFolderDestination ? DestinationKind.UserFolder : DestinationKind.FixedPath,
            UserFolder = SelectedUserFolder?.Value ?? KnownUserFolder.Desktop,
            SubPath = PackageValidator.NormaliseSubPath(SubPath),
            FixedPath = PackageValidator.NormaliseFixedPath(FixedPath),
        },
        DetectionMode = UseHashDetection ? DetectionMode.FileHash : DetectionMode.FilePresence,
    };

    /// <summary>Recomputes validation messages. Empty required fields are only flagged after a build attempt.</summary>
    public void Revalidate()
    {
        var definition = ToDefinition();
        Issues = PackageValidator.Validate(definition, OutputFolder);

        string? First(PackageField field, ValidationSeverity severity = ValidationSeverity.Error) =>
            Issues.FirstOrDefault(i => i.Field == field && i.Severity == severity)?.Message;

        NameError = HasAttemptedBuild || Name.Length > 0 ? First(PackageField.Name) : null;
        VersionError = First(PackageField.Version);
        PublisherError = First(PackageField.Publisher);
        ItemsError = HasAttemptedBuild || Items.Count > 0 ? First(PackageField.Items) : null;
        DestinationError = First(PackageField.Destination);
        DestinationWarning = DestinationError is null ? First(PackageField.Destination, ValidationSeverity.Warning) : null;
        OutputFolderError = First(PackageField.OutputFolder);
        DestinationPreview = BuildDestinationPreview(definition.Destination);
    }

    internal static string BuildDestinationPreview(PackageDestination destination)
    {
        if (destination.Kind == DestinationKind.FixedPath)
        {
            if (PackageValidator.ValidateFixedPath(destination.FixedPath) is not null)
            {
                return string.Empty;
            }

            var path = PackageValidator.NormaliseFixedPath(destination.FixedPath);
            var expanded = Environment.ExpandEnvironmentVariables(path);
            return expanded == path ? path : $"{expanded}  (on this computer)";
        }

        var root = destination.UserFolder switch
        {
            KnownUserFolder.Desktop => "C:\\Users\\<user>\\Desktop",
            KnownUserFolder.Documents => "C:\\Users\\<user>\\Documents",
            KnownUserFolder.Downloads => "C:\\Users\\<user>\\Downloads",
            KnownUserFolder.Pictures => "C:\\Users\\<user>\\Pictures",
            KnownUserFolder.Music => "C:\\Users\\<user>\\Music",
            KnownUserFolder.Videos => "C:\\Users\\<user>\\Videos",
            KnownUserFolder.LocalAppData => "C:\\Users\\<user>\\AppData\\Local",
            KnownUserFolder.RoamingAppData => "C:\\Users\\<user>\\AppData\\Roaming",
            _ => "C:\\Users\\<user>",
        };
        var sub = PackageValidator.NormaliseSubPath(destination.SubPath);
        var preview = sub.Length == 0 ? root : root + "\\" + sub;
        return destination.UserFolder is KnownUserFolder.Desktop or KnownUserFolder.Documents or KnownUserFolder.Pictures
            ? preview + "  (follows OneDrive folder redirection)"
            : preview;
    }

    private async Task RefreshSummaryAsync()
    {
        if (_summaryCancellation is not null)
        {
            await _summaryCancellation.CancelAsync();
            _summaryCancellation.Dispose();
        }

        _summaryCancellation = new CancellationTokenSource();
        var token = _summaryCancellation.Token;
        var items = Items.Select(i => i.Item).ToList();
        if (items.Count == 0)
        {
            ContentSummary = "No content added yet.";
            return;
        }

        ContentSummary = "Calculating size…";
        try
        {
            var summary = await Task.Run(() => PayloadStager.Summarise(items.Where(i => File.Exists(i.SourcePath) || Directory.Exists(i.SourcePath)), token), token);
            var text = string.Format(CultureInfo.CurrentCulture, "{0} item{1} · {2:N0} file{3} · {4}",
                items.Count, items.Count == 1 ? string.Empty : "s",
                summary.FileCount, summary.FileCount == 1 ? string.Empty : "s",
                PackageBuilder.FormatBytes(summary.TotalBytes));
            if (summary.SkippedLinks > 0)
            {
                text += string.Format(CultureInfo.CurrentCulture, " · {0} link{1} will be skipped", summary.SkippedLinks, summary.SkippedLinks == 1 ? string.Empty : "s");
            }

            ContentSummary = text;
        }
        catch (OperationCanceledException)
        {
            // A newer summary is being calculated.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ContentSummary = "Some content could not be read: " + ex.Message;
        }
    }

    // ---- Content commands ----------------------------------------------------------------------------------

    [RelayCommand]
    private async Task AddFilesAsync() => AddPaths(await _dialogs.PickFilesAsync());

    [RelayCommand]
    private async Task AddFolderAsync()
    {
        var folder = await _dialogs.PickFolderAsync();
        if (folder is not null)
        {
            AddPaths([folder]);
        }
    }

    /// <summary>Adds files or folders (from pickers or drag and drop). Duplicates are ignored.</summary>
    public void AddPaths(IEnumerable<string> paths)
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

            if (Items.Any(i => string.Equals(i.SourcePath, item.SourcePath, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            Items.Add(new ContentItemViewModel(item));
        }

        if (skipped.Count > 0)
        {
            Status = new StatusMessage(StatusSeverity.Warning, "Some items were not added", string.Join(Environment.NewLine, skipped));
        }
    }

    [RelayCommand]
    private void RemoveItems(IList<object>? selected)
    {
        if (selected is null)
        {
            return;
        }

        foreach (var item in selected.OfType<ContentItemViewModel>().ToList())
        {
            Items.Remove(item);
        }
    }

    [RelayCommand]
    private async Task ClearItemsAsync()
    {
        if (Items.Count == 0)
        {
            return;
        }

        if (await _dialogs.ConfirmAsync("Remove all content?", "All files and folders will be removed from this package. Your original files are not affected.", "Remove all"))
        {
            Items.Clear();
        }
    }

    [RelayCommand]
    private void ApplyPreset(string? preset)
    {
        if (!string.IsNullOrEmpty(preset))
        {
            IsFixedPathDestination = true;
            FixedPath = preset;
        }
    }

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
        var paths = _builder.GetOutputPaths(definition, OutputFolder);
        var overwrite = false;
        if (File.Exists(paths.PackageFile))
        {
            overwrite = await _dialogs.ConfirmAsync("Replace existing package?",
                $"'{Path.GetFileName(paths.PackageFile)}' already exists in {paths.Folder}. Replace it and its scripts?", "Replace");
            if (!overwrite)
            {
                return;
            }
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
            var request = new PackageBuildRequest(definition, OutputFolder, overwrite);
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
            Status = new StatusMessage(StatusSeverity.Success, "Package created",
                result.SkippedLinks.Count == 0
                    ? $"{Path.GetFileName(result.Paths.PackageFile)} is ready to upload to Intune."
                    : $"{Path.GetFileName(result.Paths.PackageFile)} is ready. {result.SkippedLinks.Count} link(s) or junction(s) were skipped.");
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
            _logger.LogError(ex, "Unexpected build failure");
            Status = new StatusMessage(StatusSeverity.Error, "Something went wrong", "An unexpected error occurred. Details were written to the log file.");
        }
        finally
        {
            IsBuilding = false;
            BuildStatusText = string.Empty;
        }
    }

    // ---- Result commands -----------------------------------------------------------------------------------

    [RelayCommand]
    private void CopyInstallCommand() => CopyText(LastResult?.InstallCommand ?? Core.Scripts.IntuneCommands.Install, "Install command copied");

    [RelayCommand]
    private void CopyUninstallCommand() => CopyText(LastResult?.UninstallCommand ?? Core.Scripts.IntuneCommands.Uninstall, "Uninstall command copied");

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

    // ---- Project commands ----------------------------------------------------------------------------------

    [RelayCommand]
    private async Task NewProjectAsync()
    {
        if (!await ConfirmDiscardAsync())
        {
            return;
        }

        Apply(new PackageDefinition(), null);
    }

    [RelayCommand]
    private async Task OpenProjectAsync()
    {
        if (!await ConfirmDiscardAsync())
        {
            return;
        }

        var path = await _dialogs.PickProjectToOpenAsync();
        if (path is null)
        {
            return;
        }

        await OpenProjectFileAsync(path);
    }

    public async Task OpenProjectFileAsync(string path)
    {
        try
        {
            var loaded = await ProjectSerializer.LoadAsync(path);
            Apply(loaded.Definition, path);
            Status = loaded.Warnings.Count == 0
                ? new StatusMessage(StatusSeverity.Informational, "Project opened", Path.GetFileName(path))
                : new StatusMessage(StatusSeverity.Warning, "Project opened with changes", string.Join(Environment.NewLine, loaded.Warnings));
        }
        catch (Exception ex) when (ex is ProjectFormatException or IOException or UnauthorizedAccessException)
        {
            Status = new StatusMessage(StatusSeverity.Error, "The project could not be opened", ex.Message);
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
        var suggested = string.IsNullOrWhiteSpace(Name) || PackageValidator.ValidateName(Name.Trim()) is not null ? "Package" : Name.Trim();
        var path = await _dialogs.PickProjectSaveLocationAsync(suggested);
        if (path is not null)
        {
            await SaveToAsync(path);
        }
    }

    private async Task SaveToAsync(string path)
    {
        try
        {
            await ProjectSerializer.SaveAsync(path, ToDefinition());
            ProjectPath = path;
            IsDirty = false;
            Status = new StatusMessage(StatusSeverity.Success, "Project saved", path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status = new StatusMessage(StatusSeverity.Error, "The project could not be saved", ex.Message);
        }
    }

    /// <summary>Returns true when there are no unsaved changes or the user agrees to discard them.</summary>
    public async Task<bool> ConfirmDiscardAsync() =>
        !IsDirty || await _dialogs.ConfirmAsync("Discard unsaved changes?", "The current package has changes that have not been saved.", "Discard");

    public void Dispose()
    {
        _summaryCancellation?.Cancel();
        _summaryCancellation?.Dispose();
        _summaryCancellation = null;
    }

    private void Apply(PackageDefinition definition, string? path)
    {
        _suspendTracking = true;
        try
        {
            Name = definition.Name;
            Version = definition.Version;
            Publisher = definition.Publisher;
            Items.Clear();
            foreach (var item in definition.Items)
            {
                Items.Add(new ContentItemViewModel(item));
            }

            IsUserFolderDestination = definition.Destination.Kind == DestinationKind.UserFolder;
            SelectedUserFolder = UserFolders.FirstOrDefault(f => f.Value == definition.Destination.UserFolder) ?? UserFolders[0];
            SubPath = definition.Destination.SubPath;
            FixedPath = definition.Destination.Kind == DestinationKind.FixedPath ? definition.Destination.FixedPath : "%ProgramFiles%\\";
            UseHashDetection = definition.DetectionMode == DetectionMode.FileHash;
            HasAttemptedBuild = false;
            LastResult = null;
            Status = null;
            ProjectPath = path;
        }
        finally
        {
            _suspendTracking = false;
        }

        IsDirty = false;
        Revalidate();
    }
}
