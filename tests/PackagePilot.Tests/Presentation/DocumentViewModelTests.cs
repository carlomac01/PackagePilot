// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

using PackagePilot.Presentation.ViewModels;

namespace PackagePilot.Tests.Presentation;

public sealed class DocumentViewModelTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly FakeNavigation _navigation = new();
    private readonly FakeShell _shell = new();

    private DocumentViewModel Create() => new(_navigation, _shell) { BaseDirectory = _temp.Path };

    [Fact]
    public void Load_ReadsShippedDocument()
    {
        _temp.CreateFile("PRIVACY.md", "# Privacy statement\n\nNothing is collected.");
        var vm = Create();

        vm.Load(AppDocument.Privacy);

        Assert.Null(vm.Error);
        Assert.True(vm.IsMarkdown);
        Assert.Equal("Privacy statement", vm.Title);
        Assert.Contains("Nothing is collected.", vm.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Load_ReportsMissingDocument()
    {
        var vm = Create();

        vm.Load(AppDocument.Licence);

        Assert.NotNull(vm.Error);
        Assert.Equal(string.Empty, vm.Text);
        Assert.False(vm.IsMarkdown);
    }

    [Fact]
    public void Load_RefusesOversizedDocument()
    {
        File.WriteAllText(_temp.Combine("NOTICE"), new string('x', 3 * 1024 * 1024));
        var vm = Create();

        vm.Load(AppDocument.Notice);

        Assert.Contains("too large", vm.Error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("LICENSE", "LICENSE")]
    [InlineData("./PRIVACY.md#network-access", "PRIVACY.md")]
    [InlineData("dependencies.md", "DEPENDENCIES.md")]
    [InlineData("docs/COMPLIANCE-REPORT.md", null)]
    [InlineData("https://example.com/LICENSE", null)]
    [InlineData("", null)]
    public void FromLink_MapsOnlyShippedDocuments(string link, string? expected) =>
        Assert.Equal(expected, AppDocument.FromLink(link)?.FileName);

    [Fact]
    public void OpenLink_RoutesDocumentsInAppAndHttpsToBrowser()
    {
        var vm = Create();

        vm.OpenLink("THIRD-PARTY-NOTICES.md");
        vm.OpenLink("https://github.com/microsoft/Microsoft-Win32-Content-Prep-Tool");
        vm.OpenLink("http://insecure.example.com");
        vm.OpenLink("file:///C:/Windows/win.ini");
        vm.OpenLink("docs/COMPLIANCE-REPORT.md");

        Assert.Equal([AppDocument.ThirdPartyNotices], _navigation.Documents);
        Assert.Equal(["https://github.com/microsoft/Microsoft-Win32-Content-Prep-Tool"], _shell.Opened);
    }

    [Theory]
    [InlineData("PRIVACY.md", true)]
    [InlineData("https://learn.microsoft.com", true)]
    [InlineData("http://example.com", false)]
    [InlineData("docs/ARCHITECTURE.md", false)]
    [InlineData("javascript:alert(1)", false)]
    public void CanOpenLink_OnlyAllowsShippedDocumentsAndHttps(string link, bool expected) =>
        Assert.Equal(expected, DocumentViewModel.CanOpenLink(link));

    [Fact]
    public void Commands_RevealFileAndGoBack()
    {
        var vm = Create();
        vm.Load(AppDocument.Licence);

        vm.ShowInFolderCommand.Execute(null);
        vm.GoBackCommand.Execute(null);

        Assert.Equal([_temp.Combine("LICENSE")], _shell.Opened);
        Assert.Equal(1, _navigation.BackRequests);
    }

    [Fact]
    public void AboutPage_OpensEachDocumentInApp()
    {
        var about = new AboutViewModel(_shell, _navigation);

        about.OpenLicenceCommand.Execute(null);
        about.OpenNoticeCommand.Execute(null);
        about.OpenNoticesCommand.Execute(null);
        about.OpenDependenciesCommand.Execute(null);
        about.OpenPrivacyCommand.Execute(null);

        Assert.Equal(
            [AppDocument.Licence, AppDocument.Notice, AppDocument.ThirdPartyNotices, AppDocument.Dependencies, AppDocument.Privacy],
            _navigation.Documents);
        Assert.Empty(_shell.Opened);
    }

    public void Dispose() => _temp.Dispose();
}
