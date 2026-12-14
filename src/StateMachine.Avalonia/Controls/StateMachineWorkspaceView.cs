using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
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
    internal Func<GraphDocumentViewModel, Task<UnsavedChangesChoice>>? ConfirmUnsavedChangesAsync { get; set; }

    public StateMachineWorkspaceView()
    {
        InitializeComponent();
        DockHost.DataTemplates.Add(WorkspaceDockFactory.CreateDocumentTemplate());
        DataContextChanged += OnDataContextChanged;
        AddHandler(KeyDownEvent, OnWorkspaceKeyDown, RoutingStrategies.Bubble, handledEventsToo: false);
        MachineTreeList.AddHandler(InputElement.PointerPressedEvent, OnTreeItemDoublePress, RoutingStrategies.Tunnel, handledEventsToo: true);
        MachineTreeList.AddHandler(InputElement.KeyDownEvent, OnTreeListKeyDown, RoutingStrategies.Bubble, handledEventsToo: false);
        MachineTreeList.AddHandler(InputElement.LostFocusEvent, OnTreeItemLostFocus, RoutingStrategies.Bubble, handledEventsToo: false);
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
            _attachedWorkspace.ConfirmCloseDirtyDocumentAsync = null;
            _attachedWorkspace.SaveDocumentAsyncHandler = null;
        }

        _attachedWorkspace = next;

        if (next is not null)
        {
            next.PropertyChanged += OnWorkspacePropertyChanged;
            next.OpenCodeRequested += OnWorkspaceOpenCodeRequested;
            next.ConfirmCloseDirtyDocumentAsync = doc => ConfirmUnsavedChangesAsync is not null
                ? ConfirmUnsavedChangesAsync(doc)
                : ShowUnsavedChangesDialogAsync(doc);
            next.SaveDocumentAsyncHandler = doc => SaveDocumentAsync(doc, saveAs: false);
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
        else if (e.PropertyName is nameof(StateMachineWorkspaceViewModel.EditorMode)
                 or nameof(StateMachineWorkspaceViewModel.IsReadOnlyMonitor))
            CancelTreeRenames();
    }

    // ------------------------------------------------------------
    // Machine tree inline rename (Design mode only)
    // ------------------------------------------------------------

    private void OnTreeItemDoublePress(object? sender, PointerPressedEventArgs e)
    {
        // Avalonia 僅在元素掛了 Tap 手勢辨識器時才拋 DoubleTapped；滑鼠雙擊可靠來源是指針的 ClickCount。
        if (e.ClickCount < 2 || !e.GetCurrentPoint(MachineTreeList).Properties.IsLeftButtonPressed)
            return;

        if (e.Source is not Visual source)
            return;

        if (source.FindAncestorOfType<TextBox>(includeSelf: true) is not null)
            return;

        if (source.FindAncestorOfType<Button>(includeSelf: true) is not { } button || !button.Classes.Contains("treeRow"))
            return;

        if (FindTreeItem(source) is not { } item || item.IsEditing)
            return;

        if (BeginTreeRename(item))
            e.Handled = true;
    }

    private void OnTreeListKeyDown(object? sender, KeyEventArgs e)
    {
        if (FindTreeItem(e.Source as Visual) is not { } item)
            return;

        if (e.Key == Key.F2 && !item.IsEditing)
        {
            if (BeginTreeRename(item))
                e.Handled = true;
            return;
        }

        if (!item.IsEditing)
            return;

        switch (e.Key)
        {
            case Key.Enter:
                TryCommitTreeRename(item);
                e.Handled = true;
                break;
            case Key.Escape:
                // 先退編輯讓輸入框隱藏並移開焦點，避免隨後的 LostFocus 誤提交。
                item.CancelRename();
                if (Workspace is { } workspace)
                    workspace.DocumentOperationError = null;
                e.Handled = true;
                break;
        }
    }

    private void OnTreeItemLostFocus(object? sender, FocusChangedEventArgs e)
    {
        // 僅處理編輯框本身的失焦：進入編輯時隱藏原列按鈕也會觸發 LostFocus，不能誤判為提交。
        if ((e.Source as Visual)?.FindAncestorOfType<TextBox>(includeSelf: true) is null)
            return;

        if (FindTreeItem(e.Source as Visual) is not { } item || !item.IsEditing)
            return;

        if (!TryCommitTreeRename(item))
        {
            item.CancelRename();
            if (Workspace is { } workspace)
                workspace.DocumentOperationError = null;
        }
    }

    private void OnTreeItemContextMenuOpening(object? sender, CancelEventArgs e)
    {
        if (Workspace is not { IsDesignMode: true, IsReadOnlyMonitor: false })
        {
            e.Cancel = true;
            return;
        }

        if (sender is ContextMenu menu
            && (menu.DataContext ?? menu.PlacementTarget?.DataContext) is MachineTreeItemViewModel item
            && (item.Document is null || item.IsEditing))
            e.Cancel = true;
    }

    private void OnTreeItemRenameMenuClick(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem menuItem
            && (menuItem.DataContext ?? (menuItem.Parent as ContextMenu)?.PlacementTarget?.DataContext) is MachineTreeItemViewModel item)
            BeginTreeRename(item);
    }

    private bool BeginTreeRename(MachineTreeItemViewModel item)
    {
        if (item.IsEditing)
            return false;

        if (Workspace is not { } workspace
            || !workspace.IsDesignMode
            || workspace.IsReadOnlyMonitor
            || item.Document is null)
            return false;

        foreach (var other in workspace.TreeItems)
        {
            if (!ReferenceEquals(other, item) && other.IsEditing)
                other.CancelRename();
        }

        item.BeginRename();

        // 等模板完成 IsVisible 更新後再聚焦。
        Dispatcher.UIThread.Post(() =>
        {
            if (item.IsEditing && FindTreeRenameBox(item) is { } box)
            {
                box.Focus();
                box.SelectAll();
            }
        }, DispatcherPriority.Input);

        return true;
    }

    private bool TryCommitTreeRename(MachineTreeItemViewModel item)
    {
        if (!item.IsEditing || Workspace is not { } workspace)
            return false;

        if (workspace.RenameDocument(item.Document, item.RenameDraft) || workspace.DocumentOperationError is null)
        {
            item.CancelRename();
            return true;
        }

        return false;
    }

    private void CancelTreeRenames()
    {
        if (_attachedWorkspace is not { } workspace)
            return;

        foreach (var item in workspace.TreeItems)
        {
            if (item.IsEditing)
                item.CancelRename();
        }
    }

    private static MachineTreeItemViewModel? FindTreeItem(Visual? source)
    {
        for (var node = source; node is not null; node = node.GetVisualParent())
        {
            if (node.DataContext is MachineTreeItemViewModel item)
                return item;
        }
        return null;
    }

    private TextBox? FindTreeRenameBox(MachineTreeItemViewModel item) =>
        MachineTreeList.GetVisualDescendants()
            .OfType<TextBox>()
            .FirstOrDefault(box => ReferenceEquals(box.DataContext, item));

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

    public async Task<bool> ConfirmCloseAllDirtyDocumentsAsync()
    {
        if (Workspace is not { } workspace)
            return true;

        foreach (var doc in workspace.Documents.Where(d => d.IsDirty).ToList())
        {
            var choice = ConfirmUnsavedChangesAsync is not null
                ? await ConfirmUnsavedChangesAsync(doc)
                : await ShowUnsavedChangesDialogAsync(doc);

            if (choice == UnsavedChangesChoice.Cancel)
                return false;

            if (choice == UnsavedChangesChoice.Save && !await SaveDocumentAsync(doc, saveAs: false))
                return false;
        }

        return true;
    }

    private async Task<UnsavedChangesChoice> ShowUnsavedChangesDialogAsync(GraphDocumentViewModel document)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner)
            return UnsavedChangesChoice.Discard;

        var dialog = new Window
        {
            Title = "未儲存的變更",
            CanResize = false,
            SizeToContent = SizeToContent.WidthAndHeight,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            MinWidth = 360,
        };

        var cancelButton = new Button
        {
            Content = "取消",
            IsCancel = true,
            MinWidth = 76,
        };
        cancelButton.Click += (_, _) => dialog.Close(UnsavedChangesChoice.Cancel);

        var discardButton = new Button
        {
            Content = "不儲存",
            MinWidth = 76,
        };
        discardButton.Click += (_, _) => dialog.Close(UnsavedChangesChoice.Discard);

        var saveButton = new Button
        {
            Content = "儲存",
            MinWidth = 76,
        };
        AutomationProperties.SetName(saveButton, "儲存未儲存變更");
        saveButton.Click += (_, _) => dialog.Close(UnsavedChangesChoice.Save);

        dialog.Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 16,
            Children =
            {
                new TextBlock
                {
                    Text = $"流程圖「{document.Name}」有未儲存的變更，是否要儲存？",
                    TextWrapping = TextWrapping.Wrap,
                },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 8,
                    Children = { cancelButton, discardButton, saveButton },
                },
            },
        };

        return await dialog.ShowDialog<UnsavedChangesChoice>(owner);
    }

    private async Task SaveActiveDocumentAsync(bool saveAs)
    {
        if (Workspace?.ActiveDocument is not { } document)
            return;

        await SaveDocumentAsync(document, saveAs);
    }

    public async Task<bool> SaveDocumentAsync(GraphDocumentViewModel document, bool saveAs)
    {
        if (Workspace is not { } workspace)
            return false;

        if (!saveAs && !string.IsNullOrWhiteSpace(document.SourceFilePath))
            return TrySaveDocumentToFile(document, document.SourceFilePath);

        var provider = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (provider is null)
            return false;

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
            return false;
        }

        if (file is null)
            return false;

        return TrySaveDocumentToFile(document, file.Path.LocalPath);
    }

    private bool TrySaveDocumentToFile(GraphDocumentViewModel document, string path)
    {
        try
        {
            document.SaveToFile(path);
            if (Workspace is not null)
                Workspace.DocumentOperationError = null;
            return true;
        }
        catch (Exception ex)
        {
            if (Workspace is not null)
                Workspace.DocumentOperationError = $"儲存失敗：{ex.Message}";
            return false;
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
