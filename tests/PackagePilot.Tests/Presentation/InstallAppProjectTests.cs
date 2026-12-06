// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using PackagePilot.Core.Installation;
using PackagePilot.Core.Settings;
using PackagePilot.Presentation.Services;
using PackagePilot.Presentation.ViewModels;

namespace PackagePilot.Tests.Presentation;

public sealed class InstallAppProjectTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly FakeAppBuilder _builder = new();

    public void Dispose() => _temp.Dispose();

    private InstallAppViewModel Create()
    {
        var paths = TestPaths.Create(_temp);
        var settings = new SettingsStore(paths, TestPaths.Logger<SettingsStore>());
        settings.Save(new AppSettings { OutputFolder = _temp.Combine("out") });
        var toolState = new ToolStateViewModel(new FakeToolService(true));
        toolState.Update(new FakeToolService(true).GetStatus());
        return new InstallAppViewModel(_builder, _dialogs, new FakeShell(), new FakeClipboard(), new FakeNavigation(), settings,
            new FakeVerifier(true, "Fabrikam Software"), toolState, TestPaths.Logger<InstallAppViewModel>());
    }

    private string Installer()
    {
        var path = _temp.Combine("downloads", "fabrikam-setup.exe");
        if (!File.Exists(path))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, [.. "MZ"u8, .. new byte[512], .. Encoding.Latin1.GetBytes("Nullsoft Install System"), .. new byte[64]]);
        }

        return path;
    }

    private async Task<InstallAppViewModel> CreateConfiguredAsync()
    {
        var vm = Create();
        await vm.SetInstallerAsync(Installer());
        vm.Name = "Fabrikam";
        vm.InstallerArguments = "/S /NoDesktopIcon /KEY={LicenseKey}";
        vm.LicenseKey = "SECRET-KEY";
        vm.DetectionDisplayName = "Fabrikam*";
        vm.DetectionMinimumVersion = "4.10";
        vm.UninstallDisplayName = "Fabrikam*";
        vm.RestartBehaviorIndex = 3;
        vm.AddBeforeStepCommand.Execute(nameof(InstallStepKind.RemoveFolders));
        vm.BeforeSteps[0].Names = "%ProgramData%\\Fabrikam";
        vm.AddAfterStepCommand.Execute(nameof(InstallStepKind.RestartServices));
        vm.AfterSteps[0].Names = "FabrikamService";
        return vm;
    }

    [Fact]
    public async Task Changes_MarkTheDefinitionUnsaved_AndSaveClearsIt()
    {
        var vm = await CreateConfiguredAsync();
        Assert.True(vm.IsDirty);
        Assert.Equal("Untitled app •", vm.ProjectDisplayName);

        var path = _temp.Combine("Fabrikam.pkgapp");
        _dialogs.AppProjectSaveLocation = path;
        await vm.SaveProjectCommand.ExecuteAsync(null);

        Assert.False(vm.IsDirty);
        Assert.Equal("Fabrikam", vm.ProjectDisplayName);
        Assert.Contains("licence key was not saved", vm.Status!.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET-KEY", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken), StringComparison.Ordinal);

        // The licence key and the output folder are not part of the saved definition; a step is.
        vm.LicenseKey = "OTHER";
        vm.OutputFolder = _temp.Combine("elsewhere");
        Assert.False(vm.IsDirty);
        vm.AfterSteps[0].Names = "FabrikamService2";
        Assert.True(vm.IsDirty);
    }

    [Fact]
    public async Task Open_RestoresTheDefinition_AndAsksForTheKeyBeforeBuilding()
    {
        var saved = await CreateConfiguredAsync();
        var path = _temp.Combine("Fabrikam.pkgapp");
        _dialogs.AppProjectSaveLocation = path;
        await saved.SaveProjectCommand.ExecuteAsync(null);

        var vm = Create();
        _dialogs.AppProjectToOpen = path;
        await vm.OpenProjectCommand.ExecuteAsync(null);

        Assert.Equal("Fabrikam", vm.Name);
        Assert.Equal(saved.InstallerPath, vm.InstallerPath);
        Assert.Equal(saved.InstallerPath, vm.InstallerPathInput);
        Assert.Equal("/S /NoDesktopIcon /KEY={LicenseKey}", vm.InstallerArguments);
        Assert.Equal(3, vm.RestartBehaviorIndex);
        Assert.Equal("%ProgramData%\\Fabrikam", vm.BeforeSteps.Single().Names);
        Assert.Equal("FabrikamService", vm.AfterSteps.Single().Names);
        Assert.Equal("4.10", vm.DetectionMinimumVersion);
        Assert.Contains("NSIS", vm.InstallerDetails, StringComparison.Ordinal);
        Assert.False(vm.IsDirty);
        Assert.True(vm.NeedsLicenseKey);
        Assert.Equal(StatusSeverity.Warning, vm.Status!.Severity);

        await vm.BuildCommand.ExecuteAsync(null);
        Assert.Equal("Enter the licence key", vm.Status!.Title);
        Assert.Empty(_builder.Requests);

        vm.LicenseKey = "SECRET-KEY";
        Assert.False(vm.NeedsLicenseKey);
        Assert.Equal(saved.InstallScriptPreview, vm.InstallScriptPreview);
        _dialogs.ConfirmAnswers.Enqueue(true);
        await vm.BuildCommand.ExecuteAsync(null);
        Assert.Equal("SECRET-KEY", Assert.Single(_builder.Requests).Definition.LicenseKey);
    }

    [Fact]
    public async Task OpenOrNew_WithUnsavedChanges_AsksFirst()
    {
        var vm = await CreateConfiguredAsync();
        _dialogs.AppProjectToOpen = _temp.CreateFile("x.pkgapp", "{ \"SchemaVersion\": 1 }");

        _dialogs.ConfirmAnswers.Enqueue(false);
        await vm.OpenProjectCommand.ExecuteAsync(null);
        Assert.Equal("Fabrikam", vm.Name);
        Assert.Equal("Discard unsaved changes?", _dialogs.Confirmations[^1]);

        _dialogs.ConfirmAnswers.Enqueue(true);
        await vm.StartOverCommand.ExecuteAsync(null);
        Assert.Equal(string.Empty, vm.Name);
        Assert.False(vm.IsDirty);
        Assert.Empty(vm.BeforeSteps);
    }

    [Fact]
    public async Task OpeningAnInvalidFile_ShowsAnError()
    {
        var vm = Create();
        await vm.OpenProjectFileAsync(_temp.CreateFile("bad.pkgapp", "nope"));
        Assert.Equal(StatusSeverity.Error, vm.Status!.Severity);
    }
}
