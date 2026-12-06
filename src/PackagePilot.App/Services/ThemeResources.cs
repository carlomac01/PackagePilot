// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace PackagePilot.App.Services;

/// <summary>
/// Looks up theme brushes for a specific theme from code. <c>Application.Current.Resources[key]</c> returns the brush
/// for the theme the app started in, which is wrong when the user picks another theme in Settings, so elements built in
/// code (for example the document viewer) would get light brushes on a dark page.
/// </summary>
internal static class ThemeResources
{
    public static Brush Brush(string key, ElementTheme theme)
    {
        if (theme != ElementTheme.Default && !IsHighContrast())
        {
            var themeKeys = theme == ElementTheme.Dark ? new[] { "Dark", "Default" } : ["Light"];
            foreach (var themeKey in themeKeys)
            {
                if (Find(Application.Current.Resources, key, themeKey, 0) is Brush brush)
                {
                    return brush;
                }
            }
        }

        return (Brush)Application.Current.Resources[key];
    }

    private static object? Find(ResourceDictionary dictionary, string key, string themeKey, int depth)
    {
        if (depth > 10)
        {
            return null;
        }

        if (dictionary.ThemeDictionaries.TryGetValue(themeKey, out var themed) && themed is ResourceDictionary themeDictionary
            && themeDictionary.TryGetValue(key, out var value))
        {
            return value;
        }

        // Later merged dictionaries take precedence, as in XAML lookup.
        for (var i = dictionary.MergedDictionaries.Count - 1; i >= 0; i--)
        {
            var found = Find(dictionary.MergedDictionaries[i], key, themeKey, depth + 1);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    private static bool IsHighContrast()
    {
        try
        {
            return new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast;
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            return false;
        }
    }
}
