using Avalonia;
using StateMachine.Core;

namespace StateMachine.Avalonia.ViewModels;

internal static class NodeLayout
{
    public const double PortSpacing = 56.0;
    public const double PortRadius = 6.0;

    public static Size SizeOf(NodeKind kind) => kind switch
    {
        NodeKind.Start => new Size(120, 40),
        NodeKind.Stop => new Size(132, 50),
        NodeKind.Step => new Size(172, 76),
        NodeKind.Decision => new Size(168, 104),
        NodeKind.SubMachine => new Size(192, 88),
        NodeKind.Link => new Size(116, 36),
        _ => new Size(160, 64),
    };
}