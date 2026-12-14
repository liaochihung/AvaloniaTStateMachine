using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using CommunityToolkit.Mvvm.ComponentModel;
using StateMachine.Core;

namespace StateMachine.Avalonia.ViewModels;

public sealed partial class MachineTreeItemViewModel : ObservableObject
{
    public required string Name { get; init; }

    public GraphDocumentViewModel? Document { get; internal set; }

    /// <summary>是否正在內聯改名（全樹至多一列為 true，僅 Design 且非唯讀時可進入）。</summary>
    [ObservableProperty]
    private bool _isEditing;

    [ObservableProperty]
    private bool _isSelected;

    /// <summary>改名草稿（僅編輯中有意義）。</summary>
    [ObservableProperty]
    private string _renameDraft = string.Empty;

    public void BeginRename()
    {
        RenameDraft = Name;
        IsEditing = true;
    }

    public void CancelRename()
    {
        IsEditing = false;
        RenameDraft = Name;
    }

    public ObservableCollection<MachineTreeItemViewModel> Children { get; } = [];

    public int Depth { get; internal set; }

    public Thickness Indent => new(8 + Depth * 18, 2, 4, 2);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StateBrush), nameof(StateText), nameof(StateBadgeText))]
    private MachineRunState _runState;

    public string StateText => RunState.ToString();

    public string StateBadgeText => RunState switch
    {
        MachineRunState.Running => "RUN",
        MachineRunState.Paused => "PAUSE",
        MachineRunState.Faulted => "FAULT",
        MachineRunState.Aborted => "ABORT",
        MachineRunState.Completed => "DONE",
        _ => "IDLE",
    };

    public IBrush StateBrush => RunState switch
    {
        MachineRunState.Running => RunningBrush,
        MachineRunState.Paused => PausedBrush,
        MachineRunState.Faulted => FaultedBrush,
        MachineRunState.Aborted => AbortedBrush,
        MachineRunState.Completed => CompletedBrush,
        _ => IdleBrush,
    };

    private static readonly IBrush RunningBrush = Frozen("#22C55E");
    private static readonly IBrush PausedBrush = Frozen("#F59E0B");
    private static readonly IBrush FaultedBrush = Frozen("#EF4444");
    private static readonly IBrush AbortedBrush = Frozen("#F43F5E");
    private static readonly IBrush CompletedBrush = Frozen("#38BDF8");
    private static readonly IBrush IdleBrush = Frozen("#94A3B8");

    private static IBrush Frozen(string hex) => new ImmutableSolidColorBrush(Color.Parse(hex));
}