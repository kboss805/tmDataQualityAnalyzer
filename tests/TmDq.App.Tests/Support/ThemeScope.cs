using System;
using Avalonia;
using Avalonia.Styling;

namespace TmDq.App.Tests;

/// <summary>The app's theme, put back as it was when the scope ends: a test that switches the theme leaves the shared
/// headless app as it found it, whatever it asserts. <c>using var theme = ThemeScope.Apply(dark);</c>.</summary>
internal sealed class ThemeScope : IDisposable
{
    private readonly ThemeVariant? _before = Application.Current!.RequestedThemeVariant;

    private ThemeScope()
    {
    }

    /// <summary>Remembers the theme; the test switches it itself (both themes in turn, say).</summary>
    public static ThemeScope Keep() => new();

    /// <summary>Remembers the theme, then switches the app to the dark or the light one as the app does.</summary>
    public static ThemeScope Apply(bool dark)
    {
        var scope = new ThemeScope();
        ((App)Application.Current!).ApplyTheme(dark);
        return scope;
    }

    public void Dispose() => Application.Current!.RequestedThemeVariant = _before;
}
