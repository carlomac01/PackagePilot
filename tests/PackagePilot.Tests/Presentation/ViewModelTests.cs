// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

using PackagePilot.Core;
using PackagePilot.Core.Models;
using PackagePilot.Core.Packaging;
using PackagePilot.Core.Settings;
using PackagePilot.Core.Tooling;
using PackagePilot.Presentation.Services;
using PackagePilot.Presentation.ViewModels;

namespace PackagePilot.Tests.Presentation;

internal sealed class FakeDialogs : IDialogService
{
    public Queue<bool> ConfirmAnswers { get; } = new();

    public List<string> Confirmations { get; } = [];

    public IReadOnlyList<string> Files { get; set; } = [];

    public string? Folder { get; set; }

    public string? ProjectToOpen { get; set; }

    public string? ProjectSaveLocation { get; set; }

    public string? Executable { get; set; }

    public Task<IReadOnlyList<string>> PickFilesAsync() => Task.FromResult(Files);

    public Task<string?> PickFolderAsync() => Task.FromResult(Folder);

    public Task<string?> PickProjectToOpenAsync() => Task.FromResult(ProjectToOpen);

    public Task<string?> PickProjectSaveLocationAsync(string suggestedName) => Task.FromResult(ProjectSaveLocation);

    public Task<string?> PickExecutableAsync() => Task.FromResult(Executable);

    public string? IntunewinFile { get; set; }

    public Task<string?> PickIntunewinFileAsync() => Task.FromResult(IntunewinFile);

    public string? Installer { get; set; }

    public Task<string?> PickInstallerAsync() => Task.FromResult(Installer);

    public string? AppProjectToOpen { get; set; }

    public string? AppProjectSaveLocation { get; set; }

    public Task<string?> PickAppProjectToOpenAsync() => Task.FromResult(AppProjectToOpen);

    public Task<string?> PickAppProjectSaveLocationAsync(string suggestedName) => Task.FromResult(AppProjectSaveLocation);

    public Task<bool> ConfirmAsync(string title, string message, string primaryButton, string closeButton = "Cancel")
    {
        Confirmations.Add(title);
        return Task.FromResult(ConfirmAnswers.Count > 0 && ConfirmAnswers.Dequeue());
    }
}

internal sealed class FakeShell : IShellService
{
    public List<string> Opened { get; } = [];

    public void OpenFolder(string path) => Opened.Add(path);

    public void RevealFile(string path) => Opened.Add(path);

    public void OpenUri(Uri uri) => Opened.Add(uri.AbsoluteUri);

}

internal sealed class FakeClipboard : IClipboardService
{
    public string? Text { get; private set; }

    public void SetText(string text) => Text = text;
}

internal sealed class FakeNavigation : INavigationService
{
    public int SettingsRequests { get; private set; }

    public void NavigateToSettings() => SettingsRequests++;

    public List<AppDocument> Documents { get; } = [];

    public int BackRequests { get; private set; }

    public void ShowDocument(AppDocument document) => Documents.Add(document);

    public void GoBack() => BackRequests++;
}

internal sealed class FakeTheme : IThemeService
{
    public AppTheme? Applied { get; private set; }

    public void Apply(AppTheme theme) => Applied = theme;
}

internal sealed class FakeBuilder(Func<PackageBuildRequest, PackageBuildResult>? build = null) : IPackageBuilder
{
    public List<PackageBuildRequest> Requests { get; } = [];

    public PackageOutputPaths GetOutputPaths(PackageDefinition definition, string outputRoot) =>
        new PackageBuilder(new FakeToolService(true), new ProcessRunner(), new AppPaths(outputRoot), TimeProvider.System, TestPaths.Logger<PackageBuilder>())
            .GetOutputPaths(definition, outputRoot);

    public Task<PackageBuildResult> BuildAsync(PackageBuildRequest request, IProgress<PackageBuildProgress>? progress, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        progress?.Report(new PackageBuildProgress(BuildStage.Packaging, "Packaging", 0.5));
        var paths = GetOutputPaths(request.Definition, request.OutputRoot);
        return Task.FromResult(build?.Invoke(request) ?? new PackageBuildResult(
            paths, "install", "uninstall", 3, 1024, [], TimeSpan.FromSeconds(1)));
    }
}

public sealed class PackageViewModelTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly FakeShell _shell = new();
    private readonly FakeClipboard _clipboard = new();
    private readonly FakeNavigation _navigation = new();
    private readonly FakeBuilder _builder = new();

    private PackageViewModel Create(bool toolReady = true)
    {
        var paths = TestPaths.Create(_temp);
        var settings = new SettingsStore(paths, TestPaths.Logger<SettingsStore>());
        settings.Save(new AppSettings { OutputFolder = _temp.Combine("out") });
        var toolState = new ToolStateViewModel(new FakeToolService(toolReady));
        toolState.Update(new FakeToolService(toolReady).GetStatus());
        return new PackageViewModel(_builder, _dialogs, _shell, _clipboard, _navigation, settings, toolState, TestPaths.Logger<PackageViewModel>());
    }

    private PackageViewModel CreateValid(bool toolReady = true)
    {
        var vm = Create(toolReady);
        vm.Name = "Contoso";
        vm.AddPaths([_temp.CreateFile("content\\a.txt")]);
        return vm;
    }

    [Fact]
    public void NewViewModel_IsCleanAndHidesRequiredFieldErrors()
    {
        using var vm = Create();

        Assert.False(vm.IsDirty);
        Assert.Null(vm.NameError);
        Assert.Null(vm.ItemsError);
        Assert.Equal("System", PackageViewModel.InstallBehavior);
        Assert.Contains("1618", vm.InstallBehaviorDescription, StringComparison.Ordinal);
        Assert.Equal("Untitled package", vm.ProjectDisplayName);
        Assert.Equal(_temp.Combine("out"), vm.OutputFolder);
    }

    [Fact]
    public async Task Build_WithMissingFields_ShowsErrorsAndDoesNotBuild()
    {
        using var vm = Create();

        await vm.BuildCommand.ExecuteAsync(null);

        Assert.Equal(StatusSeverity.Error, vm.Status?.Severity);
        Assert.NotNull(vm.NameError);
        Assert.NotNull(vm.ItemsError);
        Assert.Empty(_builder.Requests);
    }

    [Fact]
    public void InvalidName_IsReportedImmediately_AndMarksDirty()
    {
        using var vm = Create();

        vm.Name = "Bad/Name";

        Assert.Contains("not allowed", vm.NameError, StringComparison.Ordinal);
        Assert.True(vm.IsDirty);
        Assert.EndsWith("•", vm.ProjectDisplayName, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NonNullBindingProperties_TrackErrorsAndStatus()
    {
        using var vm = Create();

        vm.Name = "Bad/Name";
        Assert.True(vm.HasNameError);
        vm.Name = "Good Name";
        Assert.False(vm.HasNameError);

        await vm.BuildCommand.ExecuteAsync(null);
        Assert.True(vm.HasStatus);
        Assert.Equal(StatusSeverity.Error, vm.StatusSeverity);
        Assert.NotEmpty(vm.StatusTitle);

        vm.DismissStatusCommand.Execute(null);
        Assert.False(vm.HasStatus);
        Assert.Equal(string.Empty, vm.StatusTitle);
        Assert.Equal(string.Empty, vm.StatusText);
    }

    [Fact]
    public void AddPaths_IgnoresDuplicates()
    {
        using var vm = Create();
        var file = _temp.CreateFile("a.txt");

        vm.AddPaths([file, file, file.ToUpperInvariant()]);

        Assert.Single(vm.Items);
        Assert.True(vm.HasItems);
    }

    [Fact]
    public async Task AddPaths_CalculatesSummary()
    {
        using var vm = Create();
        vm.AddPaths([_temp.CreateFile("folder\\a.txt", "12345")[..^6]]);

        Assert.True(await WaitUntil(() => vm.ContentSummary.Contains("1 file", StringComparison.Ordinal)), vm.ContentSummary);
    }

    [Fact]
    public void RemoveItems_RemovesSelection()
    {
        using var vm = Create();
        vm.AddPaths([_temp.CreateFile("a.txt"), _temp.CreateFile("b.txt")]);

        vm.RemoveItemsCommand.Execute(new List<object> { vm.Items[0] });

        Assert.Equal("b.txt", Assert.Single(vm.Items).Name);
    }

    [Fact]
    public async Task ClearItems_AsksForConfirmation()
    {
        using var vm = Create();
        vm.AddPaths([_temp.CreateFile("a.txt")]);

        _dialogs.ConfirmAnswers.Enqueue(false);
        await vm.ClearItemsCommand.ExecuteAsync(null);
        Assert.Single(vm.Items);

        _dialogs.ConfirmAnswers.Enqueue(true);
        await vm.ClearItemsCommand.ExecuteAsync(null);
        Assert.Empty(vm.Items);
    }

    [Fact]
    public void ApplyPreset_SwitchesToSystemDestination()
    {
        using var vm = Create();

        vm.ApplyPresetCommand.Execute("%ProgramData%\\");

        Assert.True(vm.IsFixedPathDestination);
        Assert.Contains("every user of the device", vm.InstallBehaviorDescription, StringComparison.Ordinal);
        Assert.Equal("%ProgramData%\\", vm.FixedPath);
        Assert.Contains("Choose a folder below the root", vm.DestinationError, StringComparison.Ordinal);

        vm.FixedPath = "%ProgramData%\\Contoso";
        Assert.Null(vm.DestinationError);
        Assert.Contains("ProgramData", vm.DestinationPreview, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SelectedUserFolderIndex_TracksSelection()
    {
        using var vm = Create();

        vm.SelectedUserFolderIndex = 2;

        Assert.Equal(KnownUserFolder.Downloads, vm.SelectedUserFolder.Value);
        Assert.Contains("Downloads", vm.DestinationPreview, StringComparison.Ordinal);
        vm.SelectedUserFolderIndex = 99;
        Assert.Equal(2, vm.SelectedUserFolderIndex);
    }

    [Fact]
    public async Task Build_WhenToolMissing_PromptsForSetup()
    {
        using var vm = CreateValid(toolReady: false);

        await vm.BuildCommand.ExecuteAsync(null);

        Assert.Equal(StatusSeverity.Warning, vm.Status?.Severity);
        Assert.True(vm.ShowToolWarning);
        Assert.Empty(_builder.Requests);
        vm.GoToSettingsCommand.Execute(null);
        Assert.Equal(1, _navigation.SettingsRequests);
    }

    [Fact]
    public async Task Build_Success_ShowsResultAndCopiesCommands()
    {
        using var vm = CreateValid();

        await vm.BuildCommand.ExecuteAsync(null);

        var request = Assert.Single(_builder.Requests);
        Assert.Equal("Contoso", request.Definition.Name);
        Assert.False(request.OverwriteExisting);
        Assert.Equal(StatusSeverity.Success, vm.Status?.Severity);
        Assert.True(vm.HasResult);
        Assert.False(vm.IsBuilding);

        vm.CopyInstallCommandCommand.Execute(null);
        Assert.Equal("install", _clipboard.Text);
        vm.OpenOutputFolderCommand.Execute(null);
        Assert.Contains(vm.LastResult!.PackageFile, _shell.Opened);
    }

    [Fact]
    public async Task Build_AsksBeforeOverwritingExistingPackage()
    {
        using var vm = CreateValid();
        var paths = _builder.GetOutputPaths(vm.ToDefinition(), vm.OutputFolder);
        Directory.CreateDirectory(paths.Folder);
        await File.WriteAllTextAsync(paths.PackageFile, "old", TestContext.Current.CancellationToken);

        _dialogs.ConfirmAnswers.Enqueue(false);
        await vm.BuildCommand.ExecuteAsync(null);
        Assert.Empty(_builder.Requests);

        _dialogs.ConfirmAnswers.Enqueue(true);
        await vm.BuildCommand.ExecuteAsync(null);
        Assert.True(Assert.Single(_builder.Requests).OverwriteExisting);
    }

    [Fact]
    public async Task Build_Failure_ShowsErrorMessage()
    {
        using var temp = new TempDirectory();
        var failing = new FakeBuilder(_ => throw new PackageBuildException("Tool exploded"));
        var paths = TestPaths.Create(temp);
        var settings = new SettingsStore(paths, TestPaths.Logger<SettingsStore>());
        var toolState = new ToolStateViewModel(new FakeToolService(true));
        toolState.Update(new FakeToolService(true).GetStatus());
        using var vm = new PackageViewModel(failing, _dialogs, _shell, _clipboard, _navigation, settings, toolState, TestPaths.Logger<PackageViewModel>())
        {
            Name = "Contoso",
            OutputFolder = temp.Combine("out"),
        };
        vm.AddPaths([temp.CreateFile("a.txt")]);

        await vm.BuildCommand.ExecuteAsync(null);

        Assert.Equal(StatusSeverity.Error, vm.Status?.Severity);
        Assert.Equal("Tool exploded", vm.Status?.Message);
        Assert.False(vm.HasResult);
    }

    [Fact]
    public async Task SaveAndOpenProject_RoundTripsAndClearsDirtyFlag()
    {
        using var vm = CreateValid();
        vm.Version = "2.0";
        vm.IsFixedPathDestination = true;
        vm.FixedPath = "%ProgramFiles%\\Contoso";
        vm.UseHashDetection = true;
        var projectPath = _temp.Combine("Contoso.pkgpilot");
        _dialogs.ProjectSaveLocation = projectPath;

        await vm.SaveProjectCommand.ExecuteAsync(null);

        Assert.False(vm.IsDirty);
        Assert.Equal("Contoso", vm.ProjectDisplayName);

        using var reopened = Create();
        _dialogs.ProjectToOpen = projectPath;
        await reopened.OpenProjectCommand.ExecuteAsync(null);

        Assert.Equal("Contoso", reopened.Name);
        Assert.Equal("2.0", reopened.Version);
        Assert.True(reopened.IsFixedPathDestination);
        Assert.Equal("%ProgramFiles%\\Contoso", reopened.FixedPath);
        Assert.True(reopened.UseHashDetection);
        Assert.Single(reopened.Items);
        Assert.False(reopened.IsDirty);
    }

    [Fact]
    public async Task NewProject_WithUnsavedChanges_RequiresConfirmation()
    {
        using var vm = CreateValid();

        _dialogs.ConfirmAnswers.Enqueue(false);
        await vm.NewProjectCommand.ExecuteAsync(null);
        Assert.Equal("Contoso", vm.Name);

        _dialogs.ConfirmAnswers.Enqueue(true);
        await vm.NewProjectCommand.ExecuteAsync(null);
        Assert.Equal(string.Empty, vm.Name);
        Assert.Empty(vm.Items);
        Assert.False(vm.IsDirty);
    }

    [Fact]
    public async Task OpenProject_WithCorruptFile_ShowsError()
    {
        using var vm = Create();
        var path = _temp.CreateFile("bad.pkgpilot", "{ nope");

        await vm.OpenProjectFileAsync(path);

        Assert.Equal(StatusSeverity.Error, vm.Status?.Severity);
    }

    private static async Task<bool> WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++)
        {
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }

        return condition();
    }

    public void Dispose() => _temp.Dispose();
}

public sealed class SettingsViewModelTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    private sealed class ScriptedToolService(Func<ToolStatus> download) : IContentPrepToolService
    {
        public string ToolPath => "C:\\tools\\IntuneWinAppUtil.exe";

        public ToolStatus GetStatus() => new(ToolPath, false, null, null, null);

        public Task<ToolStatus> DownloadAsync(IProgress<double>? progress, CancellationToken cancellationToken) => Task.FromResult(download());

        public Task<ToolStatus> ImportAsync(string sourcePath, CancellationToken cancellationToken) => Task.FromResult(download());
    }

    private (SettingsViewModel Vm, SettingsStore Store, FakeTheme Theme, ToolStateViewModel State) Create(Func<ToolStatus> download)
    {
        var paths = TestPaths.Create(_temp);
        var store = new SettingsStore(paths, TestPaths.Logger<SettingsStore>());
        var theme = new FakeTheme();
        var service = new ScriptedToolService(download);
        var state = new ToolStateViewModel(service);
        var vm = new SettingsViewModel(service, state, store, new FakeDialogs { Executable = "C:\\x.exe" }, new FakeShell(), theme, paths);
        return (vm, store, theme, state);
    }

    [Fact]
    public async Task Download_RequiresLicenceAcceptance()
    {
        var (vm, store, _, state) = Create(() => new FakeToolService(true).GetStatus());

        Assert.False(vm.DownloadToolCommand.CanExecute(null));
        Assert.False(vm.ImportToolCommand.CanExecute(null));

        vm.AcceptLicence = true;
        Assert.True(vm.DownloadToolCommand.CanExecute(null));
        Assert.Equal(ContentPrepToolInfo.PinnedVersion, store.Current.AcceptedToolLicenceVersion);

        await vm.DownloadToolCommand.ExecuteAsync(null);

        Assert.True(state.IsReady);
        Assert.True(vm.IsToolReady);
        Assert.Equal("Ready", vm.ToolTitle);
        Assert.Equal(StatusSeverity.Success, vm.Status?.Severity);
    }

    [Fact]
    public async Task Download_VerificationFailure_IsReported()
    {
        var (vm, _, _, state) = Create(() => throw new ToolVerificationException("SHA-256 mismatch"));
        vm.AcceptLicence = true;

        await vm.DownloadToolCommand.ExecuteAsync(null);

        Assert.Equal(StatusSeverity.Error, vm.Status?.Severity);
        Assert.Contains("SHA-256", vm.Status?.Message, StringComparison.Ordinal);
        Assert.False(state.IsReady);
        Assert.False(vm.IsWorking);
    }

    [Fact]
    public async Task Import_RejectedFile_IsReported()
    {
        var (vm, _, _, _) = Create(() => throw new ToolVerificationException("not Microsoft"));
        vm.AcceptLicence = true;

        await vm.ImportToolCommand.ExecuteAsync(null);

        Assert.Equal(StatusSeverity.Error, vm.Status?.Severity);
    }

    [Fact]
    public void ThemeChange_IsAppliedAndPersisted()
    {
        var (vm, store, theme, _) = Create(() => throw new InvalidOperationException());

        vm.SelectedThemeIndex = (int)AppTheme.Dark;

        Assert.Equal(AppTheme.Dark, theme.Applied);
        Assert.Equal(AppTheme.Dark, store.Current.Theme);
    }

    [Fact]
    public async Task ToolStatus_DescribesMissingAndUntrustedTools()
    {
        var (vm, _, _, state) = Create(() => throw new InvalidOperationException());
        await state.RefreshAsync();
        Assert.Equal("Not installed", vm.ToolTitle);

        state.Update(new ToolStatus("C:\\t.exe", true, "1.0", null, new SignatureCheckResult(false, null, null, "The file is not signed.")));
        Assert.Equal("Signature check failed", vm.ToolTitle);
        Assert.Contains("not signed", vm.ToolDetails, StringComparison.Ordinal);
    }

    public void Dispose() => _temp.Dispose();
}
