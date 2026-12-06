// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

using PackagePilot.Core.Extraction;
using PackagePilot.Core.Settings;
using PackagePilot.Presentation.Services;
using PackagePilot.Presentation.ViewModels;
using PackagePilot.Tests.Core;

namespace PackagePilot.Tests.Presentation;

public sealed class ExtractViewModelTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly FakeShell _shell = new();

    private ExtractViewModel Create()
    {
        var paths = TestPaths.Create(_temp);
        var settings = new SettingsStore(paths, TestPaths.Logger<SettingsStore>());
        settings.Save(new AppSettings { OutputFolder = _temp.Combine("out") });
        var extractor = new IntunewinExtractor(paths, TimeProvider.System, TestPaths.Logger<IntunewinExtractor>());
        return new ExtractViewModel(extractor, _dialogs, _shell, settings);
    }

    private string Package(string name = "Contoso.intunewin") =>
        TestPackageWriter.Write(_temp.Combine(name), new Dictionary<string, string> { ["Install.ps1"] = "exit 0", ["Payload\\a.txt"] = "a" });

    [Fact]
    public void Defaults_UseOutputFolderAndSubfolder()
    {
        using var vm = Create();

        Assert.Equal(_temp.Combine("out", "Extracted"), vm.DestinationRoot);
        Assert.True(vm.CreateSubfolder);
        Assert.False(vm.HasPackage);
    }

    [Fact]
    public async Task ChoosingPackage_LoadsDetailsAndPreview()
    {
        using var vm = Create();
        _dialogs.IntunewinFile = Package();

        await vm.BrowsePackageCommand.ExecuteAsync(null);
        await vm.LoadPackageAsync(vm.PackagePath);

        Assert.True(vm.HasPackage);
        Assert.Equal("Install.ps1", vm.PackageSetupFile);
        Assert.Equal(_temp.Combine("out", "Extracted", "Contoso"), vm.DestinationPreview);
    }

    [Fact]
    public async Task InvalidFile_ShowsError()
    {
        using var vm = Create();

        await vm.LoadPackageAsync(_temp.CreateFile("bad.intunewin", "nope"));

        Assert.False(vm.HasPackage);
        Assert.NotNull(vm.PackageError);
    }

    [Fact]
    public async Task Extract_SucceedsAndOpensFolder()
    {
        using var vm = Create();
        var package = Package();
        vm.PackagePath = package;
        await vm.LoadPackageAsync(package);

        await vm.ExtractCommand.ExecuteAsync(null);

        Assert.Equal(StatusSeverity.Success, vm.Status?.Severity);
        Assert.True(vm.HasResult);
        Assert.Equal(2, vm.LastResult!.FileCount);
        Assert.True(File.Exists(Path.Combine(vm.LastResult.DestinationFolder, "Payload", "a.txt")));
        vm.OpenExtractedFolderCommand.Execute(null);
        Assert.Contains(vm.LastResult.DestinationFolder, _shell.Opened);
    }

    [Fact]
    public async Task Extract_IntoNonEmptyFolder_AsksFirst()
    {
        using var vm = Create();
        var package = Package();
        vm.PackagePath = package;
        await vm.LoadPackageAsync(package);
        var destination = _temp.Combine("out", "Extracted", "Contoso");
        Directory.CreateDirectory(destination);
        await File.WriteAllTextAsync(Path.Combine(destination, "existing.txt"), "x", TestContext.Current.CancellationToken);

        _dialogs.ConfirmAnswers.Enqueue(false);
        await vm.ExtractCommand.ExecuteAsync(null);
        Assert.False(vm.HasResult);
        Assert.Single(_dialogs.Confirmations);

        _dialogs.ConfirmAnswers.Enqueue(true);
        await vm.ExtractCommand.ExecuteAsync(null);
        Assert.True(vm.HasResult);
        Assert.True(File.Exists(Path.Combine(destination, "existing.txt")));
    }

    [Fact]
    public async Task Extract_WithoutPackage_ShowsError()
    {
        using var vm = Create();

        await vm.ExtractCommand.ExecuteAsync(null);

        Assert.Equal(StatusSeverity.Error, vm.Status?.Severity);
    }

    [Fact]
    public void Drop_AcceptsOnlyIntunewinFiles()
    {
        using var vm = Create();

        vm.AcceptDroppedFiles(["C:\\x\\notes.txt"]);
        Assert.Equal(StatusSeverity.Warning, vm.Status?.Severity);
        Assert.Equal(string.Empty, vm.PackagePath);

        vm.AcceptDroppedFiles(["C:\\x\\notes.txt", "C:\\x\\App.intunewin"]);
        Assert.Equal("C:\\x\\App.intunewin", vm.PackagePath);
    }

    public void Dispose() => _temp.Dispose();
}
