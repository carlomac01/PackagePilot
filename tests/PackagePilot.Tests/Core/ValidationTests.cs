// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

using PackagePilot.Core.Models;
using PackagePilot.Core.Scripts;
using PackagePilot.Core.Validation;

namespace PackagePilot.Tests.Core;

public sealed class PowerShellLiteralTests
{
    [Theory]
    [InlineData("plain", "'plain'")]
    [InlineData("", "''")]
    [InlineData("it's", "'it''s'")]
    [InlineData("$(Remove-Item C:\\)", "'$(Remove-Item C:\\)'")]
    [InlineData("a\u2018b", "'a\u2018\u2018b'")]
    [InlineData("a\u2019b", "'a\u2019\u2019b'")]
    [InlineData("a\u201Ab", "'a\u201A\u201Ab'")]
    [InlineData("a\u201Bb", "'a\u201B\u201Bb'")]
    public void Quote_EscapesEverySingleQuoteCharacter(string input, string expected) =>
        Assert.Equal(expected, PowerShellLiteral.Quote(input));

    [Theory]
    [InlineData("line\nbreak")]
    [InlineData("tab\there")]
    [InlineData("nul\0")]
    public void Quote_RejectsControlCharacters(string input) =>
        Assert.Throws<ArgumentException>(() => PowerShellLiteral.Quote(input));
}

public sealed class PackageValidatorTests
{
    [Theory]
    [InlineData("Contoso Tools")]
    [InlineData("App-1.2_(x64)+")]
    [InlineData("Résumé Builder")]
    public void ValidateName_AcceptsValidNames(string name) => Assert.Null(PackageValidator.ValidateName(name));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" Leading")]
    [InlineData("Trailing ")]
    [InlineData("Bad/Name")]
    [InlineData("Bad'Name")]
    [InlineData("Bad$Name")]
    [InlineData(".hidden")]
    [InlineData("ends.")]
    [InlineData("CON")]
    [InlineData("nul.txt")]
    public void ValidateName_RejectsInvalidNames(string name) => Assert.NotNull(PackageValidator.ValidateName(name));

    [Fact]
    public void ValidateName_RejectsOverlongNames() =>
        Assert.NotNull(PackageValidator.ValidateName(new string('a', PackageValidator.MaxNameLength + 1)));

    [Theory]
    [InlineData("", true)]
    [InlineData("1.2.3", true)]
    [InlineData("2026.11-beta+7", true)]
    [InlineData("1 2", false)]
    [InlineData("1;2", false)]
    public void ValidateVersion(string version, bool valid) =>
        Assert.Equal(valid, PackageValidator.ValidateVersion(version) is null);

    [Theory]
    [InlineData("")]
    [InlineData("Tools")]
    [InlineData("Tools\\Contoso")]
    [InlineData("Tools/Contoso")]
    [InlineData("\\Tools\\")]
    public void ValidateSubPath_AcceptsRelativeFolders(string subPath) => Assert.Null(PackageValidator.ValidateSubPath(subPath));

    [Theory]
    [InlineData("..\\Escape")]
    [InlineData("Tools\\..\\..\\Windows")]
    [InlineData("C:\\Absolute")]
    [InlineData("Tools\\Bad|Name")]
    [InlineData("Tools\\.")]
    [InlineData("Tools\\Trailing.")]
    [InlineData("AUX")]
    public void ValidateSubPath_RejectsUnsafePaths(string subPath) => Assert.NotNull(PackageValidator.ValidateSubPath(subPath));

    [Theory]
    [InlineData("%ProgramFiles%\\Contoso")]
    [InlineData("%programdata%\\Contoso\\Tools")]
    [InlineData("%PUBLIC%\\Desktop")]
    [InlineData("%ProgramFiles(x86)%\\Contoso")]
    [InlineData("C:\\Tools\\Contoso")]
    [InlineData("D:/Data/Contoso/")]
    public void ValidateFixedPath_AcceptsDevicePaths(string path) => Assert.Null(PackageValidator.ValidateFixedPath(path));

    [Theory]
    [InlineData("")]
    [InlineData("Contoso")]
    [InlineData("\\\\server\\share\\Contoso")]
    [InlineData("%USERPROFILE%\\Desktop")]
    [InlineData("%SystemRoot%\\System32")]
    [InlineData("%ProgramFiles%")]
    [InlineData("%ProgramFiles%Contoso")]
    [InlineData("%ProgramFiles%\\%TEMP%")]
    [InlineData("%ProgramFiles\\Contoso")]
    [InlineData("C:")]
    [InlineData("C:\\")]
    [InlineData("C:Contoso")]
    [InlineData("C:\\Windows\\System32")]
    [InlineData("C:\\Tools\\..\\Windows")]
    [InlineData("C:\\Tools\\a*b")]
    public void ValidateFixedPath_RejectsUnsafePaths(string path) => Assert.NotNull(PackageValidator.ValidateFixedPath(path));

    [Fact]
    public void ValidateDestination_WarnsForNonSystemDrive()
    {
        var issues = PackageValidator.ValidateDestination(new PackageDestination { Kind = DestinationKind.FixedPath, FixedPath = "D:\\Tools" }).ToList();
        var issue = Assert.Single(issues);
        Assert.Equal(ValidationSeverity.Warning, issue.Severity);
    }

    [Fact]
    public void ValidateItems_RequiresAtLeastOneItem()
    {
        var issue = Assert.Single(PackageValidator.ValidateItems([]));
        Assert.Equal(PackageField.Items, issue.Field);
    }

    [Fact]
    public void ValidateItems_RejectsDuplicateNamesAndMissingItems()
    {
        using var temp = new TempDirectory();
        var first = temp.CreateFile("a\\Readme.txt");
        var second = temp.CreateFile("b\\README.TXT");
        var missing = temp.Combine("missing.txt");

        var issues = PackageValidator.ValidateItems([
            ContentItem.FromPath(first),
            ContentItem.FromPath(second),
            new ContentItem(missing, false),
        ]).ToList();

        Assert.Contains(issues, i => i.Message.Contains("unique", StringComparison.Ordinal));
        Assert.Contains(issues, i => i.Message.Contains("no longer exists", StringComparison.Ordinal));
    }

    [Fact]
    public void ValidateItems_RejectsDriveRoot()
    {
        var issues = PackageValidator.ValidateItems([new ContentItem("C:\\", true)]).ToList();
        Assert.Contains(issues, i => i.Message.Contains("drive root", StringComparison.Ordinal));
    }

    [Fact]
    public void ValidateOutputFolder_RejectsFolderInsideSelectedContent()
    {
        using var temp = new TempDirectory();
        var content = temp.CreateDirectory("content");
        var items = new[] { ContentItem.FromPath(content) };

        Assert.NotEmpty(PackageValidator.ValidateOutputFolder(Path.Combine(content, "out"), items));
        Assert.Empty(PackageValidator.ValidateOutputFolder(temp.Combine("out"), items));
        Assert.NotEmpty(PackageValidator.ValidateOutputFolder("relative\\out", items));
        Assert.NotEmpty(PackageValidator.ValidateOutputFolder("\\\\server\\share", items));
    }

    [Fact]
    public void Validate_ReportsEveryFieldForEmptyDefinition()
    {
        var issues = PackageValidator.Validate(new PackageDefinition { Destination = new() { Kind = DestinationKind.FixedPath } }, string.Empty);
        Assert.Contains(issues, i => i.Field == PackageField.Name);
        Assert.Contains(issues, i => i.Field == PackageField.Items);
        Assert.Contains(issues, i => i.Field == PackageField.Destination);
        Assert.Contains(issues, i => i.Field == PackageField.OutputFolder);
        Assert.True(issues.HasErrors());
    }
}
