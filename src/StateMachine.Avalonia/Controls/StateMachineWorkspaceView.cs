using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using StateMachine.Avalonia.Docking;
using StateMachine.Avalonia.ViewModels;
using StateMachine.Core;

namespace StateMachine.Avalonia.Controls;

public partial class StateMachineWorkspaceView : UserControl
{
    private StateMachineWorkspaceViewModel? _attachedWorkspace;
    private static readonly DataFormat<string> NodeKindFormat =
        DataFormat.CreateStringApplicationFormat("nodify-node-kind");
    private Point _toolboxDragStart;
    private string? _toolboxDragKind;
    private bool _toolboxDragInitiated;
    private PointerPressedEventArgs? _toolboxDragStartPressedArgs;

    public event EventHandler<OpenCodeRequestedEventArgs>? OpenCodeRequested;

    internal Func<GraphDocumentViewModel, Task<bool>>? ConfirmDeleteDocumentAsync { get; set; }

    public StateMachineWorkspaceView()
    {
        InitializeComponent();
        DockHost.DataTemplates.Add(WorkspaceDockFactory.CreateDocumentTemplate());
        DataContextChanged += OnDataContextChanged;
        AddHandler(KeyDownEvent, OnWorkspaceKeyDown, RoutingStrategies.Bubble, handledEventsToo: false);
        ToolboxPanel.AddHandler(PointerPressedEvent, OnToolboxButtonPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        ToolboxPanel.AddHandler(PointerMovedEvent, OnToolboxButtonPointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        ToolboxPanel.AddHandler(PointerReleasedEvent, OnToolboxButtonPointerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    private StateMachineWorkspaceViewModel? Workspace => DataContext as StateMachineWorkspaceViewModel;

    private void OnDataContextChanged(object? sender, EventArgs e) => AttachWorkspace(Workspace);

    private void AttachWorkspace(StateMachineWorkspaceViewModel? next)
    {
        if (ReferenceEquals(_attachedWorkspace, next))
            return;

        if (_attachedWorkspace is not null)
        {
            _attachedWorkspace.PropertyChanged -= OnWorkspacePropertyChanged;
            _attachedWorkspace.OpenCodeRequested -= OnWorkspaceOpenCodeRequested;
        }

        _attachedWorkspace = next;

        if (next is not null)
        {
            next.PropertyChanged += OnWorkspacePropertyChanged;
            next.OpenCodeRequested += OnWorkspaceOpenCodeRequested;
            DockHost.Factory = next.DockFactory;
            DockHost.Layout = next.DockLayout;
        }
        else
        {
            DockHost.Layout = null;
            DockHost.Factory = null;
        }
    }

    private void OnWorkspacePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(StateMachineWorkspaceViewModel.DockLayout) && _attachedWorkspace is not null)
            DockHost.Layout = _attachedWorkspace.DockLayout;
    }

    private void OnWorkspaceOpenCodeRequested(object? sender, OpenCodeRequestedEventArgs e) =>
        OpenCodeRequested?.Invoke(this, e);

    private void OnAddNodeClick(object? sender, RoutedEventArgs e)
    {
        if (_toolboxDragInitiated)
        {
            _toolboxDragInitiated = false;
            e.Handled = true;
            return;
        }
        if (sender is not Button { Tag: string tag } || Workspace?.ActiveDocument is not { } document)
            return;
        if (Enum.TryParse<NodeKind>(tag, out var kind))
            document.AddNode(kind);
    }

    private void OnToolboxButtonPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(ToolboxPanel).Properties.IsLeftButtonPressed)
            return;

        var button = (e.Source as Visual)?.FindAncestorOfType<Button>(includeSelf: true);
        if (button is { Tag: string tag })
        {
            _toolboxDragStart = e.GetCurrentPoint(ToolboxPanel).Position;
            _toolboxDragKind = tag;
            _toolboxDragInitiated = false;
            _toolboxDragStartPressedArgs = e;
        }
    }

    private async void OnToolboxButtonPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_toolboxDragKind is null || _toolboxDragInitiated)
            return;
        if (!e.GetCurrentPoint(ToolboxPanel).Properties.IsLeftButtonPressed)
        {
            _toolboxDragKind = null;
            _toolboxDragStartPressedArgs = null;
            return;
        }

        var pos = e.GetCurrentPoint(ToolboxPanel).Position;
        var delta = pos - _toolboxDragStart;
        if (Math.Abs(delta.X) < 4 && Math.Abs(delta.Y) < 4)
            return;

        _toolboxDragInitiated = true;
        var kindString = _toolboxDragKind;
        _toolboxDragKind = null;

        var data = new DataTransfer();
        var item = new DataTransferItem();
        item.Set(NodeKindFormat, kindString);
        item.SetText(kindString);
        data.Add(item);

        if (_toolboxDragStartPressedArgs is { } pressedArgs)
        {
            _toolboxDragStartPressedArgs = null;
            e.Pointer.Capture(null);
            await DragDrop.DoDragDropAsync(pressedArgs, data, DragDropEffects.Copy);
        }
    }

    private void OnToolboxButtonPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        _toolboxDragKind = null;
        _toolboxDragStartPressedArgs = null;
    }

    private async void OnSaveJsonClick(object? sender, RoutedEventArgs e) => await SaveActiveDocumentAsync(saveAs: false);

    private async void OnSaveDocumentClick(object? sender, RoutedEventArgs e) => await SaveActiveDocumentAsync(saveAs: false);

    private async void OnSaveDocumentAsClick(object? sender, RoutedEventArgs e) => await SaveActiveDocumentAsync(saveAs: true);

    private async void OnDeleteDocumentClick(object? sender, RoutedEventArgs e)
    {
        if (Workspace is not { } workspace ||
            workspace.IsReadOnlyMonitor ||
            !workspace.IsDesignMode ||
            workspace.ActiveDocument is not { } document)
        {
            return;
        }

        var confirmed = ConfirmDeleteDocumentAsync is not null
            ? await ConfirmDeleteDocumentAsync(document)
            : await ShowDeleteConfirmationDialogAsync(document);

        if (confirmed)
            workspace.RemoveDocument(document);
    }

    private async Task<bool> ShowDeleteConfirmationDialogAsync(GraphDocumentViewModel document)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner)
            return false;

        var dialog = new Window
        {
            Title = "確認刪除流程圖",
            CanResize = false,
            SizeToContent = SizeToContent.WidthAndHeight,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            MinWidth = 340,
        };

        var cancelButton = new Button
        {
            Content = "取消",
            IsCancel = true,
            MinWidth = 76,
        };
        cancelButton.Click += (_, _) => dialog.Close(false);

        var confirmButton = new Button
        {
            Content = "刪除",
            MinWidth = 76,
        };
        AutomationProperties.SetName(confirmButton, "確認刪除");
        confirmButton.Click += (_, _) => dialog.Close(true);

        dialog.Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 16,
            Children =
            {
                new TextBlock
                {
                    Text = $"確定要刪除流程圖「{document.Name}」嗎？",
                    TextWrapping = TextWrapping.Wrap,
                },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 8,
                    Children = { cancelButton, confirmButton },
                },
            },
        };

        return await dialog.ShowDialog<bool>(owner);
    }

    private async void OnOpenDocumentClick(object? sender, RoutedEventArgs e)
    {
        if (Workspace is not { } workspace)
            return;

        var provider = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (provider is null)
            return;

        try
        {
            var files = await provider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType("State Machine JSON") { Patterns = ["*.sm.json"] },
                ],
            });
            if (files.Count > 0)
                workspace.OpenDocumentFromFile(files[0].Path.LocalPath);
        }
        catch (Exception ex)
        {
            workspace.DocumentOperationError = $"無法開啟檔案對話框：{ex.Message}";
        }
    }

    private void OnNodeSwatchClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string hex } || Workspace?.ActiveDocument is not { } document)
            return;

        document.SelectedNodeFillColor = hex;
        document.SelectedNodeBorderColor = hex;
    }

    private async Task SaveActiveDocumentAsync(bool saveAs)
    {
        if (Workspace is not { } workspace || workspace.ActiveDocument is not { } document)
            return;

        if (!saveAs && !string.IsNullOrWhiteSpace(document.SourceFilePath))
        {
            TrySaveDocumentToFile(document, document.SourceFilePath);
            return;
        }

        var provider = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (provider is null)
            return;

        IStorageFile? file;
        try
        {
            file = await provider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                SuggestedFileName = $"{document.Name}.sm.json",
                DefaultExtension = ".sm.json",
                FileTypeChoices =
                [
                    new FilePickerFileType("State Machine JSON") { Patterns = ["*.sm.json"] },
                ],
            });
        }
        catch (Exception ex)
        {
            workspace.DocumentOperationError = $"無法開啟存檔對話框：{ex.Message}";
            return;
        }

        if (file is null)
            return;

        TrySaveDocumentToFile(document, file.Path.LocalPath);
    }

    private void TrySaveDocumentToFile(GraphDocumentViewModel document, string path)
    {
        try
        {
            document.SaveToFile(path);
            if (Workspace is not null)
                Workspace.DocumentOperationError = null;
        }
        catch (Exception ex)
        {
            if (Workspace is not null)
                Workspace.DocumentOperationError = $"儲存失敗：{ex.Message}";
        }
    }

    private async void OnWorkspaceKeyDown(object? sender, KeyEventArgs e)
    {
        if (Workspace is not { } workspace)
            return;

        if (e.Key == Key.F10 && workspace.SingleStepCommand.CanExecute(null))
        {
            workspace.SingleStepCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (!e.KeyModifiers.HasFlag(KeyModifiers.Control))
            return;

        if (e.Key == Key.S && workspace.IsDesignMode)
        {
            e.Handled = true;
            await SaveActiveDocumentAsync(saveAs: false);
            return;
        }

        if (e.Source is TextBox || workspace.ActiveDocument is not { } document || !workspace.IsDesignMode)
            return;

        if (e.Key == Key.Z && e.KeyModifiers.HasFlag(KeyModifiers.Shift) && document.RedoCommand.CanExecute(null))
        {
            document.RedoCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Z && document.UndoCommand.CanExecute(null))
        {
            document.UndoCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Y && document.RedoCommand.CanExecute(null))
        {
            document.RedoCommand.Execute(null);
            e.Handled = true;
        }
    }
}
