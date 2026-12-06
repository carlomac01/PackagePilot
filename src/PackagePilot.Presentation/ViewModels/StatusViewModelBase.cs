// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

using CommunityToolkit.Mvvm.ComponentModel;
using PackagePilot.Presentation.Services;

namespace PackagePilot.Presentation.ViewModels;

/// <summary>
/// Base for view models that show a <see cref="StatusMessage"/> in an InfoBar. The message is also exposed through
/// non-null properties because x:Bind does not call binding functions when their argument is null: binding to the
/// nullable message itself would leave a cleared InfoBar on screen.
/// </summary>
public abstract partial class StatusViewModelBase : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus), nameof(StatusSeverity), nameof(StatusTitle), nameof(StatusText))]
    public partial StatusMessage? Status { get; protected set; }

    public bool HasStatus => Status is not null;

    public StatusSeverity StatusSeverity => Status?.Severity ?? StatusSeverity.Informational;

    public string StatusTitle => Status?.Title ?? string.Empty;

    public string StatusText => Status?.Message ?? string.Empty;
}
