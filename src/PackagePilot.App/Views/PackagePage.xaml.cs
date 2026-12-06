// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using PackagePilot.Presentation.ViewModels;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.System;

namespace PackagePilot.App.Views;

public sealed partial class PackagePage : Page
{
    public PackagePage()
    {
        ViewModel = App.GetService<PackageViewModel>();
        InitializeComponent();
        BuildPresetsMenu();
    }

    public PackageViewModel ViewModel { get; }

    private void BuildPresetsMenu()
    {
        var flyout = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight };
        foreach (var preset in ViewModel.FixedPathPresets)
        {
            flyout.Items.Add(new MenuFlyoutItem
            {
                Text = preset.Label,
                Command = ViewModel.ApplyPresetCommand,
                CommandParameter = preset.Value,
                KeyboardAcceleratorTextOverride = preset.Description,
            });
        }

        PresetsButton.Flyout = flyout;
    }

    private void RemoveSelected()
    {
        var selected = ItemsList.SelectedItems.ToList();
        if (selected.Count > 0)
        {
            ViewModel.RemoveItemsCommand.Execute(selected);
        }
    }

    private void OnRemoveSelectedClick(object sender, RoutedEventArgs e) => RemoveSelected();

    private void OnItemsKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Delete && ViewModel.IsIdle)
        {
            RemoveSelected();
            e.Handled = true;
        }
    }

    private void OnItemsDragOver(object sender, DragEventArgs e)
    {
        if (ViewModel.IsIdle && e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = "Add to package";
        }
        else
        {
            e.AcceptedOperation = DataPackageOperation.None;
        }
    }

    private async void OnItemsDrop(object sender, DragEventArgs e)
    {
        if (!ViewModel.IsIdle || !e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            return;
        }

        var deferral = e.GetDeferral();
        try
        {
            IReadOnlyList<IStorageItem> items = await e.DataView.GetStorageItemsAsync();
            ViewModel.AddPaths(items.Select(i => i.Path).Where(p => !string.IsNullOrEmpty(p)));
        }
        finally
        {
            deferral.Complete();
        }
    }

    private void OnNewInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) => Run(ViewModel.NewProjectCommand, args);

    private void OnOpenInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) => Run(ViewModel.OpenProjectCommand, args);

    private void OnSaveInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) => Run(ViewModel.SaveProjectCommand, args);

    private void OnSaveAsInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) => Run(ViewModel.SaveProjectAsCommand, args);

    private void OnBuildInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) => Run(ViewModel.BuildCommand, args);

    private void Run(System.Windows.Input.ICommand command, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (ViewModel.IsIdle && command.CanExecute(null))
        {
            command.Execute(null);
        }

        args.Handled = true;
    }
}
