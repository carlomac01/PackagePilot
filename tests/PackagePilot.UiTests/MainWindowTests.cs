// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

using System.IO.Compression;
using System.Text.Json;
using System.Windows.Automation;
using PackagePilot.Core;

namespace PackagePilot.UiTests;

/// <summary>End-to-end UI tests. Each test starts its own app instance with an isolated data folder.</summary>
[Collection("UI")]
public sealed class MainWindowTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "PackagePilotUiTests", Guid.NewGuid().ToString("N")[..10]);

    public MainWindowTests()
    {
        Assert.SkipWhen(AppSession.FindApplication() is null, "Build the DevHost flavour first: build/Start-DevHost.ps1 -NoStart");
        Directory.CreateDirectory(_root);
    }

    private string DataDirectory => Path.Combine(_root, "data");

    private void WriteSettings(object settings)
    {
        Directory.CreateDirectory(DataDirectory);
        File.WriteAllText(Path.Combine(DataDirectory, "settings.json"), JsonSerializer.Serialize(settings));
    }

    private static string? RealTool()
    {
        var path = Environment.GetEnvironmentVariable("PACKAGEPILOT_TEST_TOOL");
        return !string.IsNullOrEmpty(path) && File.Exists(path) ? path : null;
    }

    [Fact]
    public void Launch_ShowsBuilderWithToolWarning()
    {
        using var app = AppSession.Start(DataDirectory);

        Assert.Equal("PackagePilot", app.Window.Current.Name);
        Assert.True(app.IsVisible("ToolWarning"), "The tool warning should be shown when the tool is not installed.");
        Assert.Equal("Untitled package", app.GetText("ProjectName"));
        Assert.Equal("System", app.GetText("InstallBehavior"));
        app.Screenshot("01-main-light");
    }

    [Fact]
    public void Build_WithEmptyForm_ShowsValidationErrors()
    {
        using var app = AppSession.Start(DataDirectory);

        app.Invoke("BuildButton");

        Assert.True(AppSession.WaitUntil(() => app.IsVisible("StatusInfoBar")));
        Assert.Equal("Enter a package name.", app.GetText("NameError"));
        Assert.Equal("Add at least one file or folder to package.", app.GetText("ItemsError"));
        app.Screenshot("02-validation-errors");
    }

    [Fact]
    public void InvalidName_ShowsInlineError_AndMarksProjectUnsaved()
    {
        using var app = AppSession.Start(DataDirectory);

        app.SetText("NameTextBox", "Bad/Name");

        Assert.True(AppSession.WaitUntil(() => app.TryFind("NameError")?.Current.Name.Contains("not allowed", StringComparison.Ordinal) == true));
        Assert.EndsWith("•", app.GetText("ProjectName"), StringComparison.Ordinal);
    }

    /// <summary>
    /// x:Bind does not call binding functions when their argument is null, so messages bound through a converter
    /// would stay on screen after being cleared. These check that cleared messages really disappear.
    /// </summary>
    [Fact]
    public void ClearedMessages_DisappearFromTheScreen()
    {
        using var app = AppSession.Start(DataDirectory);

        app.SetText("NameTextBox", "Bad/Name");
        Assert.True(AppSession.WaitUntil(() => app.IsVisible("NameError")));
        app.SetText("NameTextBox", "Good Name");
        Assert.True(AppSession.WaitUntil(() => !app.IsVisible("NameError"), TimeSpan.FromSeconds(5)), "The name error stayed on screen after the name was fixed.");

        app.Invoke("BuildButton");
        Assert.True(AppSession.WaitUntil(() => app.IsVisible("StatusInfoBar")));
        var close = AppSession.WaitFor(() => app.Find("StatusInfoBar").FindFirst(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
            new PropertyCondition(AutomationElement.NameProperty, "Close"))));
        Assert.NotNull(close);
        ((InvokePattern)close!.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
        Assert.True(AppSession.WaitUntil(() => !app.IsVisible("StatusInfoBar"), TimeSpan.FromSeconds(5)), "The dismissed status bar is still in the layout.");
    }

    [Fact]
    public void FixedPathDestination_SwitchesToSystemInstallBehavior()
    {
        using var app = AppSession.Start(DataDirectory);

        app.Select("FixedPathRadio");
        Assert.Equal("System", app.GetText("InstallBehavior"));

        app.SetText("FixedPathTextBox", "%ProgramData%\\Contoso\\Templates");
        Assert.True(AppSession.WaitUntil(() => app.GetText("DestinationPreview").Contains("ProgramData", StringComparison.OrdinalIgnoreCase)));

        app.SetText("FixedPathTextBox", "%TEMP%\\Contoso");
        Assert.True(AppSession.WaitUntil(() => app.IsVisible("DestinationError")));
        app.ScrollTo("DestinationPreview");
        app.Screenshot("03-fixed-destination-error");
    }

    [Fact]
    public void Settings_RequiresLicenceAcceptanceBeforeDownload()
    {
        using var app = AppSession.Start(DataDirectory);

        app.Navigate("Settings");
        Assert.True(AppSession.WaitUntil(() => app.TryFind("ToolStatusTitle")?.Current.Name == "Not installed"));
        Assert.False(app.Find("DownloadToolButton").Current.IsEnabled);
        Assert.False(app.Find("ImportToolButton").Current.IsEnabled);

        app.Toggle("AcceptLicenceCheckBox");

        Assert.True(AppSession.WaitUntil(() => app.Find("DownloadToolButton").Current.IsEnabled));
        Assert.True(app.Find("ImportToolButton").Current.IsEnabled);
        app.Screenshot("04-settings");

        // The acceptance is remembered for the pinned tool version.
        var settings = File.ReadAllText(Path.Combine(DataDirectory, "settings.json"));
        Assert.Contains(ContentPrepToolInfo.PinnedVersion, settings, StringComparison.Ordinal);
    }

    [Fact]
    public void Settings_DownloadsAndVerifiesTool_WhenNetworkTestsEnabled()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("PACKAGEPILOT_UI_NETWORK") == "1", "Set PACKAGEPILOT_UI_NETWORK=1 to run the live download test.");
        WriteSettings(new { AcceptedToolLicenceVersion = ContentPrepToolInfo.PinnedVersion });
        using var app = AppSession.Start(DataDirectory);

        app.Navigate("Settings");
        app.Invoke("DownloadToolButton");

        Assert.True(AppSession.WaitUntil(() => app.TryFind("ToolStatusTitle")?.Current.Name == "Ready", TimeSpan.FromSeconds(90)));
        Assert.True(File.Exists(Path.Combine(DataDirectory, "Tools", ContentPrepToolInfo.ExecutableName)));
        app.Screenshot("05-settings-tool-ready");
    }

    [Fact]
    public void ExtractPage_OpensPackageAndExtractsFiles()
    {
        var package = PackagePilot.Tests.Core.TestPackageWriter.Write(
            Path.Combine(_root, "Contoso Tools.intunewin"),
            new Dictionary<string, string> { ["Install.ps1"] = "exit 0", ["Payload\\Templates\\Letter.dotx"] = "letter" });
        var output = Path.Combine(_root, "extracted");
        using var app = AppSession.Start(DataDirectory);

        app.Navigate("Extract package");
        app.SetText("PackagePathTextBox", package);
        Assert.True(AppSession.WaitUntil(() => app.TryFind("PackageSetupFile")?.Current.Name == "Install.ps1"), "Package details were not shown.");
        app.SetText("DestinationTextBox", output);
        Assert.True(AppSession.WaitUntil(() => app.GetText("ExtractDestinationPreview").EndsWith("Contoso Tools", StringComparison.Ordinal)));
        app.Screenshot("11-extract-ready");

        app.Invoke("ExtractButton");

        Assert.True(AppSession.WaitUntil(() => app.IsVisible("ExtractResultSummary"), TimeSpan.FromSeconds(30)), "The extraction did not finish.");
        Assert.Equal("letter", File.ReadAllText(Path.Combine(output, "Contoso Tools", "Payload", "Templates", "Letter.dotx")));
        Assert.True(app.IsVisible("OpenExtractedFolderButton"));
        app.Screenshot("12-extract-done");
    }

    [Fact]
    public void ExtractPage_ShowsErrorForInvalidFile()
    {
        var bogus = Path.Combine(_root, "bogus.intunewin");
        File.WriteAllText(bogus, "not a package");
        using var app = AppSession.Start(DataDirectory);

        app.Navigate("Extract package");
        app.SetText("PackagePathTextBox", bogus);

        Assert.True(AppSession.WaitUntil(() => app.TryFind("PackageError")?.Current.Name.Contains("not a .intunewin", StringComparison.Ordinal) == true));
        app.Screenshot("13-extract-invalid");
    }

    [Fact]
    public void About_ShowsVersionAndDisclaimer()
    {
        using var app = AppSession.Start(DataDirectory);

        app.Navigate("About");

        Assert.NotNull(app.FindByName("Disclaimer", ControlType.Text));
        app.Screenshot("06-about");

        // Each document row keeps its full title, even in a narrow window.
        ((TransformPattern)app.Window.GetCurrentPattern(TransformPattern.Pattern)).Resize(640, 820);
        Thread.Sleep(800);
        // Rows below the fold report an empty rectangle, so each one is scrolled into view before it is measured.
        foreach (var (id, title) in new[]
        {
            ("AboutLicenceButton", "Licence"), ("AboutNoticeButton", "Notice"), ("AboutNoticesButton", "Third-party notices"),
            ("AboutDependenciesButton", "Dependencies"), ("AboutPrivacyButton", "Privacy statement"),
            ("AboutToolLicenceButton", "Content Prep Tool licence"),
        })
        {
            app.ScrollTo(id);
            var text = app.FindByName(title, ControlType.Text);
            var row = TreeWalker.ControlViewWalker.GetParent(text);
            while (row is not null && row.Current.ControlType != ControlType.Button)
            {
                row = TreeWalker.ControlViewWalker.GetParent(row);
            }

            Assert.NotNull(row);
            Assert.Equal(id, row!.Current.AutomationId);
            Assert.True(row.Current.BoundingRectangle.Width > 400, $"Row '{title}' is too narrow ({row.Current.BoundingRectangle.Width}).");
        }

        app.Screenshot("06b-about-narrow");
    }

    [Fact]
    public void About_ShowsFormattedDocumentsInApp()
    {
        using var app = AppSession.Start(DataDirectory);
        app.Navigate("About");

        // Markdown document: real headings (with heading levels for screen readers) and a rendered table.
        app.Invoke("AboutNoticesButton");
        var heading = app.FindByName("Third-party notices", ControlType.Text);
        Assert.NotEqual(AutomationHeadingLevel.None, (AutomationHeadingLevel)heading.GetCurrentPropertyValue(AutomationElement.HeadingLevelProperty));
        Assert.NotNull(app.FindByName("Components redistributed in binary releases", ControlType.Text));
        Assert.NotNull(app.FindByName("Component", ControlType.Text));
        Assert.DoesNotContain(
            app.Window.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text)).Cast<AutomationElement>(),
            e => e.Current.Name.StartsWith("## ", StringComparison.Ordinal) || e.Current.Name.StartsWith("| ", StringComparison.Ordinal));
        app.Screenshot("14-document-notices");

        // Back returns to About; the plain-text licence opens next.
        app.Invoke("DocumentBackButton");
        app.Invoke("AboutLicenceButton");
        Assert.True(AppSession.WaitUntil(() => app.Window.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.NameProperty, "Licence")) is not null));
        app.Screenshot("15-document-licence");

        app.Invoke("DocumentBackButton");
        app.Invoke("AboutPrivacyButton");
        Assert.NotNull(app.FindByName("Privacy statement", ControlType.Text));
        app.Screenshot("16-document-privacy");
    }

    /// <summary>
    /// In a wide window every page's content is centred at the same position. Guards against the ScrollViewer
    /// centring glitch where a page with little content was shifted right and cut off.
    /// </summary>
    [Fact]
    public void Pages_AreCentredConsistentlyInWideWindow()
    {
        using var app = AppSession.Start(DataDirectory);
        ((TransformPattern)app.Window.GetCurrentPattern(TransformPattern.Pattern)).Resize(1480, 840);
        Thread.Sleep(800);

        var lefts = new Dictionary<string, double>();
        foreach (var (navigation, title) in new[] { ("Distribute files", "Distribute files"), ("Install app", "Install an app"), ("Extract package", "Extract a package"), ("Settings", "Settings"), ("About", "About") })
        {
            app.Navigate(navigation);
            var heading = AppSession.WaitFor(() => app.Window.FindAll(TreeScope.Descendants, new AndCondition(
                    new PropertyCondition(AutomationElement.NameProperty, title),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text)))
                .Cast<AutomationElement>()
                .FirstOrDefault(e => (AutomationHeadingLevel)e.GetCurrentPropertyValue(AutomationElement.HeadingLevelProperty) == AutomationHeadingLevel.Level1));
            Assert.NotNull(heading);
            lefts[navigation] = heading!.Current.BoundingRectangle.Left;
        }

        app.Screenshot("18-extract-wide");
        Assert.True(lefts.Values.Max() - lefts.Values.Min() <= 4,
            "Page titles are not aligned: " + string.Join(", ", lefts.Select(l => $"{l.Key}={l.Value:N0}")));
    }

    [Fact]
    public void DarkTheme_IsApplied()
    {
        WriteSettings(new { Theme = "Dark" });
        using var app = AppSession.Start(DataDirectory);

        app.Screenshot("07-main-dark");
        app.Navigate("Settings");
        app.Screenshot("08-settings-dark");
        app.Navigate("About");
        app.Invoke("AboutNoticesButton");
        Assert.NotNull(app.FindByName("Third-party notices", ControlType.Text));
        app.Screenshot("17-document-notices-dark");
    }

    /// <summary>
    /// Switching the theme while the app runs must restyle warning banners on pages that are already loaded (cached),
    /// not leave a light banner with light text on a dark page.
    /// </summary>
    [Fact]
    public void ThemeChange_WhileRunning_RestylesWarningBanners()
    {
        WriteSettings(new { Theme = "Light" });
        using var app = AppSession.Start(DataDirectory);
        app.Navigate("Install app");
        Assert.True(app.BackgroundBrightness(app.Find("AppToolWarning")) > 170, "In light theme the warning banner should be light.");
        app.Navigate("Distribute files");
        Assert.True(app.BackgroundBrightness(app.Find("ToolWarning")) > 170, "In light theme the warning banner should be light.");

        app.Navigate("Settings");
        var dark = app.FindByName("Dark", ControlType.RadioButton);
        ((SelectionItemPattern)dark.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
        Thread.Sleep(500);

        app.Navigate("Distribute files");
        app.Screenshot("26-theme-switched-dark");
        var distribute = app.BackgroundBrightness(app.Find("ToolWarning"));
        app.Navigate("Install app");
        var install = app.BackgroundBrightness(app.Find("AppToolWarning"));
        Assert.True(distribute < 110 && install < 110, $"After switching to dark the warning banners stayed light (brightness {distribute:N0} and {install:N0}).");
    }

    [Fact]
    public void InteractiveControls_HaveAccessibleNames()
    {
        using var app = AppSession.Start(DataDirectory);
        var types = new[] { ControlType.Button, ControlType.Edit, ControlType.CheckBox, ControlType.RadioButton, ControlType.ComboBox, ControlType.List };
        var unnamed = new List<string>();

        foreach (var type in types)
        {
            foreach (AutomationElement element in app.Window.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, type)))
            {
                if (string.IsNullOrWhiteSpace(element.Current.Name) && element.Current.IsKeyboardFocusable)
                {
                    unnamed.Add($"{type.ProgrammaticName} {element.Current.AutomationId} ({element.Current.ClassName})");
                }
            }
        }

        Assert.True(unnamed.Count == 0, "Controls without an accessible name: " + string.Join(", ", unnamed));
        Assert.True(app.Find("BuildButton").Current.IsKeyboardFocusable);
    }

    [Fact]
    public void OpenProjectFromCommandLine_ThenBuild_ProducesIntunewinPackage()
    {
        var tool = RealTool();
        Assert.SkipWhen(tool is null, "Set PACKAGEPILOT_TEST_TOOL to a genuine IntuneWinAppUtil.exe to run the end-to-end UI test.");

        // Arrange: tool installed, output folder configured, content and a saved project on disk.
        Directory.CreateDirectory(Path.Combine(DataDirectory, "Tools"));
        File.Copy(tool!, Path.Combine(DataDirectory, "Tools", ContentPrepToolInfo.ExecutableName));
        var output = Path.Combine(_root, "output");
        WriteSettings(new { OutputFolder = output });

        var content = Directory.CreateDirectory(Path.Combine(_root, "content", "Templates"));
        File.WriteAllText(Path.Combine(content.FullName, "Letter.dotx"), "template");
        Directory.CreateDirectory(Path.Combine(content.FullName, "Logos"));
        File.WriteAllText(Path.Combine(content.FullName, "Logos", "logo.svg"), "<svg/>");
        var project = Path.Combine(_root, "Contoso Templates.pkgpilot");
        File.WriteAllText(project, JsonSerializer.Serialize(new
        {
            SchemaVersion = 1,
            Name = "Contoso Templates",
            Version = "2.1",
            Publisher = "Contoso IT",
            Items = new[] { new { Path = content.FullName } },
            DestinationKind = "UserFolder",
            UserFolder = "Documents",
            SubPath = "Contoso",
            FixedPath = string.Empty,
            DetectionMode = "FileHash",
        }));

        using var app = AppSession.Start(DataDirectory, project);
        Assert.True(AppSession.WaitUntil(() => app.GetValue("NameTextBox") == "Contoso Templates"));
        Assert.False(app.IsVisible("ToolWarning"));
        app.Screenshot("09-project-loaded");

        // Act
        app.Invoke("BuildButton");

        // Assert
        Assert.True(AppSession.WaitUntil(() => app.IsVisible("PackageFileText"), TimeSpan.FromSeconds(90)),
            "The result card did not appear.");
        var packageFile = Path.Combine(output, "Contoso Templates", "Contoso Templates.intunewin");
        Assert.True(File.Exists(packageFile));
        Assert.Equal(packageFile, app.GetValue("PackageFileText"));
        Assert.Equal("powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\\Install.ps1", app.GetValue("InstallCommandText"));
        using (var archive = ZipFile.OpenRead(packageFile))
        {
            Assert.NotNull(archive.GetEntry("IntuneWinPackage/Metadata/Detection.xml"));
        }

        Assert.True(File.Exists(Path.Combine(output, "Contoso Templates", "Scripts", "Detect.ps1")));
        app.ScrollTo("ShowPackageButton");
        app.Screenshot("10-build-result");
    }

    private string FakeNsisInstaller()
    {
        var path = Path.Combine(_root, "downloads", "contoso-setup.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, [.. "MZ"u8, .. new byte[512], .. System.Text.Encoding.Latin1.GetBytes("Nullsoft Install System"), .. new byte[64]]);
        return path;
    }

    private static void ConfigureInstallApp(AppSession app, string installer)
    {
        app.Navigate("Install app");
        app.SetText("InstallerPathTextBox", installer);
        Assert.True(AppSession.WaitUntil(() => app.GetText("InstallerDetails").Contains("NSIS", StringComparison.Ordinal)), app.GetText("InstallerDetails"));
        Assert.Equal("/S", app.GetValue("InstallerArgumentsTextBox"));
        app.SetText("AppNameTextBox", "Contoso Viewer");
        app.SetText("DetectionNameTextBox", "Contoso Viewer*");
        app.SetText("UninstallNameTextBox", "Contoso Viewer*");
        app.Invoke("ReplacePreviousButton");
    }

    [Fact]
    public void InstallApp_ReadsTheInstaller_AndPreviewsStepsAndScripts()
    {
        using var app = AppSession.Start(DataDirectory);
        ConfigureInstallApp(app, FakeNsisInstaller());
        app.Screenshot("20-install-app-top");

        // Add a step after the installer from the menu.
        app.Invoke("AddAfterStepButton");
        var menuItem = app.FindByName("Restart services", ControlType.MenuItem);
        ((InvokePattern)menuItem.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
        Thread.Sleep(400);

        var preview = app.GetValue("ScriptPreview");
        Assert.Contains("Stop-PackageProcesses -Names @('contoso*')", preview, StringComparison.Ordinal);
        Assert.Contains("Uninstall-PackageApps -Pattern 'Contoso Viewer*' -ExtraArguments (Expand-PackageValue '/S')", preview, StringComparison.Ordinal);
        Assert.Contains("Restart-PackageServices", preview, StringComparison.Ordinal);
        Assert.NotNull(app.FindByName("contoso-setup.exe", ControlType.Text));
        Assert.Equal("An installed app named 'Contoso Viewer*'", app.GetText("ReviewDetection"));

        app.ScrollTo("ScriptPreview");
        app.Screenshot("21-install-app-review");

        // A command with its own success codes, and starting services.
        app.Invoke("AddAfterStepButton");
        ((InvokePattern)app.FindByName("Run a command", ControlType.MenuItem).GetCurrentPattern(InvokePattern.Pattern)).Invoke();
        Thread.Sleep(400);
        app.Invoke("AddAfterStepButton");
        ((InvokePattern)app.FindByName("Start services", ControlType.MenuItem).GetCurrentPattern(InvokePattern.Pattern)).Invoke();
        Thread.Sleep(400);
        app.ScrollTo("AddAfterStepButton");
        if (!AppSession.WaitUntil(() => app.IsVisible("StepSuccessCodes"), TimeSpan.FromSeconds(5)))
        {
            Assert.Fail("The success exit codes field is missing on a command step. See " + app.Screenshot("28-install-app-command-step-missing"));
        }
        app.SetText("StepSuccessCodes", "0, 3010");
        app.ScrollTo("StepSuccessCodes");
        app.Screenshot("28-install-app-command-step");
        Assert.True(AppSession.WaitUntil(() => app.GetValue("ScriptPreview").Contains("Start-PackageServices", StringComparison.Ordinal)));

        app.Select("ScriptDetect");
        Assert.True(AppSession.WaitUntil(() => app.GetValue("ScriptPreview").Contains("Intune custom detection script", StringComparison.Ordinal)));
        app.Screenshot("22-install-app-detect-preview");
    }

    [Fact]
    public async Task InstallApp_OpensSavedDefinitionFromCommandLine()
    {
        var definition = new PackagePilot.Core.Installation.AppInstallDefinition
        {
            Name = "Contoso Viewer",
            Version = "2.0",
            InstallerPath = FakeNsisInstaller(),
            InstallerArguments = "/S /KEY={LicenseKey}",
            LicenseKey = "NOT-SAVED",
            BeforeSteps = [new PackagePilot.Core.Installation.InstallStep { Kind = PackagePilot.Core.Installation.InstallStepKind.StopProcesses, Names = "contoso*" }],
            Detection = new PackagePilot.Core.Installation.AppDetection { DisplayName = "Contoso Viewer*", MinimumVersion = "2.0" },
            Uninstall = new PackagePilot.Core.Installation.AppUninstall { DisplayName = "Contoso Viewer*", Arguments = "/S" },
        };
        var file = Path.Combine(_root, "Contoso Viewer.pkgapp");
        await PackagePilot.Core.Installation.AppProjectSerializer.SaveAsync(file, definition, TestContext.Current.CancellationToken);

        using var app = AppSession.Start(DataDirectory, file);

        Assert.True(AppSession.WaitUntil(() => app.IsVisible("AppNameTextBox") && app.GetValue("AppNameTextBox") == "Contoso Viewer"), "The app definition was not opened.");
        Assert.Equal("Contoso Viewer", app.GetText("AppProjectName"));
        Assert.Equal("/S /KEY={LicenseKey}", app.GetValue("InstallerArgumentsTextBox"));
        Assert.True(AppSession.WaitUntil(() => app.GetText("InstallerDetails").Contains("NSIS", StringComparison.Ordinal)));
        Assert.True(app.IsVisible("NeedsLicenseKey"), "The prompt to enter the licence key again is missing.");
        Assert.Contains("Stop-PackageProcesses -Names @('contoso*')", app.GetValue("ScriptPreview"), StringComparison.Ordinal);
        app.Screenshot("25-install-app-opened");
    }

    [Fact]
    public void InstallApp_Build_ConfirmsThenProducesPackage()
    {
        var tool = RealTool();
        Assert.SkipWhen(tool is null, "Set PACKAGEPILOT_TEST_TOOL to a genuine IntuneWinAppUtil.exe to run the end-to-end UI test.");
        Directory.CreateDirectory(Path.Combine(DataDirectory, "Tools"));
        File.Copy(tool!, Path.Combine(DataDirectory, "Tools", ContentPrepToolInfo.ExecutableName));
        var output = Path.Combine(_root, "output");
        WriteSettings(new { OutputFolder = output });

        using var app = AppSession.Start(DataDirectory);
        ConfigureInstallApp(app, FakeNsisInstaller());
        app.Invoke("BuildAppButton");

        var build = app.FindByName("Build", ControlType.Button, TimeSpan.FromSeconds(10));
        app.Screenshot("23-install-app-confirm");
        ((InvokePattern)build.GetCurrentPattern(InvokePattern.Pattern)).Invoke();

        if (!AppSession.WaitUntil(() => app.IsVisible("AppPackageFileText"), TimeSpan.FromSeconds(90)))
        {
            app.ScrollTo("StatusInfoBar");
            Assert.Fail("The result card did not appear. See " + app.Screenshot("23b-install-app-failed"));
        }

        var packageFile = Path.Combine(output, "Contoso Viewer", "Contoso Viewer.intunewin");
        Assert.True(File.Exists(packageFile));
        Assert.True(File.Exists(Path.Combine(output, "Contoso Viewer", "Scripts", "Detect.ps1")));
        Assert.Contains("Device restart behavior", File.ReadAllText(Path.Combine(output, "Contoso Viewer", "Intune settings.txt")), StringComparison.Ordinal);
        app.ScrollTo("AppPackageFileText");
        app.Screenshot("24-install-app-result");
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

[CollectionDefinition("UI", DisableParallelization = true)]
public sealed class UiTestGroup;
