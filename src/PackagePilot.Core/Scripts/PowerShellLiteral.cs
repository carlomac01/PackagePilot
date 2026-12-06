// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

using System.Text;

namespace PackagePilot.Core.Scripts;

/// <summary>
/// Produces PowerShell single-quoted string literals. Single-quoted strings are not subject to variable expansion
/// or sub-expression evaluation, so the only character that needs escaping is the quote itself. PowerShell
/// recognises four typographic quote characters as single quotes in addition to the ASCII apostrophe, so every one
/// of them must be doubled, otherwise a crafted file name could terminate the literal and inject script.
/// </summary>
public static class PowerShellLiteral
{
    private static readonly char[] SingleQuoteChars = [(char)0x0027, (char)0x2018, (char)0x2019, (char)0x201A, (char)0x201B];

    public static string Quote(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        foreach (var c in value)
        {
            if (char.IsControl(c))
            {
                throw new ArgumentException("Values containing control characters cannot be written to a script.", nameof(value));
            }
        }

        var builder = new StringBuilder(value.Length + 8);
        builder.Append('\'');
        foreach (var c in value)
        {
            builder.Append(c);
            if (Array.IndexOf(SingleQuoteChars, c) >= 0)
            {
                builder.Append(c);
            }
        }

        builder.Append('\'');
        return builder.ToString();
    }
}
