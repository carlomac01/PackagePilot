// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Extensions.Logging;
using PackagePilot.Core.Diagnostics;
using PackagePilot.Core.Validation;

namespace PackagePilot.Core.Extraction;

/// <summary>What a .intunewin file says about itself (from IntuneWinPackage/Metadata/Detection.xml).</summary>
public sealed record IntunewinPackageInfo(
    string PackagePath,
    string Name,
    string SetupFile,
    long UnencryptedContentSize,
    long EncryptedContentSize,
    string? ToolVersion,
    string? MsiProductCode,
    string? MsiProductVersion,
    string? MsiPublisher);

public sealed record ExtractionRequest(string PackagePath, string DestinationRoot, bool CreateSubfolder, bool OverwriteExisting);

public sealed record ExtractionProgress(string Message, double Fraction);

public sealed record ExtractionResult(string DestinationFolder, IntunewinPackageInfo Package, int FileCount, long TotalBytes, TimeSpan Duration);

/// <summary>The file is not a valid or trustworthy .intunewin package. The message is safe to show to users.</summary>
public sealed class IntunewinFormatException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>The destination already contains files and overwriting was not allowed.</summary>
public sealed class ExtractionDestinationNotEmptyException(string folder)
    : Exception($"'{folder}' already contains files.")
{
    public string Folder { get; } = folder;
}

public interface IIntunewinExtractor
{
    IntunewinPackageInfo ReadInfo(string packagePath);

    string GetDestinationFolder(ExtractionRequest request);

    Task<ExtractionResult> ExtractAsync(ExtractionRequest request, IProgress<ExtractionProgress>? progress, CancellationToken cancellationToken);
}

/// <summary>
/// Opens .intunewin packages and extracts their original content.
/// <para>
/// Format (Microsoft Graph <c>fileEncryptionInfo</c>, profile "ProfileVersion1", verified against output of the
/// Microsoft Win32 Content Prep Tool): the outer file is a zip holding
/// <c>IntuneWinPackage/Metadata/Detection.xml</c> and <c>IntuneWinPackage/Contents/IntunePackage.intunewin</c>.
/// The contents file is <c>[HMAC-SHA256 (32 bytes)][IV (16 bytes)][AES-256-CBC ciphertext]</c>; the MAC covers IV and
/// ciphertext; the plaintext is a zip whose SHA-256 is the documented file digest.
/// </para>
/// <para>
/// Every package is treated as untrusted: the MAC is checked (constant time) before decrypting, the digest after;
/// XML is parsed without DTDs; archive paths are validated so nothing is written outside the destination; sizes and
/// entry counts are capped; and output is staged so a failed extraction leaves no partial folder behind.
/// </para>
/// </summary>
public sealed class IntunewinExtractor(AppPaths paths, TimeProvider timeProvider, ILogger<IntunewinExtractor> logger) : IIntunewinExtractor
{
    public const string MetadataEntryName = "IntuneWinPackage/Metadata/Detection.xml";
    public const string ContentsEntryName = "IntuneWinPackage/Contents/IntunePackage.intunewin";
    public const string SupportedProfile = "ProfileVersion1";
    public const int MaxEntries = 200_000;
    private const long MaxMetadataBytes = 1024 * 1024;
    private const int MacLength = 32;
    private const int IvLength = 16;
    private const int BufferSize = 1024 * 256;

    private sealed record EncryptionInfo(byte[] Key, byte[] MacKey, byte[] Iv, byte[] Mac, byte[] FileDigest);

    public IntunewinPackageInfo ReadInfo(string packagePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packagePath);
        using var archive = OpenPackage(packagePath);
        return ReadMetadata(archive, packagePath).Info;
    }

    public string GetDestinationFolder(ExtractionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var root = RequireFullPath(request.DestinationRoot);
        return request.CreateSubfolder ? Path.Combine(root, SubfolderName(request.PackagePath)) : root;
    }

    public async Task<ExtractionResult> ExtractAsync(ExtractionRequest request, IProgress<ExtractionProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var started = timeProvider.GetTimestamp();
        var destination = GetDestinationFolder(request);
        if (!request.OverwriteExisting && Directory.Exists(destination) && Directory.EnumerateFileSystemEntries(destination).Any())
        {
            throw new ExtractionDestinationNotEmptyException(destination);
        }

        var workDirectory = Path.Combine(paths.WorkDirectory, "extract-" + Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(workDirectory);
        var decryptedZip = Path.Combine(workDirectory, "content.zip");
        string? staging = null;
        Log.ExtractionStarted(logger, request.PackagePath, destination);

        try
        {
            IntunewinPackageInfo info;
            using (var archive = OpenPackage(request.PackagePath))
            {
                var (packageInfo, encryption) = ReadMetadata(archive, request.PackagePath);
                info = packageInfo;
                var contents = archive.GetEntry(ContentsEntryName)!;

                // 1. Integrity: verify the MAC before decrypting anything.
                progress?.Report(new("Verifying package integrity…", 0));
                await VerifyMacAsync(contents, encryption, f => progress?.Report(new("Verifying package integrity…", f * 0.35)), cancellationToken).ConfigureAwait(false);

                // 2. Decrypt to a private work file and verify the content digest.
                progress?.Report(new("Decrypting content…", 0.35));
                await DecryptAsync(contents, encryption, info.UnencryptedContentSize, decryptedZip,
                    f => progress?.Report(new("Decrypting content…", 0.35 + (f * 0.3))), cancellationToken).ConfigureAwait(false);
            }

            // 3. Extract safely. A new destination is staged next to it and renamed into place at the end.
            progress?.Report(new("Extracting files…", 0.65));
            string target;
            if (Directory.Exists(destination))
            {
                target = destination;
            }
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                staging = destination + ".partial-" + Guid.NewGuid().ToString("N")[..8];
                target = staging;
            }

            var (files, bytes) = await ExtractContentAsync(decryptedZip, target,
                f => progress?.Report(new("Extracting files…", 0.65 + (f * 0.35))), cancellationToken).ConfigureAwait(false);

            if (staging is not null)
            {
                Directory.Move(staging, destination);
                staging = null;
            }

            progress?.Report(new("Done", 1));
            var elapsed = timeProvider.GetElapsedTime(started);
            Log.ExtractionCompleted(logger, destination, files, elapsed);
            return new ExtractionResult(destination, info, files, bytes, elapsed);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.ExtractionFailed(logger, ex, request.PackagePath);
            throw new IntunewinFormatException($"Files could not be read or written: {ex.Message}", ex);
        }
        finally
        {
            TryDeleteDirectory(staging);
            TryDeleteDirectory(workDirectory);
        }
    }

    private static ZipArchive OpenPackage(string packagePath)
    {
        if (!File.Exists(packagePath))
        {
            throw new IntunewinFormatException("The selected file does not exist.");
        }

        try
        {
            return ZipFile.OpenRead(packagePath);
        }
        catch (InvalidDataException ex)
        {
            throw new IntunewinFormatException("This file is not a .intunewin package.", ex);
        }
    }

    private static (IntunewinPackageInfo Info, EncryptionInfo Encryption) ReadMetadata(ZipArchive archive, string packagePath)
    {
        var metadataEntry = archive.GetEntry(MetadataEntryName);
        var contentsEntry = archive.GetEntry(ContentsEntryName);
        if (metadataEntry is null || contentsEntry is null)
        {
            throw new IntunewinFormatException("This file is not a .intunewin package (package metadata or content is missing).");
        }

        if (metadataEntry.Length > MaxMetadataBytes)
        {
            throw new IntunewinFormatException("The package metadata is unexpectedly large.");
        }

        XDocument document;
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = MaxMetadataBytes,
                IgnoreComments = true,
            };
            using var stream = metadataEntry.Open();
            using var reader = XmlReader.Create(stream, settings);
            document = XDocument.Load(reader);
        }
        catch (XmlException ex)
        {
            throw new IntunewinFormatException("The package metadata is not valid.", ex);
        }

        var root = document.Root;
        if (root is null || root.Name.LocalName != "ApplicationInfo")
        {
            throw new IntunewinFormatException("The package metadata is not in the expected format.");
        }

        string? Value(XElement? parent, string name) =>
            parent?.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim();

        var encryptionElement = root.Elements().FirstOrDefault(e => e.Name.LocalName == "EncryptionInfo")
            ?? throw new IntunewinFormatException("The package has no encryption information.");

        var profile = Value(encryptionElement, "ProfileIdentifier");
        if (!string.Equals(profile, SupportedProfile, StringComparison.Ordinal))
        {
            throw new IntunewinFormatException($"Unsupported package encryption profile '{profile}'.");
        }

        if (!string.Equals(Value(encryptionElement, "FileDigestAlgorithm"), "SHA256", StringComparison.OrdinalIgnoreCase))
        {
            throw new IntunewinFormatException("Unsupported package digest algorithm.");
        }

        byte[] Bytes(string name, int expectedLength)
        {
            try
            {
                var bytes = Convert.FromBase64String(Value(encryptionElement, name) ?? string.Empty);
                return bytes.Length == expectedLength
                    ? bytes
                    : throw new IntunewinFormatException($"The package encryption value '{name}' has the wrong length.");
            }
            catch (FormatException ex)
            {
                throw new IntunewinFormatException($"The package encryption value '{name}' is not valid.", ex);
            }
        }

        var encryption = new EncryptionInfo(
            Bytes("EncryptionKey", 32),
            Bytes("MacKey", 32),
            Bytes("InitializationVector", IvLength),
            Bytes("Mac", MacLength),
            Bytes("FileDigest", 32));

        _ = long.TryParse(Value(root, "UnencryptedContentSize"), NumberStyles.None, CultureInfo.InvariantCulture, out var unencryptedSize);
        var msi = root.Elements().FirstOrDefault(e => e.Name.LocalName == "MsiInfo");
        var info = new IntunewinPackageInfo(
            Path.GetFullPath(packagePath),
            Value(root, "Name") ?? string.Empty,
            Value(root, "SetupFile") ?? string.Empty,
            unencryptedSize,
            contentsEntry.Length,
            root.Attribute("ToolVersion")?.Value,
            Value(msi, "MsiProductCode"),
            Value(msi, "MsiProductVersion"),
            Value(msi, "MsiPublisher"));

        return (info, encryption);
    }

    private static async Task VerifyMacAsync(ZipArchiveEntry contents, EncryptionInfo encryption, Action<double> report, CancellationToken cancellationToken)
    {
        if (contents.Length < MacLength + IvLength + 16)
        {
            throw new IntunewinFormatException("The package content is truncated.");
        }

        var stream = contents.Open();
        await using (stream.ConfigureAwait(false))
        {
            var header = new byte[MacLength + IvLength];
            await stream.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
            var storedMac = header.AsSpan(0, MacLength);
            var storedIv = header.AsSpan(MacLength, IvLength);

            if (!CryptographicOperations.FixedTimeEquals(storedMac, encryption.Mac)
                || !CryptographicOperations.FixedTimeEquals(storedIv, encryption.Iv))
            {
                throw new IntunewinFormatException("The package failed its integrity check: its content does not match its metadata.");
            }

            using var hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, encryption.MacKey);
            hmac.AppendData(storedIv);
            var buffer = new byte[BufferSize];
            long done = header.Length;
            int read;
            while ((read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                hmac.AppendData(buffer, 0, read);
                done += read;
                report((double)done / contents.Length);
            }

            if (!CryptographicOperations.FixedTimeEquals(hmac.GetHashAndReset(), encryption.Mac))
            {
                throw new IntunewinFormatException("The package failed its integrity check: it is damaged or has been modified.");
            }
        }
    }

    private static async Task DecryptAsync(
        ZipArchiveEntry contents,
        EncryptionInfo encryption,
        long expectedSize,
        string outputPath,
        Action<double> report,
        CancellationToken cancellationToken)
    {
        using var aes = Aes.Create();
        aes.Key = encryption.Key;
        aes.IV = encryption.Iv;
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long written = 0;

        try
        {
            var source = contents.Open();
            await using (source.ConfigureAwait(false))
            {
                var skip = new byte[MacLength + IvLength];
                await source.ReadExactlyAsync(skip, cancellationToken).ConfigureAwait(false);
                using var decryptor = aes.CreateDecryptor();
                var crypto = new CryptoStream(source, decryptor, CryptoStreamMode.Read, leaveOpen: true);
                await using (crypto.ConfigureAwait(false))
                {
                    var output = new FileStream(outputPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize, FileOptions.Asynchronous);
                    await using (output.ConfigureAwait(false))
                    {
                        var buffer = new byte[BufferSize];
                        int read;
                        while ((read = await crypto.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                        {
                            written += read;
                            if (expectedSize > 0 && written > expectedSize)
                            {
                                throw new IntunewinFormatException("The package content is larger than its metadata declares.");
                            }

                            digest.AppendData(buffer, 0, read);
                            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                            report(expectedSize > 0 ? (double)written / expectedSize : 0);
                        }
                    }
                }
            }
        }
        catch (CryptographicException ex)
        {
            throw new IntunewinFormatException("The package content could not be decrypted.", ex);
        }

        if (!CryptographicOperations.FixedTimeEquals(digest.GetHashAndReset(), encryption.FileDigest))
        {
            throw new IntunewinFormatException("The decrypted content does not match the package's digest.");
        }
    }

    private static async Task<(int Files, long Bytes)> ExtractContentAsync(string zipPath, string target, Action<double> report, CancellationToken cancellationToken)
    {
        ZipArchive archive;
        try
        {
            archive = ZipFile.OpenRead(zipPath);
        }
        catch (InvalidDataException ex)
        {
            throw new IntunewinFormatException("The decrypted content is not a valid archive.", ex);
        }

        using (archive)
        {
            if (archive.Entries.Count > MaxEntries)
            {
                throw new IntunewinFormatException($"The package contains more than {MaxEntries:N0} entries.");
            }

            // Validate every path before writing anything.
            var targetFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target));
            var plan = archive.Entries.Select(e => (Entry: e, Path: SafeEntryPath(targetFull, e.FullName))).ToList();
            var totalBytes = Math.Max(1, plan.Sum(p => p.Entry.Length));

            var free = new DriveInfo(Path.GetPathRoot(targetFull)!).AvailableFreeSpace;
            if (plan.Sum(p => p.Entry.Length) > free)
            {
                throw new IOException("There is not enough free disk space in the destination.");
            }

            int files = 0;
            long written = 0;
            var buffer = new byte[BufferSize];
            foreach (var (entry, path) in plan)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (path is null)
                {
                    continue;
                }

                var isDirectory = entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\');
                EnsureNoReparsePoints(targetFull, isDirectory ? path : Path.GetDirectoryName(path)!);
                if (isDirectory)
                {
                    Directory.CreateDirectory(path);
                    continue;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                if (File.Exists(path))
                {
                    File.SetAttributes(path, FileAttributes.Normal);
                }

                var input = entry.Open();
                await using (input.ConfigureAwait(false))
                {
                    var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, BufferSize, FileOptions.Asynchronous);
                    await using (output.ConfigureAwait(false))
                    {
                        long entryWritten = 0;
                        int read;
                        while ((read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                        {
                            entryWritten += read;
                            if (entryWritten > entry.Length)
                            {
                                throw new IntunewinFormatException($"'{entry.FullName}' is larger than the archive declares.");
                            }

                            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                            written += read;
                            report((double)written / totalBytes);
                        }
                    }
                }

                try
                {
                    File.SetLastWriteTime(path, entry.LastWriteTime.DateTime);
                }
                catch (ArgumentOutOfRangeException)
                {
                    // Some archives carry timestamps Windows cannot represent; keep the extraction time instead.
                }

                files++;
            }

            return (files, written);
        }
    }

    /// <summary>
    /// Maps an archive entry name to a path inside <paramref name="targetFull"/>, or rejects it. Both separators are
    /// accepted (the Content Prep Tool writes backslashes); rooted paths, drive letters, "." and ".." segments and
    /// names Windows cannot represent are refused. Returns null for the archive root itself.
    /// </summary>
    internal static string? SafeEntryPath(string targetFull, string entryName)
    {
        var name = entryName.Replace('\\', '/');
        if (name.StartsWith('/') || name.Contains(':', StringComparison.Ordinal))
        {
            throw new IntunewinFormatException($"The package contains an unsafe path: '{entryName}'.");
        }

        var segments = name.TrimEnd('/').Split('/');
        if (segments.Length == 1 && segments[0].Length == 0)
        {
            return null;
        }

        foreach (var segment in segments)
        {
            if (PackageValidator.ValidateSegment(segment) is not null)
            {
                throw new IntunewinFormatException($"The package contains an unsafe path: '{entryName}'.");
            }
        }

        var full = Path.GetFullPath(Path.Combine(targetFull, Path.Combine(segments)));
        if (!full.StartsWith(targetFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            throw new IntunewinFormatException($"The package contains an unsafe path: '{entryName}'.");
        }

        return full;
    }

    /// <summary>Refuses to write through an existing junction or symbolic link inside the destination.</summary>
    private static void EnsureNoReparsePoints(string targetFull, string directory)
    {
        var current = Path.TrimEndingDirectorySeparator(directory);
        while (current.Length > targetFull.Length)
        {
            if (Directory.Exists(current) && new DirectoryInfo(current).Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                throw new IntunewinFormatException($"'{current}' is a link or junction; extraction was stopped to avoid writing outside the destination.");
            }

            current = Path.GetDirectoryName(current)!;
        }
    }

    /// <summary>A folder name derived from the package file name, safe on Windows.</summary>
    internal static string SubfolderName(string packagePath)
    {
        var name = Path.GetFileNameWithoutExtension(packagePath);
        var cleaned = new string(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) || char.IsControl(c) ? '_' : c).ToArray())
            .Trim().TrimEnd('.');
        return cleaned.Length == 0 || PackageValidator.ValidateSegment(cleaned) is not null ? "Package" : cleaned;
    }

    private static string RequireFullPath(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Path.IsPathFullyQualified(folder) || folder.StartsWith(@"\\", StringComparison.Ordinal))
        {
            throw new IntunewinFormatException("Choose a full destination folder path on this computer.");
        }

        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
    }

    private static void TryDeleteDirectory(string? path)
    {
        if (path is null)
        {
            return;
        }

        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort; stale work folders are removed on the next start-up.
        }
    }
}
