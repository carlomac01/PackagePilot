// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

// Writes "Contoso MSI Test", a minimal Windows Installer package for testing PackagePilot's MSI support: it creates
// an empty folder under Program Files and one registry value, and registers in Installed apps. It contains no files,
// so it needs no cabinet. Built with the .NET Framework compiler that ships with Windows; C# 5 only.
// Usage: MakeTestMsi <output.msi> <version> <product code> <upgrade code>

using System;
using System.Runtime.InteropServices;

internal static class Program
{
    [DllImport("msi.dll", CharSet = CharSet.Unicode)] private static extern uint MsiOpenDatabase(string path, IntPtr persist, out IntPtr handle);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)] private static extern uint MsiDatabaseOpenView(IntPtr database, string query, out IntPtr view);
    [DllImport("msi.dll")] private static extern uint MsiViewExecute(IntPtr view, IntPtr record);
    [DllImport("msi.dll")] private static extern uint MsiDatabaseCommit(IntPtr database);
    [DllImport("msi.dll")] private static extern uint MsiCloseHandle(IntPtr handle);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)] private static extern uint MsiGetSummaryInformation(IntPtr database, string path, uint updateCount, out IntPtr summary);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)] private static extern uint MsiSummaryInfoSetProperty(IntPtr summary, uint property, uint dataType, int value, IntPtr fileTime, string text);
    [DllImport("msi.dll")] private static extern uint MsiSummaryInfoPersist(IntPtr summary);

    private const uint VT_I2 = 2, VT_I4 = 3, VT_LPSTR = 30;
    private static IntPtr db;

    private static int Main(string[] args)
    {
        if (args.Length != 4) { Console.Error.WriteLine("Usage: MakeTestMsi <output.msi> <version> <product code> <upgrade code>"); return 2; }
        string path = args[0], version = args[1], productCode = args[2].ToUpperInvariant(), upgradeCode = args[3].ToUpperInvariant();

        Check(MsiOpenDatabase(path, new IntPtr(3), out db), "create database"); // MSIDBOPEN_CREATE
        Sql("CREATE TABLE `Property` (`Property` CHAR(72) NOT NULL, `Value` LONGCHAR NOT NULL LOCALIZABLE PRIMARY KEY `Property`)");
        Sql("CREATE TABLE `Directory` (`Directory` CHAR(72) NOT NULL, `Directory_Parent` CHAR(72), `DefaultDir` CHAR(255) NOT NULL LOCALIZABLE PRIMARY KEY `Directory`)");
        Sql("CREATE TABLE `Component` (`Component` CHAR(72) NOT NULL, `ComponentId` CHAR(38), `Directory_` CHAR(72) NOT NULL, `Attributes` SHORT NOT NULL, `Condition` CHAR(255), `KeyPath` CHAR(72) PRIMARY KEY `Component`)");
        Sql("CREATE TABLE `Feature` (`Feature` CHAR(38) NOT NULL, `Feature_Parent` CHAR(38), `Title` CHAR(64) LOCALIZABLE, `Description` CHAR(255) LOCALIZABLE, `Display` SHORT, `Level` SHORT NOT NULL, `Directory_` CHAR(72), `Attributes` SHORT NOT NULL PRIMARY KEY `Feature`)");
        Sql("CREATE TABLE `FeatureComponents` (`Feature_` CHAR(38) NOT NULL, `Component_` CHAR(72) NOT NULL PRIMARY KEY `Feature_`, `Component_`)");
        Sql("CREATE TABLE `Registry` (`Registry` CHAR(72) NOT NULL, `Root` SHORT NOT NULL, `Key` CHAR(255) NOT NULL LOCALIZABLE, `Name` CHAR(255) LOCALIZABLE, `Value` LONGCHAR LOCALIZABLE, `Component_` CHAR(72) NOT NULL PRIMARY KEY `Registry`)");
        Sql("CREATE TABLE `CreateFolder` (`Directory_` CHAR(72) NOT NULL, `Component_` CHAR(72) NOT NULL PRIMARY KEY `Directory_`, `Component_`)");
        Sql("CREATE TABLE `Media` (`DiskId` SHORT NOT NULL, `LastSequence` LONG NOT NULL, `DiskPrompt` CHAR(64) LOCALIZABLE, `Cabinet` CHAR(255), `VolumeLabel` CHAR(32), `Source` CHAR(72) PRIMARY KEY `DiskId`)");
        Sql("CREATE TABLE `InstallExecuteSequence` (`Action` CHAR(72) NOT NULL, `Condition` CHAR(255), `Sequence` SHORT PRIMARY KEY `Action`)");

        var props = new[] {
            "ProductCode", productCode, "UpgradeCode", upgradeCode, "ProductName", "Contoso MSI Test",
            "ProductVersion", version, "Manufacturer", "Contoso Ltd", "ProductLanguage", "1033",
            "ALLUSERS", "1", "ARPNOMODIFY", "1", "ARPNOREPAIR", "1" };
        for (var i = 0; i < props.Length; i += 2) { Sql("INSERT INTO `Property` (`Property`, `Value`) VALUES ('" + props[i] + "', '" + props[i + 1] + "')"); }

        Sql("INSERT INTO `Directory` (`Directory`, `DefaultDir`) VALUES ('TARGETDIR', 'SourceDir')");
        Sql("INSERT INTO `Directory` (`Directory`, `Directory_Parent`, `DefaultDir`) VALUES ('ProgramFiles64Folder', 'TARGETDIR', '.')");
        Sql("INSERT INTO `Directory` (`Directory`, `Directory_Parent`, `DefaultDir`) VALUES ('INSTALLDIR', 'ProgramFiles64Folder', 'CONTOS~1|Contoso MSI Test')");
        // 4 = the key path is a registry value, 256 = 64-bit component.
        Sql("INSERT INTO `Component` (`Component`, `ComponentId`, `Directory_`, `Attributes`, `KeyPath`) VALUES ('Main', '{7D1C5B2E-4F7A-4C2B-9E61-3A8D5F0C9B11}', 'INSTALLDIR', 260, 'Version')");
        Sql("INSERT INTO `Feature` (`Feature`, `Title`, `Display`, `Level`, `Directory_`, `Attributes`) VALUES ('Main', 'Contoso MSI Test', 1, 1, 'INSTALLDIR', 0)");
        Sql("INSERT INTO `FeatureComponents` (`Feature_`, `Component_`) VALUES ('Main', 'Main')");
        // Root -1: HKLM for a per-machine install (as Intune runs it), HKCU for a per-user test install.
        Sql("INSERT INTO `Registry` (`Registry`, `Root`, `Key`, `Name`, `Value`, `Component_`) VALUES ('Version', -1, 'Software\\Contoso\\MsiTest', 'Version', '" + version + "', 'Main')");
        Sql("INSERT INTO `Media` (`DiskId`, `LastSequence`) VALUES (1, 0)");
        Sql("INSERT INTO `CreateFolder` (`Directory_`, `Component_`) VALUES ('INSTALLDIR', 'Main')");

        var actions = new[] {
            "CostInitialize", "800", "FileCost", "900", "CostFinalize", "1000", "InstallValidate", "1400",
            "InstallInitialize", "1500", "ProcessComponents", "1600", "UnpublishFeatures", "1800",
            "RemoveRegistryValues", "2600", "RemoveFolders", "3600", "CreateFolders", "3700",
            "WriteRegistryValues", "5000", "RegisterProduct", "6100", "PublishFeatures", "6300",
            "PublishProduct", "6400", "InstallFinalize", "6600" };
        for (var i = 0; i < actions.Length; i += 2) { Sql("INSERT INTO `InstallExecuteSequence` (`Action`, `Sequence`) VALUES ('" + actions[i] + "', " + actions[i + 1] + ")"); }

        IntPtr summary;
        Check(MsiGetSummaryInformation(db, null, 20, out summary), "summary information");
        Check(MsiSummaryInfoSetProperty(summary, 1, VT_I2, 1252, IntPtr.Zero, null), "codepage");
        Check(MsiSummaryInfoSetProperty(summary, 2, VT_LPSTR, 0, IntPtr.Zero, "Installation Database"), "title");
        Check(MsiSummaryInfoSetProperty(summary, 3, VT_LPSTR, 0, IntPtr.Zero, "Contoso MSI Test"), "subject");
        Check(MsiSummaryInfoSetProperty(summary, 4, VT_LPSTR, 0, IntPtr.Zero, "Contoso Ltd"), "author");
        Check(MsiSummaryInfoSetProperty(summary, 7, VT_LPSTR, 0, IntPtr.Zero, "x64;1033"), "template");
        Check(MsiSummaryInfoSetProperty(summary, 9, VT_LPSTR, 0, IntPtr.Zero, Guid.NewGuid().ToString("B").ToUpperInvariant()), "package code");
        Check(MsiSummaryInfoSetProperty(summary, 14, VT_I4, 200, IntPtr.Zero, null), "schema");
        Check(MsiSummaryInfoSetProperty(summary, 15, VT_I4, 2, IntPtr.Zero, null), "word count");
        Check(MsiSummaryInfoPersist(summary), "persist summary");
        MsiCloseHandle(summary);

        Check(MsiDatabaseCommit(db), "commit");
        MsiCloseHandle(db);
        Console.WriteLine("Wrote " + path);
        return 0;
    }

    private static void Sql(string query)
    {
        IntPtr view;
        Check(MsiDatabaseOpenView(db, query, out view), query);
        Check(MsiViewExecute(view, IntPtr.Zero), query);
        MsiCloseHandle(view);
    }

    private static void Check(uint result, string what)
    {
        if (result != 0) { throw new InvalidOperationException("MSI error " + result + ": " + what); }
    }
}
