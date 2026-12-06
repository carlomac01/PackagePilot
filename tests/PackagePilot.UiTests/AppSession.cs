// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using PackagePilot.Core;

namespace PackagePilot.UiTests;

/// <summary>
/// Starts PackagePilot (DevHost build) with an isolated data folder and exposes UI Automation helpers.
/// </summary>
internal sealed partial class AppSession : IDisposable
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(20);
    private readonly Process _process;

    private AppSession(Process process, AutomationElement window, string dataDirectory)
    {
        _process = process;
        Window = window;
        DataDirectory = dataDirectory;
    }

    public AutomationElement Window { get; }

    public string DataDirectory { get; }

    public static string RepositoryRoot
    {
        get
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Directory.Build.props")))
            {
                directory = directory.Parent;
            }

            return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
        }
    }

    public static string ScreenshotDirectory => Path.Combine(RepositoryRoot, "artifacts", "ui-screenshots");

    /// <summary>The DevHost build of the app, or null when it has not been built.</summary>
    public static string? FindApplication()
    {
        var bin = Path.Combine(RepositoryRoot, "artifacts", "devhost", "PackagePilot.App", "bin");
        return Directory.Exists(bin)
            ? Directory.EnumerateFiles(bin, "PackagePilot.dll", SearchOption.AllDirectories).FirstOrDefault()
            : null;
    }

    public static AppSession Start(string dataDirectory, params string[] arguments)
    {
        var app = FindApplication() ?? throw new InvalidOperationException("Build the DevHost flavour first (build/Start-DevHost.ps1).");
        var appDirectory = Path.GetDirectoryName(app)!;
        var info = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            WorkingDirectory = appDirectory,
        };
        info.ArgumentList.Add("exec");
        info.ArgumentList.Add(app);
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        info.Environment[AppPaths.DataDirectoryVariable] = dataDirectory;
        info.Environment["MICROSOFT_WINDOWSAPPRUNTIME_BASE_DIRECTORY"] = appDirectory + Path.DirectorySeparatorChar;

        var process = Process.Start(info) ?? throw new InvalidOperationException("Could not start the app.");
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(45);
        while (DateTime.UtcNow < deadline)
        {
            if (process.HasExited)
            {
                throw new InvalidOperationException($"The app exited during start-up with code 0x{process.ExitCode:X8}.");
            }

            var window = AutomationElement.RootElement.FindFirst(TreeScope.Children, new AndCondition(
                new PropertyCondition(AutomationElement.ProcessIdProperty, process.Id),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Window)));
            if (window is not null && window.Current.Name == "PackagePilot" && (window.FindFirst(TreeScope.Descendants, ById("BuildButton")) is not null || window.FindFirst(TreeScope.Descendants, ById("BuildAppButton")) is not null))
            {
                // Let the first frame render before tests interact with or capture the window.
                Thread.Sleep(1500);
                return new AppSession(process, window, dataDirectory);
            }

            Thread.Sleep(250);
        }

        process.Kill(true);
        throw new TimeoutException("The main window did not appear.");
    }

    public static PropertyCondition ById(string automationId) => new(AutomationElement.AutomationIdProperty, automationId);

    public AutomationElement Find(string automationId, TimeSpan? timeout = null) =>
        WaitFor(() => Window.FindFirst(TreeScope.Descendants, ById(automationId)), timeout)
        ?? throw new InvalidOperationException($"Element '{automationId}' was not found.");

    public AutomationElement? TryFind(string automationId) => Window.FindFirst(TreeScope.Descendants, ById(automationId));

    public AutomationElement FindByName(string name, ControlType type, TimeSpan? timeout = null) =>
        WaitFor(() => Window.FindFirst(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.NameProperty, name),
            new PropertyCondition(AutomationElement.ControlTypeProperty, type))), timeout)
        ?? throw new InvalidOperationException($"{type.ProgrammaticName} '{name}' was not found.");

    public static T? WaitFor<T>(Func<T?> probe, TimeSpan? timeout = null)
        where T : class
    {
        var deadline = DateTime.UtcNow + (timeout ?? DefaultTimeout);
        while (true)
        {
            var value = probe();
            if (value is not null || DateTime.UtcNow > deadline)
            {
                return value;
            }

            Thread.Sleep(150);
        }
    }

    public static bool WaitUntil(Func<bool> condition, TimeSpan? timeout = null) =>
        WaitFor(() => condition() ? new object() : null, timeout) is not null;

    public void Invoke(string automationId) => ((InvokePattern)Find(automationId).GetCurrentPattern(InvokePattern.Pattern)).Invoke();

    public void SetText(string automationId, string text)
    {
        var element = Find(automationId);
        ((ValuePattern)element.GetCurrentPattern(ValuePattern.Pattern)).SetValue(text);
        Thread.Sleep(150);
    }

    public string GetValue(string automationId) =>
        ((ValuePattern)Find(automationId).GetCurrentPattern(ValuePattern.Pattern)).Current.Value;

    public string GetText(string automationId) => Find(automationId).Current.Name;

    public void Select(string automationId) =>
        ((SelectionItemPattern)Find(automationId).GetCurrentPattern(SelectionItemPattern.Pattern)).Select();

    public void Toggle(string automationId) =>
        ((TogglePattern)Find(automationId).GetCurrentPattern(TogglePattern.Pattern)).Toggle();

    public void Navigate(string name)
    {
        var item = FindByName(name, ControlType.ListItem);
        ((SelectionItemPattern)item.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
        Thread.Sleep(600);
    }

    /// <summary>Collapsed XAML elements are removed from the automation tree, so presence means visible.</summary>
    public bool IsVisible(string automationId) => TryFind(automationId) is not null;

    /// <summary>Saves a screenshot of the window (including off-screen-rendered content) for review.</summary>
    public string Screenshot(string name)
    {
        // Allow layout, animations and data binding to settle so the capture shows the final frame.
        Thread.Sleep(700);
        Directory.CreateDirectory(ScreenshotDirectory);
        var path = Path.Combine(ScreenshotDirectory, name + ".png");
        var handle = new IntPtr(Window.Current.NativeWindowHandle);
        GetWindowRect(handle, out var rect);
        using var bitmap = new Bitmap(rect.Right - rect.Left, rect.Bottom - rect.Top);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            var hdc = graphics.GetHdc();
            PrintWindow(handle, hdc, 2);
            graphics.ReleaseHdc(hdc);
        }

        bitmap.Save(path, ImageFormat.Png);
        return path;
    }

    /// <summary>
    /// Average brightness (0–255) of a thin strip just inside the top edge of an element, as rendered. Used to check
    /// that backgrounds follow the theme.
    /// </summary>
    public double BackgroundBrightness(AutomationElement element)
    {
        Thread.Sleep(700);
        var handle = new IntPtr(Window.Current.NativeWindowHandle);
        GetWindowRect(handle, out var rect);
        using var bitmap = new Bitmap(rect.Right - rect.Left, rect.Bottom - rect.Top);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            var hdc = graphics.GetHdc();
            PrintWindow(handle, hdc, 2);
            graphics.ReleaseHdc(hdc);
        }

        var bounds = element.Current.BoundingRectangle;
        var y = (int)(bounds.Top - rect.Top) + 5;
        var samples = new List<double>();
        for (var fraction = 0.4; fraction <= 0.9; fraction += 0.05)
        {
            var x = (int)(bounds.Left - rect.Left + (bounds.Width * fraction));
            var colour = bitmap.GetPixel(Math.Clamp(x, 0, bitmap.Width - 1), Math.Clamp(y, 0, bitmap.Height - 1));
            samples.Add((0.299 * colour.R) + (0.587 * colour.G) + (0.114 * colour.B));
        }

        return samples.Average();
    }

    public void ScrollTo(string automationId)
    {
        var element = Find(automationId);
        if (element.TryGetCurrentPattern(ScrollItemPattern.Pattern, out var pattern))
        {
            ((ScrollItemPattern)pattern).ScrollIntoView();
            Thread.Sleep(300);
        }
    }

    public void Dispose()
    {
        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(true);
                _process.WaitForExit(5000);
            }
        }
        catch (InvalidOperationException)
        {
        }

        _process.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowRect(IntPtr hWnd, out Rect rect);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PrintWindow(IntPtr hWnd, IntPtr hdc, uint flags);
}
