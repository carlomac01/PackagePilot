// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using PackagePilot.Core;
using PackagePilot.Core.Installation;
using PackagePilot.Core.Packaging;
using PackagePilot.Core.Settings;
using PackagePilot.Core.Tooling;
using PackagePilot.Presentation.Services;
using PackagePilot.Presentation.ViewModels;

namespace PackagePilot.Tests.Presentation;

internal sealed class FakeAppBuilder : IAppPackageBuilder
{
    public List<AppPackageBuildRequest> Requests { get; } = [];

    public PackageOutputPaths GetOutputPaths(string name, string outputRoot) =>
        new AppPackageBuilder(new FakeToolService(true), new ProcessRunner(), new AppPaths(outputRoot), TimeProvider.System, TestPaths.Logger<AppPackageBuilder>())
            .GetOutputPaths(name, outputRoot);

    public Task<PackageBuildResult> BuildAsync(AppPackageBuildRequest request, IProgress<PackageBuildProgress>? progress, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        return Task.FromResult(new PackageBuildResult(GetOutputPaths(request.Definition.Name, request.OutputRoot), "install", "uninstall", 2, 2048, [], TimeSpan.FromSeconds(1)));
    }
}

public sealed class InstallAppViewModelTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly FakeClipboard _clipboard = new();
    private readonly FakeAppBuilder _builder = new();

    public void Dispose() => _temp.Dispose();

    private InstallAppViewModel Create(bool toolReady = true)
    {
        var paths = TestPaths.Create(_temp);
        var settings = new SettingsStore(paths, TestPaths.Logger<SettingsStore>());
        settings.Save(new AppSettings { OutputFolder = _temp.Combine("out") });
        var toolState = new ToolStateViewModel(new FakeToolService(toolReady));
        toolState.Update(new FakeToolService(toolReady).GetStatus());
        return new InstallAppViewModel(_builder, _dialogs, new FakeShell(), _clipboard, new FakeNavigation(), settings,
            new FakeVerifier(true, "Fabrikam Software"), toolState, TestPaths.Logger<InstallAppViewModel>());
    }

    private string FakeNsisInstaller()
    {
        var path = _temp.Combine("downloads", "fabrikam-setup.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, [.. "MZ"u8, .. new byte[512], .. Encoding.Latin1.GetBytes("Nullsoft Install System"), .. new byte[64]]);
        return path;
    }

    [Fact]
    public async Task ChoosingAnInstaller_SuggestsSilentSwitchesAndShowsTheSignature()
    {
        var vm = Create();
        _dialogs.Installer = FakeNsisInstaller();

        await vm.BrowseInstallerCommand.ExecuteAsync(null);

        Assert.True(vm.HasInstaller);
        Assert.Equal("fabrikam-setup.exe", vm.InstallerFileName);
        Assert.Equal("/S", vm.InstallerArguments);
        Assert.Contains("NSIS", vm.InstallerDetails, StringComparison.Ordinal);
        Assert.Equal("Signed by Fabrikam Software", vm.InstallerSignature);
        Assert.Contains(vm.ReviewFiles, f => f.Name == "fabrikam-setup.exe");
    }

    [Fact]
    public async Task ChoosingAnInstaller_DoesNotOverwriteWhatTheUserTyped()
    {
        var vm = Create();
        vm.InstallerArguments = "/S /NoDesktopIcon";

        await vm.SetInstallerAsync(FakeNsisInstaller());

        Assert.Equal("/S /NoDesktopIcon", vm.InstallerArguments);
        Assert.Equal("/S", vm.SuggestedArguments);
    }

    [Fact]
    public async Task Steps_CanBeAddedReorderedAndRemoved_AndAppearInTheReview()
    {
        var vm = Create();
        await vm.SetInstallerAsync(FakeNsisInstaller());
        vm.UninstallDisplayName = "Fabrikam*";

        vm.AddReplacePreviousVersionStepsCommand.Execute(null);
        vm.AddBeforeStepCommand.Execute(nameof(InstallStepKind.RemoveFolders));
        vm.BeforeSteps[2].Names = "%ProgramFiles%\\Fabrikam";
        vm.AddAfterStepCommand.Execute(nameof(InstallStepKind.RestartServices));
        vm.AfterSteps[0].Names = "FabrikamService";

        Assert.Equal(3, vm.BeforeSteps.Count);
        Assert.Equal(InstallStepKind.StopProcesses, vm.BeforeSteps[0].Kind);
        Assert.Equal("fabrikam*", vm.BeforeSteps[0].Names);
        Assert.Equal(InstallStepKind.UninstallByName, vm.BeforeSteps[1].Kind);
        Assert.Equal("Fabrikam*", vm.BeforeSteps[1].Names);
        Assert.Equal("/S", vm.BeforeSteps[1].Arguments);
        Assert.Equal("3. Delete folders", vm.BeforeSteps[2].Header);
        Assert.Contains("Restart-PackageServices -Names @('FabrikamService')", vm.InstallScriptPreview, StringComparison.Ordinal);
        Assert.Equal(6, vm.ReviewSteps.Count); // 3 before, the installer, 1 after, the exit code

        // The last "before" step moves past the installer into the "after" list.
        var remove = vm.BeforeSteps[2];
        vm.MoveStepDownCommand.Execute(remove);
        Assert.Same(remove, vm.AfterSteps[0]);
        vm.MoveStepUpCommand.Execute(remove);
        Assert.Same(remove, vm.BeforeSteps[^1]);

        vm.RemoveStepCommand.Execute(remove);
        Assert.Equal(2, vm.BeforeSteps.Count);
    }

    [Fact]
    public async Task NewStepOptions_FlowIntoThePreview()
    {
        var vm = Create();
        await vm.SetInstallerAsync(FakeNsisInstaller());

        vm.AddAfterStepCommand.Execute(nameof(InstallStepKind.RunCommand));
        var command = vm.AfterSteps[0];
        Assert.True(command.ShowSuccessExitCodes);
        Assert.Equal("0", command.SuccessExitCodesPlaceholder);
        command.Path = "cmd.exe";
        command.Arguments = "/c exit 3010";
        command.SuccessExitCodes = "0, 3010";

        vm.AddAfterStepCommand.Execute(nameof(InstallStepKind.CopyFiles));
        var copy = vm.AfterSteps[1];
        Assert.True(copy.ShowCopyContents);
        copy.Path = "*";
        copy.Destination = "%PUBLIC%\\Adobe";

        vm.AddAfterStepCommand.Execute(nameof(InstallStepKind.StartServices));
        vm.AfterSteps[2].Names = "*Adobe*";

        Assert.All(vm.AfterSteps, s => Assert.False(s.HasError, s.Error));
        Assert.Contains("-SuccessCodes @(0, 3010)", vm.InstallScriptPreview, StringComparison.Ordinal);
        Assert.Contains("Copy-PackageItem -Source $PackageFiles", vm.InstallScriptPreview, StringComparison.Ordinal);
        Assert.Contains("Start-PackageServices -Names @('*Adobe*')", vm.InstallScriptPreview, StringComparison.Ordinal);

        command.SuccessExitCodes = "zero";
        Assert.True(command.HasError);
    }

    [Fact]
    public async Task StepErrors_AreShownOnTheStep()
    {
        var vm = Create();
        await vm.SetInstallerAsync(FakeNsisInstaller());

        vm.AddBeforeStepCommand.Execute(nameof(InstallStepKind.RemoveFolders));
        vm.BeforeSteps[0].Names = "C:\\Program Files";

        Assert.True(vm.BeforeSteps[0].HasError);
        vm.BeforeSteps[0].Names = "C:\\Program Files\\Fabrikam";
        Assert.False(vm.BeforeSteps[0].HasError);
    }

    [Fact]
    public async Task LicenceKey_IsHiddenInPreviewsAndWarnsWhenUnused()
    {
        var vm = Create();
        await vm.SetInstallerAsync(FakeNsisInstaller());

        vm.LicenseKey = "SECRET-123";
        Assert.True(vm.HasLicenseKeyWarning);
        vm.InsertTokenCommand.Execute("{LicenseKey}");

        Assert.Equal("/S {LicenseKey}", vm.InstallerArguments);
        Assert.False(vm.HasLicenseKeyWarning);
        foreach (var script in new[] { vm.InstallScriptPreview, vm.DetectionScriptPreview, vm.UninstallScriptPreview })
        {
            Assert.DoesNotContain("SECRET-123", script, StringComparison.Ordinal);
        }

        vm.SelectedScriptIndex = 0;
        vm.CopySelectedScriptCommand.Execute(null);
        Assert.DoesNotContain("SECRET-123", _clipboard.Text!, StringComparison.Ordinal);
    }

    [Fact]
    public void ScriptSelector_SwitchesBetweenThePreviews()
    {
        var vm = Create();
        vm.SelectedScriptIndex = 1;
        Assert.Equal(vm.DetectionScriptPreview, vm.SelectedScript);
        Assert.Equal("Detect.ps1", vm.SelectedScriptName);
        vm.SelectedScriptIndex = 2;
        Assert.Equal(vm.UninstallScriptPreview, vm.SelectedScript);
    }

    [Fact]
    public async Task Build_ShowsErrorsFirst_ThenConfirmsWithASummary_ThenBuilds()
    {
        var vm = Create();
        await vm.BuildCommand.ExecuteAsync(null);
        Assert.Equal(StatusSeverity.Error, vm.Status!.Severity);
        Assert.True(vm.HasNameError);
        Assert.True(vm.HasInstallerError);
        Assert.Empty(_builder.Requests);

        await vm.SetInstallerAsync(FakeNsisInstaller());
        vm.Name = "Fabrikam";
        vm.DetectionDisplayName = "Fabrikam*";
        vm.UninstallDisplayName = "Fabrikam*";

        // Declining the confirmation builds nothing.
        _dialogs.ConfirmAnswers.Enqueue(false);
        await vm.BuildCommand.ExecuteAsync(null);
        Assert.Empty(_builder.Requests);
        Assert.Equal("Build this package?", _dialogs.Confirmations[^1]);

        _dialogs.ConfirmAnswers.Enqueue(true);
        await vm.BuildCommand.ExecuteAsync(null);
        var request = Assert.Single(_builder.Requests);
        Assert.Equal("/S", request.Definition.InstallerArguments);
        Assert.True(vm.HasResult);
        Assert.Equal(StatusSeverity.Success, vm.Status!.Severity);
    }

    [Fact]
    public void ConfirmationText_DescribesThePackage()
    {
        var vm = Create();
        vm.Name = "Fabrikam";
        vm.LicenseKey = "K";
        var definition = vm.ToDefinition();
        var text = vm.ConfirmationText(definition, _builder.GetOutputPaths("Fabrikam", _temp.Combine("out")), exists: true);

        Assert.Contains("Fabrikam.intunewin", text, StringComparison.Ordinal);
        Assert.Contains("The install script will:", text, StringComparison.Ordinal);
        Assert.Contains("licence key is stored in plain text", text, StringComparison.Ordinal);
        Assert.Contains("will be replaced", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Build_RequiresTheTool()
    {
        var vm = Create(toolReady: false);
        await vm.SetInstallerAsync(FakeNsisInstaller());
        vm.Name = "Fabrikam";
        vm.DetectionDisplayName = "Fabrikam*";
        vm.UninstallDisplayName = "Fabrikam*";

        await vm.BuildCommand.ExecuteAsync(null);

        Assert.Equal("Content Prep Tool required", vm.Status!.Title);
        Assert.Empty(_builder.Requests);
    }

    [Fact]
    public async Task StartOver_ClearsEverything()
    {
        var vm = Create();
        await vm.SetInstallerAsync(FakeNsisInstaller());
        vm.AddBeforeStepCommand.Execute(nameof(InstallStepKind.Wait));
        _dialogs.ConfirmAnswers.Enqueue(true);

        await vm.StartOverCommand.ExecuteAsync(null);

        Assert.False(vm.HasInstaller);
        Assert.Empty(vm.BeforeSteps);
        Assert.Equal(string.Empty, vm.Name);
        Assert.Equal(string.Empty, vm.InstallerArguments);
    }
}
