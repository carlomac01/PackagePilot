// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using PackagePilot.App.Services;
using PackagePilot.App.Views;
using PackagePilot.Presentation.ViewModels;
using Windows.Graphics;

namespace PackagePilot.App;

public sealed partial class MainWindow : Window
{
    public const string PackageTag = "package";
    public const string SettingsTag = "settings";
    public const string AboutTag = "about";
    public const string ExtractTag = "extract";
    public const string InstallTag = "install";

    private readonly PackageViewModel _packageViewModel;
    private readonly InstallAppViewModel _installAppViewModel;
    private bool _closeConfirmed;

    public MainWindow(WindowContext context, PackageViewModel packageViewModel, InstallAppViewModel installAppViewModel, ToolStateViewModel toolState)
    {
        ArgumentNullException.ThrowIfNull(context);
        _packageViewModel = packageViewModel;
        _installAppViewModel = installAppViewModel;
        InitializeComponent();
        context.Attach(this);

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
        SystemBackdrop = new MicaBackdrop();

        ConfigureSize();
        ((FrameworkElement)Content).ActualThemeChanged += (_, _) =>
        {
            UpdateTitleBarColors();
            RefreshThemedStates(ContentFrame.Content as DependencyObject);
        };
        ContentFrame.Navigated += OnContentNavigated;
        Activated += OnActivated;
        AppWindow.Closing += OnClosing;

        Navigation.SelectedItem = PackageNavItem;
        _ = toolState.RefreshAsync();
    }

    public void NavigateTo(string tag)
    {
        if (tag == SettingsTag)
        {
            Navigation.SelectedItem = Navigation.SettingsItem;
        }
        else if (tag == PackageTag)
        {
            Navigation.SelectedItem = PackageNavItem;
        }
        else
        {
            Navigation.SelectedItem = Navigation.MenuItems.Concat(Navigation.FooterMenuItems)
                .OfType<NavigationViewItem>().First(i => (string)i.Tag == tag);
        }
    }

    /// <summary>Shows a shipped document in the in-app viewer; the About item stays selected.</summary>
    public void ShowDocument(AppDocument document)
    {
        if (!ReferenceEquals(Navigation.SelectedItem, AboutItem))
        {
            Navigation.SelectedItem = AboutItem;
        }

        ContentFrame.Navigate(typeof(DocumentPage), document, new DrillInNavigationTransitionInfo());
    }

    public void GoBack()
    {
        if (ContentFrame.CanGoBack)
        {
            ContentFrame.GoBack();
        }
        else
        {
            ContentFrame.Navigate(typeof(AboutPage));
        }
    }

    private NavigationViewItem AboutItem =>
        Navigation.FooterMenuItems.OfType<NavigationViewItem>().First(i => (string)i.Tag == AboutTag);

    /// <summary>Keeps the caption buttons legible in light, dark and high-contrast themes.</summary>
    public void UpdateTitleBarColors()
    {
        var titleBar = AppWindow.TitleBar;
        var dark = ((FrameworkElement)Content).ActualTheme == ElementTheme.Dark;
        titleBar.ButtonBackgroundColor = Colors.Transparent;
        titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        titleBar.ButtonForegroundColor = dark ? Colors.White : Colors.Black;
        titleBar.ButtonHoverForegroundColor = dark ? Colors.White : Colors.Black;
        titleBar.ButtonHoverBackgroundColor = dark ? Windows.UI.Color.FromArgb(0x15, 0xFF, 0xFF, 0xFF) : Windows.UI.Color.FromArgb(0x0F, 0x00, 0x00, 0x00);
        titleBar.ButtonPressedBackgroundColor = dark ? Windows.UI.Color.FromArgb(0x0B, 0xFF, 0xFF, 0xFF) : Windows.UI.Color.FromArgb(0x0A, 0x00, 0x00, 0x00);
        titleBar.ButtonInactiveForegroundColor = dark ? Windows.UI.Color.FromArgb(0x87, 0xFF, 0xFF, 0xFF) : Windows.UI.Color.FromArgb(0x72, 0x00, 0x00, 0x00);
    }

    private void ConfigureSize()
    {
        var scale = AppWindow.Id.Value == 0 ? 1.0 : GetScale();
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = (int)(560 * scale);
            presenter.PreferredMinimumHeight = (int)(520 * scale);
        }

        var workArea = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        var width = Math.Min((int)(1180 * scale), workArea.Width);
        var height = Math.Min((int)(860 * scale), workArea.Height);
        AppWindow.MoveAndResize(new RectInt32(
            workArea.X + ((workArea.Width - width) / 2),
            workArea.Y + ((workArea.Height - height) / 2),
            width,
            height));
    }

    private double GetScale()
    {
        var dpi = NativeMethods.GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this));
        return dpi == 0 ? 1.0 : dpi / 96.0;
    }

    private void OnActivated(object sender, WindowActivatedEventArgs args)
    {
        var inactive = args.WindowActivationState == WindowActivationState.Deactivated;
        // Dim with opacity: the brush itself must stay a theme resource so it follows theme changes.
        AppTitleText.Opacity = inactive ? 0.55 : 1.0;
        if (!inactive)
        {
            UpdateTitleBarColors();
        }
    }

    private void OnNavigationSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        var tag = args.IsSettingsSelected ? SettingsTag : (args.SelectedItemContainer?.Tag as string) ?? PackageTag;
        var pageType = tag switch
        {
            SettingsTag => typeof(SettingsPage),
            ExtractTag => typeof(ExtractPage),
            InstallTag => typeof(InstallAppPage),
            AboutTag => typeof(AboutPage),
            _ => typeof(PackagePage),
        };

        if (ContentFrame.CurrentSourcePageType != pageType)
        {
            ContentFrame.Navigate(pageType, null, new EntranceNavigationTransitionInfo());
        }
    }

    /// <summary>In a narrow window the pane collapses to a floating menu button; keep page titles clear of it.</summary>
    private void OnNavigationDisplayModeChanged(NavigationView sender, NavigationViewDisplayModeChangedEventArgs args) =>
        ContentFrame.Margin = args.DisplayMode == NavigationViewDisplayMode.Minimal ? new Thickness(0, 40, 0, 0) : new Thickness(0);

    /// <summary>Clicking the already-selected item (for example About while reading a document) returns to its page.</summary>
    private void OnNavigationItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (args.InvokedItemContainer is NavigationViewItem { Tag: AboutTag } && ContentFrame.CurrentSourcePageType == typeof(DocumentPage))
        {
            ContentFrame.Navigate(typeof(AboutPage), null, new EntranceNavigationTransitionInfo());
        }
    }

    private async void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        var building = _packageViewModel.IsBuilding || _installAppViewModel.IsBuilding;
        var unsaved = _packageViewModel.IsDirty || _installAppViewModel.IsDirty;
        if (_closeConfirmed || (!unsaved && !building))
        {
            _packageViewModel.Dispose();
            return;
        }

        args.Cancel = true;
        var dialogs = App.GetService<Presentation.Services.IDialogService>();
        var message = building
            ? "A package is still being built. Closing now cancels the build."
            : _packageViewModel.IsDirty && _installAppViewModel.IsDirty
                ? "The package on Distribute files and the app on Install app have changes that have not been saved."
                : _packageViewModel.IsDirty
                    ? "The package on Distribute files has changes that have not been saved."
                    : "The app on Install app has changes that have not been saved.";
        if (await dialogs.ConfirmAsync("Close PackagePilot?", message, "Close", "Keep working"))
        {
            foreach (var cancel in new[] { _packageViewModel.BuildCancelCommand, _installAppViewModel.BuildCancelCommand })
            {
                if (cancel.CanExecute(null))
                {
                    cancel.Execute(null);
                }
            }

            _closeConfirmed = true;
            Close();
        }
    }

    /// <summary>
    /// Pages are cached, and InfoBar picks its severity background in a visual state. WinUI does not re-resolve theme
    /// resources set by visual states when the theme changes, so a banner could stay light on a dark page. Re-entering
    /// the severity state on every page load and theme change applies the current theme's brushes.
    /// </summary>
    private void OnContentNavigated(object sender, Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        if (e.Content is FrameworkElement page)
        {
            page.Loaded -= OnPageLoaded;
            page.Loaded += OnPageLoaded;
        }
    }

    private static void OnPageLoaded(object sender, RoutedEventArgs e) => RefreshThemedStates(sender as DependencyObject);

    internal static void RefreshThemedStates(DependencyObject? root)
    {
        if (root is null)
        {
            return;
        }

        var pending = new Stack<DependencyObject>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (current is InfoBar bar)
            {
                var severity = bar.Severity;
                bar.Severity = severity == InfoBarSeverity.Error ? InfoBarSeverity.Warning : InfoBarSeverity.Error;
                bar.Severity = severity;
            }

            for (var i = VisualTreeHelper.GetChildrenCount(current) - 1; i >= 0; i--)
            {
                pending.Push(VisualTreeHelper.GetChild(current, i));
            }
        }
    }

    private static partial class NativeMethods
    {
        [System.Runtime.InteropServices.LibraryImport("user32.dll")]
        [System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]
        public static partial uint GetDpiForWindow(nint hwnd);
    }
}
