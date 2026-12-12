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

    public ObservableCollection<MachineTreeItemViewModel> Children { get; } = [];

    public int Depth { get; internal set; }

    public Thickness Indent => new(8 + Depth * 18, 2, 4, 2);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StateBrush), nameof(StateText))]
    private MachineRunState _runState;

    public string StateText => RunState.ToString();

    public IBrush StateBrush => RunState switch
    {
        MachineRunState.Running => RunningBrush,
        MachineRunState.Paused => PausedBrush,
        MachineRunState.Faulted => FaultedBrush,
        MachineRunState.Aborted => AbortedBrush,
        MachineRunState.Completed => CompletedBrush,
        _ => IdleBrush,
    };

    private static readonly IBrush RunningBrush = Frozen("#34C77B");
    private static readonly IBrush PausedBrush = Frozen("#F5A623");
    private static readonly IBrush FaultedBrush = Frozen("#E74C3C");
    private static readonly IBrush AbortedBrush = Frozen("#FF2D55");
    private static readonly IBrush CompletedBrush = Frozen("#35D07F");
    private static readonly IBrush IdleBrush = Frozen("#8899AA");

    private static IBrush Frozen(string hex) => new ImmutableSolidColorBrush(Color.Parse(hex));
}