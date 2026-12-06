// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using PackagePilot.App.Services;
using PackagePilot.Presentation.ViewModels;

namespace PackagePilot.App.Views;

/// <summary>Shows a shipped document (licence, notices, privacy statement) formatted inside the app.</summary>
public sealed partial class DocumentPage : Page
{
    private readonly MarkdownRenderer _renderer;

    public DocumentPage()
    {
        ViewModel = App.GetService<DocumentViewModel>();
        _renderer = new MarkdownRenderer(DocumentViewModel.CanOpenLink, ViewModel.OpenLink);
        InitializeComponent();
        ActualThemeChanged += (_, _) => RenderContent();
    }

    public DocumentViewModel ViewModel { get; }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnNavigatedTo(e);
        if (e.Parameter is AppDocument document)
        {
            ViewModel.Load(document);
            RenderContent();
        }
    }

    /// <summary>Builds the visual content; re-run on theme changes so theme brushes are picked up again.</summary>
    private void RenderContent()
    {
        ContentHost.Children.Clear();
        if (ViewModel.Document is null || ViewModel.Error is not null)
        {
            return;
        }

        if (ViewModel.IsMarkdown)
        {
            foreach (var element in _renderer.Render(ViewModel.Text, ActualTheme))
            {
                ContentHost.Children.Add(element);
            }
        }
        else
        {
            var title = new TextBlock { Text = ViewModel.Title, Style = (Style)Application.Current.Resources["TitleTextBlockStyle"] };
            AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level1);
            ContentHost.Children.Add(title);
            ContentHost.Children.Add(MarkdownRenderer.RenderPlainText(ViewModel.Text));
        }

        AutomationProperties.SetName(ContentHost, ViewModel.Title);
        Scroller.ChangeView(null, 0, null, disableAnimation: true);
    }

    private void OnBackInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        ViewModel.GoBackCommand.Execute(null);
        args.Handled = true;
    }
}
