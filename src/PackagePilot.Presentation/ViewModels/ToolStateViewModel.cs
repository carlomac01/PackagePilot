// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

using CommunityToolkit.Mvvm.ComponentModel;
using PackagePilot.Core.Tooling;

namespace PackagePilot.Presentation.ViewModels;

/// <summary>Shared, observable state of the Content Prep Tool used by several pages.</summary>
public sealed partial class ToolStateViewModel(IContentPrepToolService toolService) : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsReady))]
    public partial ToolStatus? Status { get; private set; }

    public bool IsReady => Status?.IsReady == true;

    public async Task RefreshAsync()
    {
        // Signature verification touches the disk and the crypto API, so keep it off the UI thread.
        var status = await Task.Run(toolService.GetStatus).ConfigureAwait(true);
        Status = status;
    }

    public void Update(ToolStatus status) => Status = status;
}
