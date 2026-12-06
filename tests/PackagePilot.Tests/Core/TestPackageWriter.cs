// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using PackagePilot.Core.Extraction;

namespace PackagePilot.Tests.Core;

/// <summary>
/// Builds .intunewin files following Microsoft Graph's documented "ProfileVersion1" scheme, so tests can create
/// valid, tampered and malicious packages without the Microsoft tool.
/// </summary>
internal static class TestPackageWriter
{
    public sealed record Options
    {
        public bool CorruptCiphertext { get; init; }

        public bool WrongDigest { get; init; }

        public string Profile { get; init; } = "ProfileVersion1";

        public string? MetadataOverride { get; init; }
    }

    public static string Write(string path, IReadOnlyDictionary<string, string> entries, Options? options = null)
    {
        options ??= new Options();

        // Plain content: a zip whose entry names use backslashes, as the Content Prep Tool writes them.
        byte[] plain;
        using (var buffer = new MemoryStream())
        {
            using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var (name, content) in entries)
                {
                    var entry = zip.CreateEntry(name);
                    if (!name.EndsWith('/') && !name.EndsWith('\\'))
                    {
                        using var writer = new StreamWriter(entry.Open());
                        writer.Write(content);
                    }
                }
            }

            plain = buffer.ToArray();
        }

        var key = RandomNumberGenerator.GetBytes(32);
        var macKey = RandomNumberGenerator.GetBytes(32);
        var iv = RandomNumberGenerator.GetBytes(16);
        using var aes = Aes.Create();
        aes.Key = key;
        var cipher = aes.EncryptCbc(plain, iv, PaddingMode.PKCS7);
        byte[] macInput = [.. iv, .. cipher];
        var mac = HMACSHA256.HashData(macKey, macInput);
        if (options.CorruptCiphertext)
        {
            cipher[^5] ^= 0xFF;
        }

        var digest = SHA256.HashData(plain);
        if (options.WrongDigest)
        {
            digest[0] ^= 0xFF;
        }

        var metadata = options.MetadataOverride ?? $"""
            <ApplicationInfo xmlns:xsd="http://www.w3.org/2001/XMLSchema" ToolVersion="1.8.7.0">
              <Name>Install.ps1</Name>
              <UnencryptedContentSize>{plain.Length}</UnencryptedContentSize>
              <FileName>IntunePackage.intunewin</FileName>
              <SetupFile>Install.ps1</SetupFile>
              <EncryptionInfo>
                <EncryptionKey>{Convert.ToBase64String(key)}</EncryptionKey>
                <MacKey>{Convert.ToBase64String(macKey)}</MacKey>
                <InitializationVector>{Convert.ToBase64String(iv)}</InitializationVector>
                <Mac>{Convert.ToBase64String(mac)}</Mac>
                <ProfileIdentifier>{options.Profile}</ProfileIdentifier>
                <FileDigest>{Convert.ToBase64String(digest)}</FileDigest>
                <FileDigestAlgorithm>SHA256</FileDigestAlgorithm>
              </EncryptionInfo>
            </ApplicationInfo>
            """;

        using var outer = ZipFile.Open(path, ZipArchiveMode.Create);
        using (var writer = new StreamWriter(outer.CreateEntry(IntunewinExtractor.MetadataEntryName).Open(), Encoding.UTF8))
        {
            writer.Write(metadata);
        }

        using (var stream = outer.CreateEntry(IntunewinExtractor.ContentsEntryName).Open())
        {
            stream.Write(mac);
            stream.Write(iv);
            stream.Write(cipher);
        }

        return path;
    }
}
