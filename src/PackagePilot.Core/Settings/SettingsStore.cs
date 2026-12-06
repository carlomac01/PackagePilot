// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using PackagePilot.Core.Diagnostics;

namespace PackagePilot.Core.Settings;

public enum AppTheme
{
    System,
    Light,
    Dark,
}

/// <summary>User preferences. Contains no secrets and no personal data beyond local folder paths.</summary>
public sealed record AppSettings
{
    public AppTheme Theme { get; init; } = AppTheme.System;

    public string? OutputFolder { get; init; }

    /// <summary>Version of the Content Prep Tool whose Microsoft licence terms the user acknowledged.</summary>
    public string? AcceptedToolLicenceVersion { get; init; }
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class SettingsJsonContext : JsonSerializerContext;

public interface ISettingsStore
{
    AppSettings Current { get; }

    void Save(AppSettings settings);
}

/// <summary>Stores settings as JSON in %LOCALAPPDATA%\PackagePilot. A corrupt file falls back to defaults.</summary>
public sealed class SettingsStore : ISettingsStore
{
    private const long MaxFileBytes = 64 * 1024;
    private readonly AppPaths _paths;
    private readonly ILogger<SettingsStore> _logger;
    private readonly Lock _gate = new();

    public SettingsStore(AppPaths paths, ILogger<SettingsStore> logger)
    {
        _paths = paths;
        _logger = logger;
        Current = Load();
    }

    public AppSettings Current { get; private set; }

    public void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        lock (_gate)
        {
            Directory.CreateDirectory(_paths.Root);
            var temporary = _paths.SettingsFile + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(settings, SettingsJsonContext.Default.AppSettings));
            File.Move(temporary, _paths.SettingsFile, overwrite: true);
            Current = settings;
        }
    }

    private AppSettings Load()
    {
        try
        {
            var file = new FileInfo(_paths.SettingsFile);
            if (!file.Exists)
            {
                return new AppSettings();
            }

            if (file.Length > MaxFileBytes)
            {
                Log.SettingsTooLarge(_logger);
                return new AppSettings();
            }

            var settings = JsonSerializer.Deserialize(File.ReadAllText(file.FullName), SettingsJsonContext.Default.AppSettings) ?? new AppSettings();
            return Enum.IsDefined(settings.Theme) ? settings : settings with { Theme = AppTheme.System };
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            Log.SettingsUnreadable(_logger, ex);
            return new AppSettings();
        }
    }
}
