using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using StateMachine.Avalonia.Docking;
using StateMachine.Avalonia.ViewModels;
using StateMachine.Core;

namespace StateMachine.Avalonia.Controls;

public partial class StateMachineWorkspaceView : UserControl
{
    private StateMachineWorkspaceViewModel? _attachedWorkspace;

    public event EventHandler<OpenCodeRequestedEventArgs>? OpenCodeRequested;

    public StateMachineWorkspaceView()
    {
        InitializeComponent();
        DockHost.DataTemplates.Add(WorkspaceDockFactory.CreateDocumentTemplate());
        DataContextChanged += OnDataContextChanged;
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
        if (sender is not Button { Tag: string tag } || Workspace?.ActiveDocument is not { } document)
            return;
        if (Enum.TryParse<NodeKind>(tag, out var kind))
            document.AddNode(kind);
    }

    private async void OnSaveJsonClick(object? sender, RoutedEventArgs e)
    {
        if (Workspace?.ActiveDocument is not { } document)
            return;

        var provider = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (provider is null)
            return;
        var file = await provider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            SuggestedFileName = $"{document.Name}.sm.json",
            DefaultExtension = ".sm.json",
            FileTypeChoices =
            [
                new FilePickerFileType("State Machine JSON") { Patterns = ["*.sm.json"] },
            ],
        });
        if (file is not null)
            document.SaveToFile(file.Path.LocalPath);
    }
}
