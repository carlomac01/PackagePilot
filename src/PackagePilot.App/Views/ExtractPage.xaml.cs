// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PackagePilot.Presentation.ViewModels;
using Windows.ApplicationModel.DataTransfer;

namespace PackagePilot.App.Views;

public sealed partial class ExtractPage : Page
{
    public ExtractPage()
    {
        ViewModel = App.GetService<ExtractViewModel>();
        InitializeComponent();
    }

    public ExtractViewModel ViewModel { get; }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (ViewModel.IsIdle && e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = "Open package";
        }
        else
        {
            e.AcceptedOperation = DataPackageOperation.None;
        }
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (!ViewModel.IsIdle || !e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            return;
        }

        var deferral = e.GetDeferral();
        try
        {
            var items = await e.DataView.GetStorageItemsAsync();
            ViewModel.AcceptDroppedFiles(items.Select(i => i.Path).Where(p => !string.IsNullOrEmpty(p)));
        }
        finally
        {
            deferral.Complete();
        }
    }
}
