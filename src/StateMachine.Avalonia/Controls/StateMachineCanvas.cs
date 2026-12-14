using System.Globalization;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Nodify.Avalonia;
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

    public static readonly StyledProperty<bool> IsHandModeProperty =
        AvaloniaProperty.Register<StateMachineCanvas, bool>(nameof(IsHandMode));

    public bool IsHandMode
    {
        get => GetValue(IsHandModeProperty);
        set => SetValue(IsHandModeProperty, value);
    }

    public static readonly StyledProperty<bool> AutoFitOnLoadProperty =
        AvaloniaProperty.Register<StateMachineCanvas, bool>(nameof(AutoFitOnLoad));

    public bool AutoFitOnLoad
    {
        get => GetValue(AutoFitOnLoadProperty);
        set => SetValue(AutoFitOnLoadProperty, value);
    }

    private const uint DefaultGridCellSize = 20u;

    private bool _pendingAutoFit;
    private bool _autoFitScheduled;
    private bool _isHandPanning;
    private bool _isZoomEditing;
    private Point _handPanStartScreen;
    private Point _handPanStartViewport;
    private IPointer? _handPanPointer;

    public event EventHandler<OpenSubMachineRequestedEventArgs>? OpenSubMachineRequested;
    public event EventHandler<OpenCodeRequestedEventArgs>? OpenCodeRequested;

    /// <summary>
    /// The data format key used to carry NodeKind strings during drag-and-drop.
    /// </summary>
    internal static readonly DataFormat<string> NodeKindFormat =
        DataFormat.CreateStringApplicationFormat("nodify-node-kind");

    private static readonly AnchorSide[] AllAnchorSides =
    [
        AnchorSide.TopLeft,
        AnchorSide.Top,
        AnchorSide.TopRight,
        AnchorSide.Right,
        AnchorSide.BottomRight,
        AnchorSide.Bottom,
        AnchorSide.BottomLeft,
        AnchorSide.Left,
    ];

    public StateMachineCanvas()
    {
        InitializeComponent();
        Editor.ConnectionCompletedCommand = new DelegateCommand(OnConnectionCompleted);
        Editor.ItemsDragStartedCommand = new DelegateCommand(_ => GraphDocument?.BeginNodeDrag());
        Editor.ItemsDragCompletedCommand = new DelegateCommand(_ => GraphDocument?.CommitNodeDrag());
        Editor.PropertyChanged += OnEditorPropertyChanged;
        Editor.SizeChanged += OnEditorSizeChanged;
        AddHandler(PointerPressedEvent, OnCanvasPointerPressed, RoutingStrategies.Tunnel, true);
        AddHandler(PointerMovedEvent, OnCanvasPointerMoved, RoutingStrategies.Tunnel, true);
        AddHandler(PointerReleasedEvent, OnCanvasPointerReleased, RoutingStrategies.Tunnel, true);
        AddHandler(KeyDownEvent, OnCanvasKeyDown, RoutingStrategies.Tunnel, true);
        DragDrop.AddDragOverHandler(Editor, OnEditorDragOver);
        DragDrop.AddDropHandler(Editor, OnEditorDrop);
        UpdateZoomText();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsHandModeProperty)
        {
            SyncHandModeUi();
        }
        else if (change.Property == AutoFitOnLoadProperty)
        {
            if (AutoFitOnLoad)
            {
                _pendingAutoFit = true;
                ScheduleAutoFitIfNeeded();
            }
        }
        else if (change.Property == GraphDocumentProperty && AutoFitOnLoad)
        {
            _pendingAutoFit = true;
            ScheduleAutoFitIfNeeded();
        }
    }

    private void OnEditorSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (_pendingAutoFit && e.NewSize.Width > 0 && e.NewSize.Height > 0)
            ScheduleAutoFitIfNeeded();
    }

    private void ScheduleAutoFitIfNeeded()
    {
        if (!_pendingAutoFit || _autoFitScheduled)
            return;

        if (Editor is null || Editor.Bounds.Width <= 0 || Editor.Bounds.Height <= 0)
            return;

        _autoFitScheduled = true;
        Dispatcher.UIThread.Post(() =>
        {
            _autoFitScheduled = false;
            TryApplyAutoFit();
        }, DispatcherPriority.Loaded);
    }

    private void TryApplyAutoFit()
    {
        if (!_pendingAutoFit || Editor is null)
            return;

        var viewportSize = Editor.Bounds.Size;
        if (viewportSize.Width <= 0 || viewportSize.Height <= 0)
            return;

        _pendingAutoFit = false;
        FitToDiagram(maxZoom: 1.0);
    }

    public bool FitToDiagram(double maxZoom = 1.0)
    {
        if (Editor is null || GraphDocument is not { Nodes.Count: > 0 } document)
            return false;

        var minZoom = Editor.MinViewportZoom > 0 ? Editor.MinViewportZoom : 0.1;
        var clampedMaxZoom = Editor.MaxViewportZoom > 0
            ? Math.Min(maxZoom, Editor.MaxViewportZoom)
            : maxZoom;
        if (clampedMaxZoom < minZoom)
            clampedMaxZoom = minZoom;

        var fit = ComputeFitViewport(document.Nodes, Editor.Bounds.Size, minZoom, clampedMaxZoom);
        if (fit is null)
            return false;

        Editor.ViewportZoom = fit.Value.Zoom;
        Editor.ViewportLocation = fit.Value.Location;
        UpdateZoomText();
        return true;
    }

    internal static (double Zoom, Point Location)? ComputeFitViewport(
        IReadOnlyList<NodeViewModel> nodes,
        Size viewportSize,
        double minZoom,
        double maxZoom,
        double padding = 40.0)
    {
        if (nodes.Count == 0 || viewportSize.Width <= 0 || viewportSize.Height <= 0)
            return null;

        var minX = double.PositiveInfinity;
        var minY = double.PositiveInfinity;
        var maxX = double.NegativeInfinity;
        var maxY = double.NegativeInfinity;

        foreach (var node in nodes)
        {
            if (node.X < minX) minX = node.X;
            if (node.Y < minY) minY = node.Y;
            var right = node.X + node.NodeWidth;
            var bottom = node.Y + node.NodeHeight;
            if (right > maxX) maxX = right;
            if (bottom > maxY) maxY = bottom;
        }

        var contentW = Math.Max(1.0, maxX - minX);
        var contentH = Math.Max(1.0, maxY - minY);
        var effectivePadding = Math.Min(padding, Math.Min(viewportSize.Width, viewportSize.Height) * 0.1);
        var availW = Math.Max(1.0, viewportSize.Width - 2.0 * effectivePadding);
        var availH = Math.Max(1.0, viewportSize.Height - 2.0 * effectivePadding);

        var zoom = Math.Clamp(Math.Min(availW / contentW, availH / contentH), minZoom, maxZoom);
        var centerX = (minX + maxX) / 2.0;
        var centerY = (minY + maxY) / 2.0;
        var visibleW = viewportSize.Width / zoom;
        var visibleH = viewportSize.Height / zoom;
        var location = new Point(centerX - visibleW / 2.0, centerY - visibleH / 2.0);
        return (zoom, location);
    }

    private void OnEditorPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == NodifyEditor.ViewportZoomProperty)
            UpdateZoomText();
    }

    private void UpdateZoomText()
    {
        var text = $"{Math.Round(Editor.ViewportZoom * 100)}%";
        if (ZoomPercentText is not null)
            ZoomPercentText.Text = text;
        if (ZoomInputBox is not null && !_isZoomEditing)
            ZoomInputBox.Text = text.TrimEnd('%');
    }

    private void SyncHandModeUi()
    {
        if (SelectToolButton is not null)
            SelectToolButton.IsChecked = !IsHandMode;
        if (HandToolButton is not null)
            HandToolButton.IsChecked = IsHandMode;
        if (Editor is not null)
            Editor.Cursor = IsHandMode ? new Cursor(StandardCursorType.Hand) : Cursor.Default;
    }

    private void OnSelectToolClick(object? sender, RoutedEventArgs e)
    {
        IsHandMode = false;
        SyncHandModeUi();
    }

    private void OnHandToolClick(object? sender, RoutedEventArgs e)
    {
        IsHandMode = true;
        SyncHandModeUi();
    }

    private void OnZoomInClick(object? sender, RoutedEventArgs e)
    {
        Editor.ZoomIn();
        UpdateZoomText();
    }

    private void OnZoomOutClick(object? sender, RoutedEventArgs e)
    {
        Editor.ZoomOut();
        UpdateZoomText();
    }

    private void OnFitToScreenClick(object? sender, RoutedEventArgs e)
    {
        Editor.FitToScreen();
        UpdateZoomText();
    }

    private void OnToggleMinimapClick(object? sender, RoutedEventArgs e)
    {
        if (MinimapPanel is not null && MinimapToggleButton is not null)
            MinimapPanel.IsVisible = MinimapToggleButton.IsChecked == true;
    }

    private void OnToggleGridShowClick(object? sender, RoutedEventArgs e)
    {
        if (GridBackground is not null && GridShowToggleButton is not null)
            GridBackground.IsVisible = GridShowToggleButton.IsChecked == true;
    }

    private void OnToggleGridSnapClick(object? sender, RoutedEventArgs e)
    {
        if (GridSnapToggleButton is not null)
            Editor.GridCellSize = GridSnapToggleButton.IsChecked == true ? DefaultGridCellSize : 1u;
    }

    private void OnZoomDisplayPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_isZoomEditing) return;
        EnterZoomEditMode();
        e.Handled = true;
    }

    private void EnterZoomEditMode()
    {
        _isZoomEditing = true;
        ZoomPercentText.IsVisible = false;
        ZoomInputBox.Text = $"{Math.Round(Editor.ViewportZoom * 100)}";
        ZoomInputBox.IsVisible = true;
        ZoomInputBox.Focus();
        ZoomInputBox.SelectAll();
    }

    private void ExitZoomEditMode(bool apply)
    {
        if (!_isZoomEditing) return;
        _isZoomEditing = false;

        if (apply && !string.IsNullOrWhiteSpace(ZoomInputBox.Text))
        {
            var input = ZoomInputBox.Text.Trim().TrimEnd('%');
            if (double.TryParse(input, NumberStyles.Float, CultureInfo.InvariantCulture, out var pct)
                && double.IsFinite(pct)
                && pct > 0)
            {
                var minZoom = Editor.MinViewportZoom > 0 ? Editor.MinViewportZoom : 0.01;
                var maxZoom = Editor.MaxViewportZoom > 0 ? Editor.MaxViewportZoom : 10.0;
                Editor.ViewportZoom = Math.Clamp(pct / 100.0, minZoom, maxZoom);
            }
        }

        ZoomInputBox.IsVisible = false;
        ZoomPercentText.IsVisible = true;
        UpdateZoomText();
    }

    private void OnZoomInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ExitZoomEditMode(apply: true);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            ExitZoomEditMode(apply: false);
            e.Handled = true;
        }
    }

    private void OnZoomInputLostFocus(object? sender, RoutedEventArgs e)
    {
        if (_isZoomEditing)
            ExitZoomEditMode(apply: true);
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
        if (e.Source is TextBox)
            return;

        if (e.Key == Key.H && e.KeyModifiers == KeyModifiers.None)
        {
            IsHandMode = true;
            e.Handled = true;
            return;
        }
        if ((e.Key is Key.V or Key.Escape) && e.KeyModifiers == KeyModifiers.None && IsHandMode)
        {
            IsHandMode = false;
            e.Handled = true;
            return;
        }

        if (GraphDocument is not { } document || document.EditorMode != EditorMode.Design)
            return;

        if (e.Key == Key.Escape)
        {
            if (_pendingAnchorConnect is { } activeConnect)
            {
                _pendingAnchorConnect = null;
                activeConnect.Pointer?.Capture(null);
                HideDragPreview();
                document.SyncSelectedNodeAnchorPoints();
                e.Handled = true;
                return;
            }

            if (_pendingRewire is { } activeRewire)
            {
                _pendingRewire = null;
                activeRewire.Pointer?.Capture(null);
                HideDragPreview();
                document.SyncSelectedNodeAnchorPoints();
                e.Handled = true;
                return;
            }
        }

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

    // ------------------------------------------------------------
    // Design-mode wire selection, segment drag, waypoint insert & 8-point rewire
    // ------------------------------------------------------------

    private const double RewireHandleRadiusPx = 14.0;
    private const double AnchorConnectHandleRadiusPx = 10.0;
    private const double ConnectionHitTolerancePx = 11.0;
    private const double SegmentDragThresholdPx = 3.0;

    private sealed class PendingRewire
    {
        public required TransitionViewModel Transition { get; init; }
        public required bool DraggingSource { get; init; }
        public required Point FixedPoint { get; init; }
        public IPointer? Pointer { get; init; }
    }

    private sealed class PendingAnchorConnect
    {
        public required NodeViewModel SourceNode { get; init; }
        public required AnchorSide SourceAnchor { get; init; }
        public required Point SourcePoint { get; init; }
        public string? ExplicitPortName { get; init; }
        public IPointer? Pointer { get; init; }
    }

    private sealed class PendingSegmentDrag
    {
        public required TransitionViewModel Transition { get; init; }
        public required IReadOnlyList<RoutePoint>? OriginalWaypoints { get; init; }
        public required List<RoutePoint> WorkingWaypoints { get; init; }
        public required int WaypointStartIndex { get; init; }
        public required int WaypointEndIndex { get; init; }
        public required bool IsHorizontal { get; init; }
        public required Point DragStart { get; init; }
        public bool Active { get; set; }
        public IPointer? Pointer { get; init; }
    }

    private sealed class PendingBezierHandleDrag
    {
        public required TransitionViewModel Transition { get; init; }
        public required IReadOnlyList<RoutePoint>? OriginalWaypoints { get; init; }
        public required Point FixedControl { get; init; }
        public required bool DraggingFirstControl { get; init; }
        public IPointer? Pointer { get; init; }
    }

    private PendingRewire? _pendingRewire;
    private PendingAnchorConnect? _pendingAnchorConnect;
    private PendingSegmentDrag? _pendingSegmentDrag;
    private PendingBezierHandleDrag? _pendingBezierHandleDrag;

    private void OnCanvasPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        // Let clicks inside the Minimap / Zoom / Hand HUD work normally.
        if (e.Source is Visual srcVisual && CanvasHud.IsVisualAncestorOf(srcVisual))
            return;

        if (IsHandMode && e.GetCurrentPoint(Editor).Properties.IsLeftButtonPressed)
        {
            _isHandPanning = true;
            _handPanStartScreen = e.GetPosition(Editor);
            _handPanStartViewport = Editor.ViewportLocation;
            _handPanPointer = e.Pointer;
            e.Pointer.Capture(Editor);
            e.Handled = true;
            return;
        }

        var point = Editor.GetLocationInsideEditor(e);

        if (GraphDocument is { EditorMode: EditorMode.Design } document
            && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            // 1. Check selected Bezier transition's C1/C2 control handles first
            if (TryBeginBezierHandleDrag(document, point, e))
                return;

            // 2. Check selected transition's Start/End endpoint handles (even if over node edge)
            if (TryBeginRewireDrag(document, point, e))
                return;

            // 3. Check selected node's 8-point anchor handles for drag-to-connect
            if (TryBeginAnchorConnectDrag(document, point, e))
                return;

            // 4. If not pressing inside a node body, check connection line hit (select / double-click / drag segment)
            if (!IsPointInsideAnyNode(point) && TryHandleConnectionPress(document, point, e))
                return;
        }

        if (e.ClickCount != 2)
            return;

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

    private bool IsPointInsideAnyNode(Point editorPoint) =>
        Editor.ItemContainers.Any(c =>
            c.ActualSize.Width > 0 && c.ActualSize.Height > 0
            && new Rect(c.Location, c.ActualSize).Contains(editorPoint));

    private bool TryBeginBezierHandleDrag(GraphDocumentViewModel document, Point local, PointerPressedEventArgs e)
    {
        _pendingBezierHandleDrag = null;
        if (document.SelectedTransition is not { CurveStyle: ConnectionCurveStyle.Bezier } transition)
            return false;

        var (srcPt, tgtPt) = RoutedStepConnection.ResolveEndpoints(transition, document.Nodes);
        var (c1, c2) = RoutedStepConnection.ResolveBezierControls(transition, srcPt, tgtPt);

        bool draggingFirst;
        Point fixedControl;
        if (WithinHandleRadius(local, c1))
        {
            draggingFirst = true;
            fixedControl = c2;
        }
        else if (WithinHandleRadius(local, c2))
        {
            draggingFirst = false;
            fixedControl = c1;
        }
        else
        {
            return false;
        }

        _pendingBezierHandleDrag = new PendingBezierHandleDrag
        {
            Transition = transition,
            OriginalWaypoints = transition.Waypoints?.ToList(),
            FixedControl = fixedControl,
            DraggingFirstControl = draggingFirst,
            Pointer = e.Pointer,
        };
        e.Handled = true;
        return true;
    }

    private bool TryBeginRewireDrag(GraphDocumentViewModel document, Point local, PointerPressedEventArgs e)
    {
        _pendingRewire = null;
        if (document.SelectedTransition is not { } transition)
            return false;

        var (srcPt, tgtPt) = RoutedStepConnection.ResolveEndpoints(transition, document.Nodes);
        bool draggingSource;
        if (WithinHandleRadius(local, srcPt))
            draggingSource = true;
        else if (WithinHandleRadius(local, tgtPt))
            draggingSource = false;
        else
            return false;

        var fixedPoint = draggingSource ? tgtPt : srcPt;
        var movingPoint = draggingSource ? srcPt : tgtPt;

        _pendingRewire = new PendingRewire
        {
            Transition = transition,
            DraggingSource = draggingSource,
            FixedPoint = fixedPoint,
            Pointer = e.Pointer,
        };

        SetAllNodesShowAnchorPoints(document, true);
        e.Pointer.Capture(Editor);
        UpdateDragPreview(fixedPoint, movingPoint);
        e.Handled = true;
        return true;
    }

    private bool TryBeginAnchorConnectDrag(GraphDocumentViewModel document, Point local, PointerPressedEventArgs e)
    {
        _pendingAnchorConnect = null;
        if (document.SelectedNode is not { Kind: not NodeKind.Stop } selectedNode)
            return false;

        AnchorSide? matchedSide = null;
        var bestDist = double.MaxValue;
        foreach (var side in AllAnchorSides)
        {
            var pt = selectedNode.GetAnchorPoint(side);
            var dist = Vector.Distance(local, pt);
            if (dist <= AnchorConnectHandleRadiusPx && dist < bestDist)
            {
                bestDist = dist;
                matchedSide = side;
            }
        }

        if (matchedSide is not { } anchorSide)
            return false;

        var pressedOutput = TryGetPressedOutputPort(e.Source as Visual);
        var explicitPortName = pressedOutput is not null
            && selectedNode.OutputPorts.Count > 1
            && !string.Equals(pressedOutput.Name, "Next", StringComparison.Ordinal)
            ? pressedOutput.Name
            : null;

        var sourcePoint = selectedNode.GetAnchorPoint(anchorSide);
        _pendingAnchorConnect = new PendingAnchorConnect
        {
            SourceNode = selectedNode,
            SourceAnchor = anchorSide,
            SourcePoint = sourcePoint,
            ExplicitPortName = explicitPortName,
            Pointer = e.Pointer,
        };

        SetAllNodesShowAnchorPoints(document, true);
        e.Pointer.Capture(Editor);
        UpdateDragPreview(sourcePoint, local);
        e.Handled = true;
        return true;
    }

    private static PortViewModel? TryGetPressedOutputPort(Visual? visual)
    {
        while (visual is not null)
        {
            if (visual is Nodify.Avalonia.Connections.Connector { DataContext: PortViewModel { IsInput: false } port })
                return port;
            visual = visual.GetVisualParent();
        }
        return null;
    }

    private bool TryHandleConnectionPress(GraphDocumentViewModel document, Point local, PointerPressedEventArgs e)
    {
        TransitionViewModel? bestTransition = null;
        IReadOnlyList<Point>? bestPath = null;
        var bestSegIndex = -1;
        var bestDist = ConnectionHitTolerancePx;

        foreach (var transition in document.Transitions)
        {
            var path = RoutedStepConnection.ComputeWaypoints(transition, document.Nodes);
            for (var i = 0; i < path.Count - 1; i++)
            {
                var dist = RoutedStepConnection.DistancePointToSegment(local, path[i], path[i + 1]);
                if (dist <= bestDist)
                {
                    bestDist = dist;
                    bestTransition = transition;
                    bestPath = path;
                    bestSegIndex = i;
                }
            }
        }

        if (bestTransition is null || bestPath is null || bestSegIndex < 0)
            return false;

        document.SelectedNode = null;
        document.SelectedTransition = bestTransition;

        // Bezier curves are adjusted via their C1/C2 control handles rather than orthogonal segment dragging.
        if (bestTransition.CurveStyle == ConnectionCurveStyle.Bezier)
        {
            e.Handled = true;
            return true;
        }

        // Double-click inserts a new waypoint on the clicked segment
        if (e.ClickCount == 2)
        {
            var interior = ExtractInteriorWaypoints(bestPath);
            var insertIdx = Math.Clamp(bestSegIndex, 0, interior.Count);
            interior.Insert(insertIdx, new RoutePoint(local.X, local.Y));
            document.SetTransitionWaypoints(bestTransition, interior);
            e.Handled = true;
            return true;
        }

        // Single-click begins a segment drag candidate
        var working = PrepareDraggableWaypoints(bestPath, bestSegIndex, out var wpStart, out var wpEnd, out var isHorizontal);
        _pendingSegmentDrag = new PendingSegmentDrag
        {
            Transition = bestTransition,
            OriginalWaypoints = bestTransition.Waypoints?.ToList(),
            WorkingWaypoints = working,
            WaypointStartIndex = wpStart,
            WaypointEndIndex = wpEnd,
            IsHorizontal = isHorizontal,
            DragStart = local,
            Pointer = e.Pointer,
        };
        e.Handled = true;
        return true;
    }

    private static List<RoutePoint> ExtractInteriorWaypoints(IReadOnlyList<Point> fullPath)
    {
        var list = new List<RoutePoint>();
        for (var i = 1; i < fullPath.Count - 1; i++)
            list.Add(new RoutePoint(fullPath[i].X, fullPath[i].Y));
        return list;
    }

    private static List<RoutePoint> PrepareDraggableWaypoints(
        IReadOnlyList<Point> fullPath,
        int segIndex,
        out int wpStart,
        out int wpEnd,
        out bool isHorizontal)
    {
        var a = fullPath[segIndex];
        var b = fullPath[segIndex + 1];
        isHorizontal = Math.Abs(b.X - a.X) >= Math.Abs(b.Y - a.Y);

        // Straight 2-point line: promote to 4-point orthogonal bend so it can be dragged immediately
        if (fullPath.Count == 2)
        {
            if (isHorizontal)
            {
                var midX = (a.X + b.X) / 2;
                wpStart = 0;
                wpEnd = 1;
                isHorizontal = false;
                return [new RoutePoint(midX, a.Y), new RoutePoint(midX, b.Y)];
            }
            else
            {
                var midY = (a.Y + b.Y) / 2;
                wpStart = 0;
                wpEnd = 1;
                isHorizontal = true;
                return [new RoutePoint(a.X, midY), new RoutePoint(b.X, midY)];
            }
        }

        var interior = ExtractInteriorWaypoints(fullPath);

        // Interior segment: connects interior[segIndex - 1] and interior[segIndex]
        if (segIndex > 0 && segIndex < fullPath.Count - 2)
        {
            wpStart = segIndex - 1;
            wpEnd = segIndex;
            return interior;
        }

        // Clicked first or last stub segment: drag the adjacent single interior waypoint
        var idx = segIndex == 0 ? 0 : interior.Count - 1;
        wpStart = idx;
        wpEnd = idx;
        return interior;
    }

    private void OnCanvasPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_isHandPanning && ReferenceEquals(_handPanPointer, e.Pointer))
        {
            var delta = e.GetPosition(Editor) - _handPanStartScreen;
            var zoom = Math.Max(0.1, Editor.ViewportZoom);
            Editor.ViewportLocation = _handPanStartViewport - new Vector(delta.X / zoom, delta.Y / zoom);
            e.Handled = true;
            return;
        }

        if (GraphDocument is not { EditorMode: EditorMode.Design } document)
            return;

        if (_pendingBezierHandleDrag is { } bezier && ReferenceEquals(bezier.Pointer, e.Pointer))
        {
            var local = Editor.GetLocationInsideEditor(e);
            var c1 = bezier.DraggingFirstControl ? local : bezier.FixedControl;
            var c2 = bezier.DraggingFirstControl ? bezier.FixedControl : local;
            bezier.Transition.Waypoints = [new RoutePoint(c1.X, c1.Y), new RoutePoint(c2.X, c2.Y)];
            e.Handled = true;
            return;
        }

        if (_pendingRewire is { } rewire && ReferenceEquals(rewire.Pointer, e.Pointer))
        {
            var local = Editor.GetLocationInsideEditor(e);
            var drop = ResolveRewireDropTarget(document, local);
            foreach (var node in document.Nodes)
                node.HighlightedAnchor = ReferenceEquals(node, drop.Node) ? drop.Anchor : null;

            var endEditor = drop.Node is not null && drop.Anchor is { } a
                ? drop.Node.GetAnchorPoint(a)
                : local;
            UpdateDragPreview(rewire.FixedPoint, endEditor);
            e.Handled = true;
            return;
        }

        if (_pendingAnchorConnect is { } anchorConnect && ReferenceEquals(anchorConnect.Pointer, e.Pointer))
        {
            var local = Editor.GetLocationInsideEditor(e);
            var drop = ResolveRewireDropTarget(document, local);
            var targetNode = ReferenceEquals(drop.Node, anchorConnect.SourceNode) ? null : drop.Node;
            var targetAnchor = targetNode is not null ? drop.Anchor : null;
            foreach (var node in document.Nodes)
                node.HighlightedAnchor = ReferenceEquals(node, targetNode) ? targetAnchor : null;

            var endEditor = targetNode is not null && targetAnchor is { } a
                ? targetNode.GetAnchorPoint(a)
                : local;
            UpdateDragPreview(anchorConnect.SourcePoint, endEditor);
            e.Handled = true;
            return;
        }

        if (_pendingSegmentDrag is { } seg && ReferenceEquals(seg.Pointer, e.Pointer))
        {
            var local = Editor.GetLocationInsideEditor(e);
            var dx = local.X - seg.DragStart.X;
            var dy = local.Y - seg.DragStart.Y;
            if (!seg.Active && Math.Abs(dx) < SegmentDragThresholdPx && Math.Abs(dy) < SegmentDragThresholdPx)
                return;

            seg.Active = true;
            var updated = new List<RoutePoint>(seg.WorkingWaypoints);
            for (var i = seg.WaypointStartIndex; i <= seg.WaypointEndIndex; i++)
            {
                var orig = seg.WorkingWaypoints[i];
                updated[i] = seg.IsHorizontal
                    ? new RoutePoint(orig.X, orig.Y + dy)
                    : new RoutePoint(orig.X + dx, orig.Y);
            }

            seg.Transition.Waypoints = updated;
            e.Handled = true;
        }
    }

    private void OnCanvasPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_isHandPanning && ReferenceEquals(_handPanPointer, e.Pointer))
        {
            _isHandPanning = false;
            _handPanPointer = null;
            e.Pointer.Capture(null);
            e.Handled = true;
            return;
        }

        if (_pendingBezierHandleDrag is { } bezier && ReferenceEquals(bezier.Pointer, e.Pointer))
        {
            _pendingBezierHandleDrag = null;
            e.Handled = true;

            if (GraphDocument is { EditorMode: EditorMode.Design } doc)
            {
                var finalControls = bezier.Transition.Waypoints?.ToList();
                bezier.Transition.Waypoints = bezier.OriginalWaypoints;
                doc.SetTransitionWaypoints(bezier.Transition, finalControls);
            }
            return;
        }

        if (_pendingSegmentDrag is { } seg && ReferenceEquals(seg.Pointer, e.Pointer))
        {
            _pendingSegmentDrag = null;
            e.Handled = true;

            if (seg.Active && GraphDocument is { EditorMode: EditorMode.Design } doc)
            {
                var finalWaypoints = seg.Transition.Waypoints?.ToList();
                seg.Transition.Waypoints = seg.OriginalWaypoints;
                doc.SetTransitionWaypoints(seg.Transition, finalWaypoints);
            }
            return;
        }

        if (_pendingAnchorConnect is { } anchorConnect && ReferenceEquals(anchorConnect.Pointer, e.Pointer))
        {
            _pendingAnchorConnect = null;
            e.Pointer.Capture(null);
            HideDragPreview();
            e.Handled = true;

            if (GraphDocument is not { EditorMode: EditorMode.Design } doc)
                return;

            if (e.InitialPressMouseButton == MouseButton.Left)
            {
                var local = Editor.GetLocationInsideEditor(e);
                var drop = ResolveRewireDropTarget(doc, local);
                if (drop.Node is not null && !ReferenceEquals(drop.Node, anchorConnect.SourceNode))
                {
                    if (anchorConnect.ExplicitPortName is not null)
                    {
                        if (doc.AddTransition(anchorConnect.SourceNode, drop.Node, anchorConnect.ExplicitPortName, anchorConnect.SourceAnchor, drop.Anchor))
                        {
                            doc.SelectedNode = null;
                            doc.SelectedTransition = doc.Transitions[^1];
                        }
                    }
                    else
                    {
                        doc.AddTransitionFromAnchor(anchorConnect.SourceNode, drop.Node, anchorConnect.SourceAnchor, drop.Anchor);
                    }
                }
            }

            doc.SyncSelectedNodeAnchorPoints();
            return;
        }

        if (_pendingRewire is not { } pending || !ReferenceEquals(pending.Pointer, e.Pointer))
            return;

        _pendingRewire = null;
        e.Pointer.Capture(null);
        HideDragPreview();
        e.Handled = true;

        if (GraphDocument is not { EditorMode: EditorMode.Design } document)
            return;

        if (e.InitialPressMouseButton == MouseButton.Left)
        {
            var local = Editor.GetLocationInsideEditor(e);
            var drop = ResolveRewireDropTarget(document, local);
            if (drop.Node is not null)
            {
                if (pending.DraggingSource)
                    document.RewireTransition(pending.Transition, drop.Node, drop.Port?.Name, null, sourceAnchor: drop.Anchor);
                else
                    document.RewireTransition(pending.Transition, null, null, drop.Node, targetAnchor: drop.Anchor);
            }
        }

        document.SyncSelectedNodeAnchorPoints();
    }

    private Point EditorToScreen(Point editorPoint)
    {
        if (Editor.ViewportTransform is { } transform)
            return transform.Value.Transform(editorPoint);

        var zoom = Editor.ViewportZoom;
        return new Point(
            (editorPoint.X - Editor.ViewportLocation.X) * zoom,
            (editorPoint.Y - Editor.ViewportLocation.Y) * zoom);
    }

    private void UpdateDragPreview(Point startEditor, Point endEditor)
    {
        var startScreen = EditorToScreen(startEditor);
        var endScreen = EditorToScreen(endEditor);
        DragPreviewLine.StartPoint = startScreen;
        DragPreviewLine.EndPoint = endScreen;
        Canvas.SetLeft(DragPreviewEndDot, endScreen.X - 5);
        Canvas.SetTop(DragPreviewEndDot, endScreen.Y - 5);
        DragPreviewCanvas.IsVisible = true;
    }

    private void HideDragPreview() =>
        DragPreviewCanvas.IsVisible = false;

    private static void SetAllNodesShowAnchorPoints(GraphDocumentViewModel document, bool visible)
    {
        foreach (var node in document.Nodes)
        {
            node.ShowAnchorPoints = visible;
            if (!visible)
                node.HighlightedAnchor = null;
        }
    }

    internal static (NodeViewModel? Node, AnchorSide? Anchor) FindNearestNodeAnchor(
        IReadOnlyList<NodeViewModel> nodes,
        Point editorPoint,
        double snapRadius = 24.0)
    {
        NodeViewModel? bestNode = null;
        AnchorSide? bestAnchor = null;
        var bestDist = double.MaxValue;

        foreach (var node in nodes)
        {
            var rect = new Rect(node.Location, new Size(node.NodeWidth, node.NodeHeight)).Inflate(snapRadius);
            if (!rect.Contains(editorPoint))
                continue;

            foreach (var side in AllAnchorSides)
            {
                var pt = node.GetAnchorPoint(side);
                var dist = Vector.Distance(editorPoint, pt);
                if (dist < bestDist)
                {
                    bestDist = dist;
                    bestNode = node;
                    bestAnchor = side;
                }
            }
        }

        return (bestNode, bestAnchor);
    }

    private (NodeViewModel? Node, PortViewModel? Port, AnchorSide? Anchor) ResolveRewireDropTarget(
        GraphDocumentViewModel document,
        Point editorPoint)
    {
        var (anchorNode, anchorSide) = FindNearestNodeAnchor(document.Nodes, editorPoint);
        if (anchorNode is not null && anchorSide is not null)
        {
            // Also check if the point is directly on a named output port
            PortViewModel? matchedPort = null;
            foreach (var port in anchorNode.OutputPorts)
            {
                if (Vector.Distance(editorPoint, port.Anchor) <= RewireHandleRadiusPx)
                {
                    matchedPort = port;
                    break;
                }
            }
            return (anchorNode, matchedPort, anchorSide);
        }

        var container = Editor.ItemContainers.FirstOrDefault(c =>
            c.ActualSize.Width > 0 && c.ActualSize.Height > 0
            && new Rect(c.Location, c.ActualSize).Contains(editorPoint));
        return (container?.DataContext as NodeViewModel, null, null);
    }

    private static bool WithinHandleRadius(Point a, Point b) =>
        Math.Abs(a.X - b.X) <= RewireHandleRadiusPx && Math.Abs(a.Y - b.Y) <= RewireHandleRadiusPx;
}
