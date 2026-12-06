// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using PackagePilot.Core.Diagnostics;

namespace PackagePilot.Core.Tooling;

/// <summary>State of the Microsoft Win32 Content Prep Tool on this computer.</summary>
public sealed record ToolStatus(string Path, bool Exists, string? FileVersion, string? Sha256, SignatureCheckResult? Signature)
{
    /// <summary>The tool exists and carries a valid Microsoft Corporation Authenticode signature.</summary>
    public bool IsReady => Exists && Signature?.IsTrustedMicrosoftSignature == true;

    public bool IsPinnedVersion => string.Equals(Sha256, ContentPrepToolInfo.PinnedSha256, StringComparison.OrdinalIgnoreCase);
}

public sealed class ToolVerificationException(string message) : Exception(message);

public interface IContentPrepToolService
{
    string ToolPath { get; }

    ToolStatus GetStatus();

    /// <summary>Downloads the pinned release from Microsoft's GitHub repository and verifies it.</summary>
    Task<ToolStatus> DownloadAsync(IProgress<double>? progress, CancellationToken cancellationToken);

    /// <summary>Copies a user-supplied copy of the tool into PackagePilot's private tools folder after verifying it.</summary>
    Task<ToolStatus> ImportAsync(string sourcePath, CancellationToken cancellationToken);
}

/// <summary>
/// Manages the Microsoft Win32 Content Prep Tool. Integrity controls:
/// downloads come only from a fixed HTTPS URL pinned to a release tag, must match a pinned SHA-256 hash, and must
/// carry a valid Authenticode signature from Microsoft Corporation. The signature is re-checked before every run.
/// </summary>
public sealed class ContentPrepToolService(
    HttpClient httpClient,
    AppPaths paths,
    IAuthenticodeVerifier verifier,
    ILogger<ContentPrepToolService> logger) : IContentPrepToolService
{
    public string ToolPath => paths.ContentPrepToolPath;

    public ToolStatus GetStatus()
    {
        var path = ToolPath;
        if (!File.Exists(path))
        {
            return new ToolStatus(path, false, null, null, null);
        }

        var signature = verifier.Verify(path);
        string? version = null;
        try
        {
            version = FileVersionInfo.GetVersionInfo(path).FileVersion;
        }
        catch (FileNotFoundException)
        {
            // Raced with deletion; treated as missing below.
        }

        return new ToolStatus(path, File.Exists(path), version, ComputeSha256(path), signature);
    }

    public async Task<ToolStatus> DownloadAsync(IProgress<double>? progress, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(paths.ToolsDirectory);
        var temporary = ToolPath + ".download";
        TryDelete(temporary);

        Log.ToolDownloadStarted(logger, ContentPrepToolInfo.PinnedVersion, ContentPrepToolInfo.DownloadUri);
        try
        {
            using (var response = await httpClient.GetAsync(ContentPrepToolInfo.DownloadUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();

                if (response.RequestMessage?.RequestUri is { } finalUri && finalUri.Scheme != Uri.UriSchemeHttps)
                {
                    throw new ToolVerificationException("The download was redirected to an insecure address.");
                }

                var expected = response.Content.Headers.ContentLength;
                if (expected > ContentPrepToolInfo.MaxDownloadBytes)
                {
                    throw new ToolVerificationException("The download is larger than expected.");
                }

                var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                await using (source.ConfigureAwait(false))
                {
                    var target = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    await using (target.ConfigureAwait(false))
                    {
                        var buffer = new byte[81920];
                        long total = 0;
                        int read;
                        while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                        {
                            total += read;
                            if (total > ContentPrepToolInfo.MaxDownloadBytes)
                            {
                                throw new ToolVerificationException("The download is larger than expected.");
                            }

                            await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                            if (expected is > 0)
                            {
                                progress?.Report((double)total / expected.Value);
                            }
                        }
                    }
                }
            }

            var hash = ComputeSha256(temporary);
            if (!string.Equals(hash, ContentPrepToolInfo.PinnedSha256, StringComparison.OrdinalIgnoreCase))
            {
                Log.ToolHashMismatch(logger, hash);
                throw new ToolVerificationException(
                    "The downloaded file does not match the expected Microsoft release (SHA-256 mismatch). It has been discarded.");
            }

            EnsureMicrosoftSignature(temporary);
            File.Move(temporary, ToolPath, overwrite: true);
            progress?.Report(1);
            Log.ToolInstalled(logger, ToolPath);
            return GetStatus();
        }
        finally
        {
            TryDelete(temporary);
        }
    }

    public async Task<ToolStatus> ImportAsync(string sourcePath, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        if (!File.Exists(sourcePath))
        {
            throw new ToolVerificationException("The selected file does not exist.");
        }

        if (new FileInfo(sourcePath).Length > ContentPrepToolInfo.MaxDownloadBytes)
        {
            throw new ToolVerificationException("The selected file is too large to be the Content Prep Tool.");
        }

        Directory.CreateDirectory(paths.ToolsDirectory);
        var temporary = ToolPath + ".import";
        TryDelete(temporary);
        try
        {
            // Copy first, then verify the copy, so the file that is verified is the file that will run.
            var input = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            await using (input.ConfigureAwait(false))
            {
                var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                await using (output.ConfigureAwait(false))
                {
                    await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
                }
            }

            EnsureMicrosoftSignature(temporary);
            File.Move(temporary, ToolPath, overwrite: true);
            Log.ToolImported(logger, sourcePath);
            return GetStatus();
        }
        finally
        {
            TryDelete(temporary);
        }
    }

    private void EnsureMicrosoftSignature(string path)
    {
        var signature = verifier.Verify(path);
        if (!signature.IsTrustedMicrosoftSignature)
        {
            Log.ToolRejected(logger, signature.Message);
            throw new ToolVerificationException(
                signature.IsValid
                    ? $"The file is signed by '{signature.SignerOrganisation ?? signature.SignerSubject}', not Microsoft Corporation."
                    : $"The file does not have a valid Microsoft signature. {signature.Message}");
        }
    }

    internal static string? ComputeSha256(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return Convert.ToHexString(SHA256.HashData(stream));
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort clean-up of a temporary file.
        }
    }
}
