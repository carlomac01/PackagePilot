// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using PackagePilot.Core;
using PackagePilot.Core.Settings;
using PackagePilot.Presentation.Services;
using Windows.ApplicationModel.DataTransfer;

namespace PackagePilot.App.Services;

/// <summary>Gives UI services access to the main window once it exists.</summary>
public sealed class WindowContext
{
    private MainWindow? _window;

    public MainWindow Window => _window ?? throw new InvalidOperationException("The main window has not been created.");

    public void Attach(MainWindow window) => _window = window;

    public XamlRoot XamlRoot => Window.Content.XamlRoot;

    public void ShowFatalError(Exception exception)
    {
        if (_window is null)
        {
            return;
        }

        _window.DispatcherQueue.TryEnqueue(async () =>
        {
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = "Something went wrong",
                Content = "PackagePilot hit an unexpected problem. Details were written to the log file. " +
                          "You can keep working, but consider saving your project and restarting the app.\n\n" + exception.Message,
                CloseButtonText = "OK",
                DefaultButton = ContentDialogButton.Close,
            };
            try
            {
                await dialog.ShowAsync();
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
            {
                // Another dialog is already open; the log still has the details.
            }
        });
    }
}

public sealed class DialogService(WindowContext context) : IDialogService
{
    private Microsoft.UI.WindowId WindowId => context.Window.AppWindow.Id;

    public async Task<IReadOnlyList<string>> PickFilesAsync()
    {
        var picker = new FileOpenPicker(WindowId)
        {
            CommitButtonText = "Add",
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
        };
        picker.FileTypeFilter.Add("*");
        var results = await picker.PickMultipleFilesAsync();
        return results is null ? [] : results.Select(r => r.Path).ToList();
    }

    public async Task<string?> PickFolderAsync()
    {
        var picker = new FolderPicker(WindowId) { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        var result = await picker.PickSingleFolderAsync();
        return result?.Path;
    }

    public async Task<string?> PickProjectToOpenAsync()
    {
        var picker = new FileOpenPicker(WindowId) { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add(AppInfo.ProjectFileExtension);
        var result = await picker.PickSingleFileAsync();
        return result?.Path;
    }

    public async Task<string?> PickProjectSaveLocationAsync(string suggestedName)
    {
        var picker = new FileSavePicker(WindowId)
        {
            SuggestedFileName = suggestedName,
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            DefaultFileExtension = AppInfo.ProjectFileExtension,
        };
        picker.FileTypeChoices.Add("PackagePilot project", [AppInfo.ProjectFileExtension]);
        var result = await picker.PickSaveFileAsync();
        return result?.Path;
    }

    public async Task<string?> PickAppProjectToOpenAsync()
    {
        var picker = new FileOpenPicker(WindowId) { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add(AppInfo.AppProjectFileExtension);
        var result = await picker.PickSingleFileAsync();
        return result?.Path;
    }

    public async Task<string?> PickAppProjectSaveLocationAsync(string suggestedName)
    {
        var picker = new FileSavePicker(WindowId)
        {
            SuggestedFileName = suggestedName,
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            DefaultFileExtension = AppInfo.AppProjectFileExtension,
        };
        picker.FileTypeChoices.Add("PackagePilot app definition", [AppInfo.AppProjectFileExtension]);
        var result = await picker.PickSaveFileAsync();
        return result?.Path;
    }

    public async Task<string?> PickExecutableAsync()
    {
        var picker = new FileOpenPicker(WindowId) { SuggestedStartLocation = PickerLocationId.Downloads };
        picker.FileTypeFilter.Add(".exe");
        var result = await picker.PickSingleFileAsync();
        return result?.Path;
    }

    public async Task<string?> PickIntunewinFileAsync()
    {
        var picker = new FileOpenPicker(WindowId) { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add(".intunewin");
        var result = await picker.PickSingleFileAsync();
        return result?.Path;
    }

    public async Task<string?> PickInstallerAsync()
    {
        var picker = new FileOpenPicker(WindowId) { SuggestedStartLocation = PickerLocationId.Downloads };
        foreach (var extension in PackagePilot.Core.Installation.InstallerInspector.SupportedExtensions)
        {
            picker.FileTypeFilter.Add(extension);
        }

        var result = await picker.PickSingleFileAsync();
        return result?.Path;
    }

    public async Task<bool> ConfirmAsync(string title, string message, string primaryButton, string closeButton = "Cancel")
    {
        var dialog = new ContentDialog
        {
            XamlRoot = context.XamlRoot,
            Title = title,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = primaryButton,
            CloseButtonText = closeButton,
            DefaultButton = ContentDialogButton.Close,
            RequestedTheme = ((FrameworkElement)context.Window.Content).ActualTheme,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }
}

public sealed class ShellService : IShellService
{
    public void OpenFolder(string path)
    {
        if (Directory.Exists(path))
        {
            Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
    }

    public void RevealFile(string path)
    {
        if (!File.Exists(path))
        {
            OpenFolder(Path.GetDirectoryName(path) ?? path);
            return;
        }

        // File names cannot contain quotation marks, so this argument cannot be broken out of.
        Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = false });
    }

    public void OpenUri(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (uri.Scheme != Uri.UriSchemeHttps)
        {
            throw new ArgumentException("Only HTTPS links are opened.", nameof(uri));
        }

        Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
    }

    private static void Start(ProcessStartInfo info)
    {
        using var _ = Process.Start(info);
    }
}

public sealed class ClipboardService : IClipboardService
{
    public void SetText(string text)
    {
        var package = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
        package.SetText(text);
        Clipboard.SetContent(package);
        Clipboard.Flush();
    }
}

public sealed class ThemeService(WindowContext context) : IThemeService
{
    public void Apply(AppTheme theme)
    {
        if (context.Window.Content is FrameworkElement root)
        {
            root.RequestedTheme = theme switch
            {
                AppTheme.Light => ElementTheme.Light,
                AppTheme.Dark => ElementTheme.Dark,
                _ => ElementTheme.Default,
            };
            context.Window.UpdateTitleBarColors();
        }
    }
}

public sealed class NavigationService(WindowContext context) : INavigationService
{
    public void NavigateToSettings() => context.Window.NavigateTo(MainWindow.SettingsTag);

    public void ShowDocument(PackagePilot.Presentation.ViewModels.AppDocument document) => context.Window.ShowDocument(document);

    public void GoBack() => context.Window.GoBack();
}
