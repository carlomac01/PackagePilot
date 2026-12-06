// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PackagePilot.Core;
using PackagePilot.Core.Settings;
using PackagePilot.Core.Tooling;
using PackagePilot.Presentation.Services;

namespace PackagePilot.Presentation.ViewModels;

/// <summary>State and commands for the Settings page.</summary>
public sealed partial class SettingsViewModel : StatusViewModelBase
{
    private readonly IContentPrepToolService _toolService;
    private readonly ISettingsStore _settings;
    private readonly IDialogService _dialogs;
    private readonly IShellService _shell;
    private readonly IThemeService _theme;
    private readonly AppPaths _paths;
    private readonly bool _loading;

    public SettingsViewModel(
        IContentPrepToolService toolService,
        ToolStateViewModel toolState,
        ISettingsStore settings,
        IDialogService dialogs,
        IShellService shell,
        IThemeService theme,
        AppPaths paths)
    {
        _toolService = toolService;
        _settings = settings;
        _dialogs = dialogs;
        _shell = shell;
        _theme = theme;
        _paths = paths;
        ToolState = toolState;
        ToolState.PropertyChanged += OnToolStateChanged;

        _loading = true;
        SelectedThemeIndex = (int)settings.Current.Theme;
        DefaultOutputFolder = settings.Current.OutputFolder ?? AppPaths.DefaultOutputDirectory;
        AcceptLicence = settings.Current.AcceptedToolLicenceVersion == ContentPrepToolInfo.PinnedVersion;
        _loading = false;
        UpdateToolText();
    }

    public ToolStateViewModel ToolState { get; }

    public static string ToolLicenceVersionText => $"(version {ContentPrepToolInfo.PinnedVersion}).";

    public string LogsFolder => _paths.LogsDirectory;

    [ObservableProperty]
    public partial string ToolTitle { get; private set; } = "Checking…";

    [ObservableProperty]
    public partial string ToolDetails { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsToolReady { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DownloadToolCommand), nameof(ImportToolCommand))]
    public partial bool AcceptLicence { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    [NotifyCanExecuteChangedFor(nameof(DownloadToolCommand), nameof(ImportToolCommand))]
    public partial bool IsWorking { get; private set; }

    public bool IsIdle => !IsWorking;

    [ObservableProperty]
    public partial double DownloadProgress { get; private set; }

    [ObservableProperty]
    public partial int SelectedThemeIndex { get; set; }

    [ObservableProperty]
    public partial string DefaultOutputFolder { get; private set; } = string.Empty;

    partial void OnAcceptLicenceChanged(bool value)
    {
        if (!_loading)
        {
            _settings.Save(_settings.Current with { AcceptedToolLicenceVersion = value ? ContentPrepToolInfo.PinnedVersion : null });
        }
    }

    partial void OnSelectedThemeIndexChanged(int value)
    {
        var theme = Enum.IsDefined((AppTheme)value) ? (AppTheme)value : AppTheme.System;
        _theme.Apply(theme);
        if (!_loading)
        {
            _settings.Save(_settings.Current with { Theme = theme });
        }
    }

    private void OnToolStateChanged(object? sender, PropertyChangedEventArgs e) => UpdateToolText();

    private void UpdateToolText()
    {
        var status = ToolState.Status;
        IsToolReady = ToolState.IsReady;
        if (status is null)
        {
            ToolTitle = "Checking…";
            ToolDetails = string.Empty;
        }
        else if (!status.Exists)
        {
            ToolTitle = "Not installed";
            ToolDetails = "Download the tool from Microsoft, or select a copy you already have.";
        }
        else if (!status.IsReady)
        {
            ToolTitle = "Signature check failed";
            ToolDetails = (status.Signature?.Message ?? "The file could not be verified.") + " Download it again to replace it.";
        }
        else
        {
            ToolTitle = "Ready";
            ToolDetails = $"Version {status.FileVersion ?? "unknown"} · {status.Signature?.Message}" +
                          (status.IsPinnedVersion ? $" · Release {ContentPrepToolInfo.PinnedVersion}" : string.Empty);
        }
    }

    private bool CanChangeTool() => AcceptLicence && !IsWorking;

    [RelayCommand(CanExecute = nameof(CanChangeTool), IncludeCancelCommand = true)]
    private async Task DownloadToolAsync(CancellationToken cancellationToken)
    {
        IsWorking = true;
        Status = null;
        DownloadProgress = 0;
        var progress = new Progress<double>(p => DownloadProgress = p * 100);
        try
        {
            var status = await Task.Run(() => _toolService.DownloadAsync(progress, cancellationToken), cancellationToken);
            ToolState.Update(status);
            Status = new StatusMessage(StatusSeverity.Success, "Content Prep Tool installed", "The download was verified: SHA-256 hash and Microsoft signature match.");
        }
        catch (ToolVerificationException ex)
        {
            Status = new StatusMessage(StatusSeverity.Error, "Verification failed", ex.Message);
        }
        catch (HttpRequestException ex)
        {
            Status = new StatusMessage(StatusSeverity.Error, "Download failed", "Check your internet connection and try again. " + ex.Message);
        }
        catch (OperationCanceledException)
        {
            Status = new StatusMessage(StatusSeverity.Informational, "Download cancelled", "Nothing was changed.");
        }
        catch (IOException ex)
        {
            Status = new StatusMessage(StatusSeverity.Error, "The tool could not be saved", ex.Message);
        }
        finally
        {
            IsWorking = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanChangeTool))]
    private async Task ImportToolAsync()
    {
        var path = await _dialogs.PickExecutableAsync();
        if (path is null)
        {
            return;
        }

        IsWorking = true;
        Status = null;
        try
        {
            var status = await Task.Run(() => _toolService.ImportAsync(path, CancellationToken.None));
            ToolState.Update(status);
            Status = new StatusMessage(StatusSeverity.Success, "Content Prep Tool added", "The file carries a valid Microsoft signature.");
        }
        catch (ToolVerificationException ex)
        {
            Status = new StatusMessage(StatusSeverity.Error, "This file can't be used", ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status = new StatusMessage(StatusSeverity.Error, "The tool could not be copied", ex.Message);
        }
        finally
        {
            IsWorking = false;
        }
    }

    [RelayCommand]
    private Task RefreshToolAsync() => ToolState.RefreshAsync();

    [RelayCommand]
    private void OpenLicenceTerms() => _shell.OpenUri(ContentPrepToolInfo.LicenceUri);

    [RelayCommand]
    private void OpenToolRepository() => _shell.OpenUri(ContentPrepToolInfo.RepositoryUri);

    [RelayCommand]
    private void RevealTool()
    {
        if (File.Exists(_toolService.ToolPath))
        {
            _shell.RevealFile(_toolService.ToolPath);
        }
    }

    [RelayCommand]
    private async Task BrowseDefaultOutputFolderAsync()
    {
        var folder = await _dialogs.PickFolderAsync();
        if (folder is not null)
        {
            DefaultOutputFolder = folder;
            _settings.Save(_settings.Current with { OutputFolder = folder });
        }
    }

    [RelayCommand]
    private void OpenLogsFolder()
    {
        Directory.CreateDirectory(_paths.LogsDirectory);
        _shell.OpenFolder(_paths.LogsDirectory);
    }

    [RelayCommand]
    private void DismissStatus() => Status = null;
}

/// <summary>Information for the About page.</summary>
public sealed partial class AboutViewModel(IShellService shell, INavigationService navigation) : ObservableObject
{
    public static string Version => AppInfo.Version;

    public static string ProductName => AppInfo.ProductName;

    [RelayCommand]
    private void OpenLicence() => navigation.ShowDocument(AppDocument.Licence);

    [RelayCommand]
    private void OpenNotice() => navigation.ShowDocument(AppDocument.Notice);

    [RelayCommand]
    private void OpenNotices() => navigation.ShowDocument(AppDocument.ThirdPartyNotices);

    [RelayCommand]
    private void OpenPrivacy() => navigation.ShowDocument(AppDocument.Privacy);

    [RelayCommand]
    private void OpenDependencies() => navigation.ShowDocument(AppDocument.Dependencies);

    [RelayCommand]
    private void OpenToolLicence() => shell.OpenUri(ContentPrepToolInfo.LicenceUri);
}
