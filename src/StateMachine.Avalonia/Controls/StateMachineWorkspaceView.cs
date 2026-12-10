using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using StateMachine.Avalonia.ViewModels;
using StateMachine.Core;

namespace StateMachine.Avalonia.Controls;

public partial class StateMachineWorkspaceView : UserControl
{
    public event EventHandler<OpenCodeRequestedEventArgs>? OpenCodeRequested;

    public StateMachineWorkspaceView()
    {
        InitializeComponent();
    }

    private StateMachineWorkspaceViewModel? Workspace => DataContext as StateMachineWorkspaceViewModel;

    private void OnSubMachineRequested(object? sender, OpenSubMachineRequestedEventArgs e) =>
        Workspace?.OpenSubMachineSide(e.SubMachineRef);

    private void OnOpenCodeRequested(object? sender, OpenCodeRequestedEventArgs e)
    {
        Workspace?.NotifyOpenCodeRequested(e.MachineName, e.NodeId);
        OpenCodeRequested?.Invoke(this, e);
    }

    private void OnAddNodeClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag } || Workspace?.ActiveDocument is not { } document)
            return;
        if (Enum.TryParse<NodeKind>(tag, out var kind))
            document.AddNode(kind);
    }

    private void OnCloseTabClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: GraphDocumentViewModel document })
            return;
        var pane = ((Control)sender).GetVisualAncestors().OfType<ListBox>().FirstOrDefault()?.DataContext
            as WorkspacePaneViewModel;
        pane?.CloseTab(document);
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