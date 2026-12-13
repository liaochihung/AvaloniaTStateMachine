using System.Windows.Input;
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

    /// <summary>
    /// The data format key used to carry NodeKind strings during drag-and-drop.
    /// </summary>
    internal static readonly DataFormat<string> NodeKindFormat =
        DataFormat.CreateStringApplicationFormat("nodify-node-kind");

    public StateMachineCanvas()
    {
        InitializeComponent();
        Editor.ConnectionCompletedCommand = new DelegateCommand(OnConnectionCompleted);
        Editor.ItemsDragStartedCommand = new DelegateCommand(_ => GraphDocument?.BeginNodeDrag());
        Editor.ItemsDragCompletedCommand = new DelegateCommand(_ => GraphDocument?.CommitNodeDrag());
        AddHandler(PointerPressedEvent, OnCanvasPointerPressed, RoutingStrategies.Tunnel, true);
        AddHandler(KeyDownEvent, OnCanvasKeyDown, RoutingStrategies.Tunnel, true);
        DragDrop.AddDragOverHandler(Editor, OnEditorDragOver);
        DragDrop.AddDropHandler(Editor, OnEditorDrop);
    }

    private void OnConnectionCompleted(object? parameter)
    {
        if (GraphDocument is not { EditorMode: EditorMode.Design } document || parameter is not Tuple<object?, object?> pair)
            return;

        var sourceId = GetNodeId(pair.Item1, out var portName);
        var targetId = GetNodeId(pair.Item2, out _);
        if (sourceId is not null && targetId is not null)
            document.AddTransitionById(sourceId, targetId, portName);
    }

    private static string? GetNodeId(object? endpoint, out string? portName)
    {
        portName = null;
        switch (endpoint)
        {
            case PortViewModel port:
                portName = port.Name;
                return port.NodeId;
            case NodeViewModel node:
                return node.Id;
            default:
                return null;
        }
    }

    private sealed class DelegateCommand(Action<object?> execute) : ICommand
    {
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => execute(parameter);
        public event EventHandler? CanExecuteChanged
        {
            add { }
            remove { }
        }
    }

    private void OnCanvasKeyDown(object? sender, KeyEventArgs e)
    {
        if (GraphDocument is not { } document || document.EditorMode != EditorMode.Design)
            return;
        if (e.Key is Key.Delete or Key.Back)
        {
            if (document.DeleteSelected())
                e.Handled = true;
            return;
        }

        var step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 20d : 10d;
        var delta = e.Key switch
        {
            Key.Left => (-step, 0d),
            Key.Right => (step, 0d),
            Key.Up => (0d, -step),
            Key.Down => (0d, step),
            _ => (0d, 0d),
        };
        if (delta != (0d, 0d) && document.NudgeSelectedNode(delta.Item1, delta.Item2))
            e.Handled = true;
    }

    /// <summary>
    /// Returns true if the drag data contains a valid NodeKind string.
    /// Tries the custom NodeKind format first, then falls back to plain text.
    /// </summary>
    internal static bool TryParseNodeKind(IDataTransfer data, out NodeKind kind)
    {
        kind = default;
        string? value = data.TryGetValue(NodeKindFormat);
        if (value is null)
            value = data.TryGetText();
        return !string.IsNullOrEmpty(value) && Enum.TryParse<NodeKind>(value, out kind);
    }

    private void OnEditorDragOver(object? sender, DragEventArgs e)
    {
        if (GraphDocument?.EditorMode != EditorMode.Design)
        {
            e.DragEffects = DragDropEffects.None;
            return;
        }
        if (!TryParseNodeKind(e.DataTransfer, out _))
        {
            e.DragEffects = DragDropEffects.None;
            return;
        }
        e.DragEffects = DragDropEffects.Copy;
        e.Handled = true;
    }

    private void OnEditorDrop(object? sender, DragEventArgs e)
    {
        if (GraphDocument is not { EditorMode: EditorMode.Design } document)
            return;
        if (!TryParseNodeKind(e.DataTransfer, out var kind))
            return;
        var point = Editor.GetLocationInsideEditor(e);
        document.AddNode(kind, point);
        e.DragEffects = DragDropEffects.Copy;
        e.Handled = true;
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