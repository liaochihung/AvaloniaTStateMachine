using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using StateMachine.Avalonia.ViewModels;
using StateMachine.Core;

namespace StateMachine.Avalonia.Controls;

public sealed record OpenSubMachineRequestedEventArgs(string? SubMachineRef, string NodeId);

public sealed record OpenCodeRequestedEventArgs(string MachineName, string NodeId);

public partial class StateMachineCanvas : UserControl
{
    public static readonly StyledProperty<GraphDocumentViewModel?> GraphDocumentProperty =
        AvaloniaProperty.Register<StateMachineCanvas, GraphDocumentViewModel?>(nameof(GraphDocument));

    public GraphDocumentViewModel? GraphDocument
    {
        get => GetValue(GraphDocumentProperty);
        set => SetValue(GraphDocumentProperty, value);
    }

    public event EventHandler<OpenSubMachineRequestedEventArgs>? OpenSubMachineRequested;
    public event EventHandler<OpenCodeRequestedEventArgs>? OpenCodeRequested;

    public StateMachineCanvas()
    {
        InitializeComponent();
        AddHandler(PointerPressedEvent, OnCanvasPointerPressed, RoutingStrategies.Tunnel, true);
    }

    private void OnCanvasPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.ClickCount != 2)
            return;

        var point = Editor.GetLocationInsideEditor(e);
        var container = Editor.ItemContainers.FirstOrDefault(c =>
            c.ActualSize.Width > 0 && c.ActualSize.Height > 0
            && new Rect(c.Location, c.ActualSize).Contains(point));

        if (container?.DataContext is not NodeViewModel node)
            return;

        switch (node.Kind)
        {
            case NodeKind.SubMachine:
                OpenSubMachineRequested?.Invoke(this, new OpenSubMachineRequestedEventArgs(node.SubMachineRef, node.Id));
                e.Handled = true;
                break;
            case NodeKind.Step:
            case NodeKind.Decision:
                OpenCodeRequested?.Invoke(this, new OpenCodeRequestedEventArgs(GraphDocument?.Name ?? string.Empty, node.Id));
                e.Handled = true;
                break;
        }
    }
}