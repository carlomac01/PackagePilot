// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace PackagePilot.Core.Tooling;

/// <summary>Result of checking an executable's Authenticode signature.</summary>
public sealed record SignatureCheckResult(bool IsValid, string? SignerSubject, string? SignerOrganisation, string Message)
{
    public const string MicrosoftOrganisation = "Microsoft Corporation";

    /// <summary>True when the signature chains to a trusted root and the signer is Microsoft Corporation.</summary>
    public bool IsTrustedMicrosoftSignature =>
        IsValid && string.Equals(SignerOrganisation, MicrosoftOrganisation, StringComparison.Ordinal);
}

public interface IAuthenticodeVerifier
{
    SignatureCheckResult Verify(string filePath);
}

/// <summary>Verifies Authenticode signatures using the Windows WinVerifyTrust API.</summary>
public sealed class AuthenticodeVerifier : IAuthenticodeVerifier
{
    public SignatureCheckResult Verify(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        if (!File.Exists(filePath))
        {
            return new SignatureCheckResult(false, null, null, "The file does not exist.");
        }

        var status = NativeMethods.VerifyEmbeddedSignature(filePath);
        if (status != 0)
        {
            var reason = status switch
            {
                NativeMethods.TrustENoSignature => "The file is not signed.",
                NativeMethods.TrustEBadDigest => "The file has been modified since it was signed.",
                NativeMethods.CertEUntrustedRoot => "The signing certificate is not trusted.",
                NativeMethods.CertEExpired => "The signing certificate has expired.",
                NativeMethods.CertERevoked => "The signing certificate has been revoked.",
                _ => $"The signature could not be verified (0x{status:X8}).",
            };
            return new SignatureCheckResult(false, null, null, reason);
        }

        try
        {
#pragma warning disable SYSLIB0057 // No replacement API exists for reading the Authenticode signer certificate.
            using var signer = X509Certificate.CreateFromSignedFile(filePath);
#pragma warning restore SYSLIB0057
            var organisation = GetRdnValue(signer.Subject, "O");
            return new SignatureCheckResult(true, signer.Subject, organisation, $"Signed by {organisation ?? signer.Subject}.");
        }
        catch (CryptographicException ex)
        {
            return new SignatureCheckResult(false, null, null, $"The signer certificate could not be read: {ex.Message}");
        }
    }

    internal static string? GetRdnValue(string distinguishedName, string attribute)
    {
        var name = new X500DistinguishedName(distinguishedName);
        foreach (var rdn in name.EnumerateRelativeDistinguishedNames())
        {
            if (rdn.HasMultipleElements)
            {
                continue;
            }

            var oid = rdn.GetSingleElementType();
            var friendly = oid.FriendlyName ?? oid.Value;
            if (string.Equals(friendly, attribute, StringComparison.OrdinalIgnoreCase)
                || (attribute == "O" && oid.Value == "2.5.4.10"))
            {
                return rdn.GetSingleElementValue();
            }
        }

        return null;
    }

    private static class NativeMethods
    {
        public const int TrustENoSignature = unchecked((int)0x800B0100);
        public const int TrustEBadDigest = unchecked((int)0x80096010);
        public const int CertEUntrustedRoot = unchecked((int)0x800B0109);
        public const int CertEExpired = unchecked((int)0x800B0101);
        public const int CertERevoked = unchecked((int)0x800B010C);

        private const uint WtdUiNone = 2;
        private const uint WtdRevokeNone = 0;
        private const uint WtdChoiceFile = 1;
        private const uint WtdStateActionVerify = 1;
        private const uint WtdStateActionClose = 2;
        private const uint WtdSaferFlag = 0x100;

        private static readonly Guid GenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WinTrustFileInfo
        {
            public uint CbStruct;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string FilePath;
            public IntPtr File;
            public IntPtr KnownSubject;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WinTrustData
        {
            public uint CbStruct;
            public IntPtr PolicyCallbackData;
            public IntPtr SipClientData;
            public uint UiChoice;
            public uint RevocationChecks;
            public uint UnionChoice;
            public IntPtr FileInfo;
            public uint StateAction;
            public IntPtr StateData;
            public IntPtr UrlReference;
            public uint ProvFlags;
            public uint UiContext;
            public IntPtr SignatureSettings;
        }

#pragma warning disable SYSLIB1054 // DllImport is used because the structs contain marshalled strings.
        [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = false, CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int WinVerifyTrust(IntPtr hwnd, [MarshalAs(UnmanagedType.LPStruct)] Guid actionId, IntPtr data);
#pragma warning restore SYSLIB1054

        public static int VerifyEmbeddedSignature(string filePath)
        {
            var fileInfo = new WinTrustFileInfo
            {
                CbStruct = (uint)Marshal.SizeOf<WinTrustFileInfo>(),
                FilePath = filePath,
            };

            var fileInfoPtr = Marshal.AllocHGlobal(Marshal.SizeOf<WinTrustFileInfo>());
            var dataPtr = Marshal.AllocHGlobal(Marshal.SizeOf<WinTrustData>());
            try
            {
                Marshal.StructureToPtr(fileInfo, fileInfoPtr, false);
                var data = new WinTrustData
                {
                    CbStruct = (uint)Marshal.SizeOf<WinTrustData>(),
                    UiChoice = WtdUiNone,
                    RevocationChecks = WtdRevokeNone,
                    UnionChoice = WtdChoiceFile,
                    FileInfo = fileInfoPtr,
                    StateAction = WtdStateActionVerify,
                    ProvFlags = WtdSaferFlag,
                };
                Marshal.StructureToPtr(data, dataPtr, false);

                var result = WinVerifyTrust(IntPtr.Zero, GenericVerifyV2, dataPtr);

                // Release the state data allocated by the verify call.
                data = Marshal.PtrToStructure<WinTrustData>(dataPtr);
                data.StateAction = WtdStateActionClose;
                Marshal.StructureToPtr(data, dataPtr, true);
                _ = WinVerifyTrust(IntPtr.Zero, GenericVerifyV2, dataPtr);
                return result;
            }
            finally
            {
                Marshal.DestroyStructure<WinTrustFileInfo>(fileInfoPtr);
                Marshal.FreeHGlobal(fileInfoPtr);
                Marshal.FreeHGlobal(dataPtr);
            }
        }
    }
}
