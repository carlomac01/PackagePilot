// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PackagePilot.Presentation.Services;

namespace PackagePilot.Presentation.ViewModels;

/// <summary>A document that ships with PackagePilot and can be read inside the app.</summary>
public sealed record AppDocument(string FileName, string Title, bool IsMarkdown)
{
    public static readonly AppDocument Licence = new("LICENSE", "Licence", false);
    public static readonly AppDocument Notice = new("NOTICE", "Notice", false);
    public static readonly AppDocument ThirdPartyNotices = new("THIRD-PARTY-NOTICES.md", "Third-party notices", true);
    public static readonly AppDocument Privacy = new("PRIVACY.md", "Privacy statement", true);
    public static readonly AppDocument Dependencies = new("DEPENDENCIES.md", "Dependencies", true);

    public static IReadOnlyList<AppDocument> All { get; } = [Licence, Notice, ThirdPartyNotices, Privacy, Dependencies];

    /// <summary>Maps a relative link inside a document (for example "LICENSE" or "./PRIVACY.md#data") to a shipped document.</summary>
    public static AppDocument? FromLink(string? link)
    {
        if (string.IsNullOrWhiteSpace(link) || link.Contains("://", StringComparison.Ordinal))
        {
            return null;
        }

        var path = link.Split('#')[0].Replace('\\', '/');
        if (path.StartsWith("./", StringComparison.Ordinal))
        {
            path = path[2..];
        }

        return All.FirstOrDefault(d => string.Equals(d.FileName, path, StringComparison.OrdinalIgnoreCase));
    }

    public string FullPath(string baseDirectory) => Path.Combine(baseDirectory, FileName);
}

/// <summary>Loads a shipped document for the in-app viewer.</summary>
public sealed partial class DocumentViewModel(INavigationService navigation, IShellService shell) : ObservableObject
{
    private const long MaxDocumentBytes = 2 * 1024 * 1024;

    /// <summary>Folder the documents are read from (the application folder by default).</summary>
    public string BaseDirectory { get; init; } = AppContext.BaseDirectory;

    [ObservableProperty]
    public partial AppDocument? Document { get; private set; }

    [ObservableProperty]
    public partial string Text { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError), nameof(ErrorText))]
    public partial string? Error { get; private set; }

    /// <summary>Non-null view of <see cref="Error"/> for x:Bind (which skips binding functions on null arguments).</summary>
    public bool HasError => Error is not null;

    public string ErrorText => Error ?? string.Empty;

    public string Title => Document?.Title ?? string.Empty;

    public bool IsMarkdown => Document?.IsMarkdown == true;

    partial void OnDocumentChanged(AppDocument? value)
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(IsMarkdown));
    }

    public void Load(AppDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        Document = document;
        Error = null;
        Text = string.Empty;
        var path = document.FullPath(BaseDirectory);
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                Error = $"{document.FileName} was not found in the application folder.";
                return;
            }

            if (info.Length > MaxDocumentBytes)
            {
                Error = $"{document.FileName} is too large to display.";
                return;
            }

            Text = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Error = $"{document.FileName} could not be read: {ex.Message}";
        }
    }

    /// <summary>Handles a link clicked in the document: shipped documents open here, https links in the browser.</summary>
    public void OpenLink(string link)
    {
        var target = AppDocument.FromLink(link);
        if (target is not null)
        {
            navigation.ShowDocument(target);
            return;
        }

        if (Uri.TryCreate(link, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps)
        {
            shell.OpenUri(uri);
        }
    }

    /// <summary>True when a link can be followed (used to avoid rendering dead links as clickable).</summary>
    public static bool CanOpenLink(string? link) =>
        AppDocument.FromLink(link) is not null
        || (Uri.TryCreate(link, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps);

    [RelayCommand]
    private void ShowInFolder()
    {
        if (Document is not null)
        {
            shell.RevealFile(Document.FullPath(BaseDirectory));
        }
    }

    [RelayCommand]
    private void GoBack() => navigation.GoBack();
}
