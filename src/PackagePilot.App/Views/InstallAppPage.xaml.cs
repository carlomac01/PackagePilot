// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using PackagePilot.Core.Installation;
using PackagePilot.Presentation.ViewModels;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace PackagePilot.App.Views;

public sealed partial class InstallAppPage : Page
{
    public InstallAppPage()
    {
        ViewModel = App.GetService<InstallAppViewModel>();
        InitializeComponent();
        AddBeforeButton.Flyout = BuildStepMenu(ViewModel.AddBeforeStepCommand);
        AddAfterButton.Flyout = BuildStepMenu(ViewModel.AddAfterStepCommand);
        TokensButton.Flyout = BuildTokenMenu();
    }

    public InstallAppViewModel ViewModel { get; }

    private static MenuFlyout BuildStepMenu(System.Windows.Input.ICommand command)
    {
        var flyout = new MenuFlyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight };
        foreach (var kind in InstallAppViewModel.StepKinds)
        {
            var item = new MenuFlyoutItem
            {
                Text = kind.Label,
                Command = command,
                CommandParameter = kind.Value.ToString(),
            };
            ToolTipService.SetToolTip(item, kind.Description);
            flyout.Items.Add(item);
        }

        return flyout;
    }

    private MenuFlyout BuildTokenMenu()
    {
        var flyout = new MenuFlyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight };
        foreach (var token in AppInstallValidator.Tokens)
        {
            flyout.Items.Add(new MenuFlyoutItem { Text = token, Command = ViewModel.InsertTokenCommand, CommandParameter = token });
        }

        return flyout;
    }

    private void OnBuildInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) => Run(ViewModel.BuildCommand, args);

    private void OnNewInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) => Run(ViewModel.StartOverCommand, args);

    private void OnOpenInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) => Run(ViewModel.OpenProjectCommand, args);

    private void OnSaveInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) => Run(ViewModel.SaveProjectCommand, args);

    private void OnSaveAsInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) => Run(ViewModel.SaveProjectAsCommand, args);

    private void Run(System.Windows.Input.ICommand command, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        if (ViewModel.IsIdle && command.CanExecute(null))
        {
            command.Execute(null);
        }
    }

    private void OnMoveStepUpClick(object sender, RoutedEventArgs e) => ViewModel.MoveStepUpCommand.Execute(StepOf(sender));

    private void OnMoveStepDownClick(object sender, RoutedEventArgs e) => ViewModel.MoveStepDownCommand.Execute(StepOf(sender));

    private void OnRemoveStepClick(object sender, RoutedEventArgs e) => ViewModel.RemoveStepCommand.Execute(StepOf(sender));

    private void OnRemoveSupportingClick(object sender, RoutedEventArgs e) =>
        ViewModel.RemoveSupportingItemCommand.Execute((sender as FrameworkElement)?.Tag as ContentItemViewModel);

    private static InstallStepViewModel? StepOf(object sender) => (sender as FrameworkElement)?.Tag as InstallStepViewModel;

    private void OnInstallerDragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.Link;
            e.DragUIOverride.Caption = "Use as the installer";
        }
    }

    private async void OnInstallerDrop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            return;
        }

        var items = await e.DataView.GetStorageItemsAsync();
        if (items.OfType<StorageFile>().FirstOrDefault() is { } file)
        {
            await ViewModel.SetInstallerAsync(file.Path);
        }
    }

    private void OnScriptSelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args) =>
        ViewModel.SelectedScriptIndex = Math.Max(0, sender.Items.IndexOf(sender.SelectedItem));
}
