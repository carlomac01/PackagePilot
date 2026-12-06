// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PackagePilot.Core;
using PackagePilot.Core.Extraction;
using PackagePilot.Core.Packaging;
using PackagePilot.Core.Settings;
using PackagePilot.Presentation.Services;

namespace PackagePilot.Presentation.ViewModels;

/// <summary>State and commands for the "Extract package" page: open a .intunewin and export its content.</summary>
public sealed partial class ExtractViewModel : StatusViewModelBase, IDisposable
{
    private readonly IIntunewinExtractor _extractor;
    private readonly IDialogService _dialogs;
    private readonly IShellService _shell;
    private CancellationTokenSource? _infoCancellation;

    public ExtractViewModel(IIntunewinExtractor extractor, IDialogService dialogs, IShellService shell, ISettingsStore settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _extractor = extractor;
        _dialogs = dialogs;
        _shell = shell;
        DestinationRoot = Path.Combine(settings.Current.OutputFolder ?? AppPaths.DefaultOutputDirectory, "Extracted");
    }

    [ObservableProperty]
    public partial string PackagePath { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPackage))]
    public partial IntunewinPackageInfo? Package { get; private set; }

    public bool HasPackage => Package is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPackageError))]
    public partial string? PackageError { get; private set; }

    /// <summary>For x:Bind visibility (binding functions are not called with null).</summary>
    public bool HasPackageError => PackageError is not null;

    [ObservableProperty]
    public partial bool IsReadingPackage { get; private set; }

    [ObservableProperty]
    public partial string DestinationRoot { get; set; }

    [ObservableProperty]
    public partial bool CreateSubfolder { get; set; } = true;

    [ObservableProperty]
    public partial string DestinationPreview { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    public partial bool IsExtracting { get; private set; }

    public bool IsIdle => !IsExtracting;

    [ObservableProperty]
    public partial double Progress { get; private set; }

    [ObservableProperty]
    public partial string ProgressText { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasResult))]
    public partial ExtractionResult? LastResult { get; private set; }

    public bool HasResult => LastResult is not null;

    // ---- Display text for the package card -------------------------------------------------------------------

    public string PackageSetupFile => Package?.SetupFile ?? string.Empty;

    public string PackageSize => Package is null
        ? string.Empty
        : $"{PackageBuilder.FormatBytes(Package.UnencryptedContentSize)} content · {PackageBuilder.FormatBytes(Package.EncryptedContentSize)} encrypted";

    public string PackageToolVersion => Package?.ToolVersion ?? "Unknown";

    public string PackageMsiDetails => Package?.MsiProductCode is null
        ? string.Empty
        : string.Join(" · ", new[] { Package.MsiProductCode, Package.MsiProductVersion, Package.MsiPublisher }.Where(v => !string.IsNullOrEmpty(v)));

    public string ResultSummary => LastResult is null
        ? string.Empty
        : string.Format(CultureInfo.CurrentCulture, "{0:N0} file{1} · {2} · {3:N1} s",
            LastResult.FileCount, LastResult.FileCount == 1 ? string.Empty : "s",
            PackageBuilder.FormatBytes(LastResult.TotalBytes), LastResult.Duration.TotalSeconds);

    partial void OnPackageChanged(IntunewinPackageInfo? value)
    {
        OnPropertyChanged(nameof(PackageSetupFile));
        OnPropertyChanged(nameof(PackageSize));
        OnPropertyChanged(nameof(PackageToolVersion));
        OnPropertyChanged(nameof(PackageMsiDetails));
    }

    partial void OnLastResultChanged(ExtractionResult? value) => OnPropertyChanged(nameof(ResultSummary));

    partial void OnPackagePathChanged(string value)
    {
        UpdateDestinationPreview();
        _ = LoadPackageAsync(value);
    }

    partial void OnDestinationRootChanged(string value) => UpdateDestinationPreview();

    partial void OnCreateSubfolderChanged(bool value) => UpdateDestinationPreview();

    private void UpdateDestinationPreview()
    {
        try
        {
            DestinationPreview = string.IsNullOrWhiteSpace(PackagePath)
                ? string.Empty
                : _extractor.GetDestinationFolder(Request(false));
        }
        catch (IntunewinFormatException ex)
        {
            DestinationPreview = ex.Message;
        }
    }

    private ExtractionRequest Request(bool overwrite) =>
        new(PackagePath.Trim().Trim('"'), DestinationRoot.Trim().Trim('"'), CreateSubfolder, overwrite);

    /// <summary>Reads the package metadata in the background so the details card can be shown before extracting.</summary>
    public async Task LoadPackageAsync(string path)
    {
        if (_infoCancellation is not null)
        {
            await _infoCancellation.CancelAsync();
            _infoCancellation.Dispose();
        }

        _infoCancellation = new CancellationTokenSource();
        var token = _infoCancellation.Token;
        Package = null;
        PackageError = null;
        LastResult = null;
        var trimmed = path.Trim().Trim('"');
        if (trimmed.Length == 0)
        {
            return;
        }

        IsReadingPackage = true;
        try
        {
            var info = await Task.Run(() => _extractor.ReadInfo(trimmed), token);
            if (!token.IsCancellationRequested)
            {
                Package = info;
            }
        }
        catch (IntunewinFormatException ex) when (!token.IsCancellationRequested)
        {
            PackageError = ex.Message;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && !token.IsCancellationRequested)
        {
            PackageError = "The file could not be read: " + ex.Message;
        }
        catch (OperationCanceledException)
        {
            // A newer path was entered.
        }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                IsReadingPackage = false;
            }
        }
    }

    /// <summary>Accepts a dropped file. Only .intunewin files are taken.</summary>
    public void AcceptDroppedFiles(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var package = paths.FirstOrDefault(p => p.EndsWith(".intunewin", StringComparison.OrdinalIgnoreCase));
        if (package is null)
        {
            Status = new StatusMessage(StatusSeverity.Warning, "Not a .intunewin file", "Drop a .intunewin package to open it.");
            return;
        }

        PackagePath = package;
    }

    [RelayCommand]
    private async Task BrowsePackageAsync()
    {
        var path = await _dialogs.PickIntunewinFileAsync();
        if (path is not null)
        {
            PackagePath = path;
        }
    }

    [RelayCommand]
    private async Task BrowseDestinationAsync()
    {
        var folder = await _dialogs.PickFolderAsync();
        if (folder is not null)
        {
            DestinationRoot = folder;
        }
    }

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task ExtractAsync(CancellationToken cancellationToken)
    {
        Status = null;
        if (Package is null)
        {
            Status = new StatusMessage(StatusSeverity.Error, "Choose a package", PackageError ?? "Select a .intunewin file to extract.");
            return;
        }

        var overwrite = false;
        string destination;
        try
        {
            destination = _extractor.GetDestinationFolder(Request(false));
        }
        catch (IntunewinFormatException ex)
        {
            Status = new StatusMessage(StatusSeverity.Error, "Choose a destination", ex.Message);
            return;
        }

        if (Directory.Exists(destination) && Directory.EnumerateFileSystemEntries(destination).Any())
        {
            overwrite = await _dialogs.ConfirmAsync("Folder is not empty",
                $"'{destination}' already contains files. Extract anyway? Files with the same names will be replaced; other files are kept.",
                "Extract anyway");
            if (!overwrite)
            {
                return;
            }
        }

        IsExtracting = true;
        LastResult = null;
        Progress = 0;
        ProgressText = "Starting…";
        var progress = new Progress<ExtractionProgress>(p =>
        {
            ProgressText = p.Message;
            Progress = p.Fraction * 100;
        });

        try
        {
            var request = Request(overwrite);
            LastResult = await Task.Run(() => _extractor.ExtractAsync(request, progress, cancellationToken), cancellationToken);
            Status = new StatusMessage(StatusSeverity.Success, "Package extracted",
                $"The content of {Path.GetFileName(request.PackagePath)} was verified and saved to {LastResult.DestinationFolder}.");
        }
        catch (OperationCanceledException)
        {
            Status = new StatusMessage(StatusSeverity.Informational, "Extraction cancelled", "No files were left in a new destination folder.");
        }
        catch (IntunewinFormatException ex)
        {
            Status = new StatusMessage(StatusSeverity.Error, "The package could not be extracted", ex.Message);
        }
        catch (ExtractionDestinationNotEmptyException ex)
        {
            Status = new StatusMessage(StatusSeverity.Error, "Folder is not empty", ex.Message);
        }
        finally
        {
            IsExtracting = false;
            ProgressText = string.Empty;
        }
    }

    [RelayCommand]
    private void OpenExtractedFolder()
    {
        if (LastResult is not null)
        {
            _shell.OpenFolder(LastResult.DestinationFolder);
        }
    }

    [RelayCommand]
    private void DismissStatus() => Status = null;

    public void Dispose()
    {
        _infoCancellation?.Cancel();
        _infoCancellation?.Dispose();
        _infoCancellation = null;
    }
}
