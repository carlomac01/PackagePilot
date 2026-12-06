// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

using PackagePilot.Core.Settings;

namespace PackagePilot.Presentation.Services;

/// <summary>File pickers and dialogs, implemented by the UI layer.</summary>
public interface IDialogService
{
    Task<IReadOnlyList<string>> PickFilesAsync();

    Task<string?> PickFolderAsync();

    Task<string?> PickProjectToOpenAsync();

    Task<string?> PickProjectSaveLocationAsync(string suggestedName);

    Task<string?> PickExecutableAsync();

    Task<string?> PickIntunewinFileAsync();

    /// <summary>Picks an installer (.exe, .msi, .ps1, .cmd or .bat).</summary>
    Task<string?> PickInstallerAsync();

    /// <summary>Picks a saved install-app definition (*.pkgapp) to open.</summary>
    Task<string?> PickAppProjectToOpenAsync();

    /// <summary>Chooses where to save an install-app definition (*.pkgapp).</summary>
    Task<string?> PickAppProjectSaveLocationAsync(string suggestedName);

    /// <summary>Asks a question and returns true when the user chooses <paramref name="primaryButton"/>.</summary>
    Task<bool> ConfirmAsync(string title, string message, string primaryButton, string closeButton = "Cancel");
}

/// <summary>Opens folders, files and web links using the Windows shell.</summary>
public interface IShellService
{
    void OpenFolder(string path);

    void RevealFile(string path);

    void OpenUri(Uri uri);
}

public interface IClipboardService
{
    void SetText(string text);
}

public interface IThemeService
{
    void Apply(AppTheme theme);
}

public interface INavigationService
{
    void NavigateToSettings();

    /// <summary>Shows a shipped document (licence, notices, privacy) in the in-app viewer.</summary>
    void ShowDocument(ViewModels.AppDocument document);

    void GoBack();
}

public enum StatusSeverity
{
    Informational,
    Success,
    Warning,
    Error,
}

/// <summary>A message shown in an InfoBar.</summary>
public sealed record StatusMessage(StatusSeverity Severity, string Title, string Message);
