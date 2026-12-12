using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Dock.Model.Controls;

namespace StateMachine.Avalonia.ViewModels;

public sealed partial class WorkspacePaneViewModel : ObservableObject
{
    private readonly StateMachineWorkspaceViewModel? _owner;
    private bool _syncingFromDock;

    internal IDocumentDock? Dock { get; }

    public ObservableCollection<GraphDocumentViewModel> Tabs { get; } = [];

    [ObservableProperty]
    private GraphDocumentViewModel? _activeTab;

    public WorkspacePaneViewModel()
    {
    }

    internal WorkspacePaneViewModel(StateMachineWorkspaceViewModel owner, IDocumentDock dock)
    {
        _owner = owner;
        Dock = dock;
    }

    partial void OnActiveTabChanged(GraphDocumentViewModel? value)
    {
        if (_syncingFromDock || _owner is null || Dock is null || value is null)
            return;

        _owner.SelectDocumentInPane(this, value);
    }

    public void OpenTab(GraphDocumentViewModel document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (_owner is not null && Dock is not null)
        {
            _owner.OpenDocumentInPane(this, document);
            return;
        }

        if (!Tabs.Contains(document))
            Tabs.Add(document);
        ActiveTab = document;
    }

    public void CloseTab(GraphDocumentViewModel document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (_owner is not null && Dock is not null)
        {
            _owner.CloseDocumentInPane(this, document);
            return;
        }

        var index = Tabs.IndexOf(document);
        if (index < 0)
            return;

        Tabs.RemoveAt(index);
        if (ReferenceEquals(ActiveTab, document))
            ActiveTab = Tabs.Count > 0 ? Tabs[Math.Min(index, Tabs.Count - 1)] : null;
    }

    public void SelectTab(GraphDocumentViewModel? document)
    {
        if (document is null || !Tabs.Contains(document))
            return;

        if (_owner is not null && Dock is not null)
        {
            _owner.SelectDocumentInPane(this, document);
            return;
        }

        ActiveTab = document;
    }

    internal void SyncFromDock(IReadOnlyList<GraphDocumentViewModel> documents, GraphDocumentViewModel? activeDocument)
    {
        _syncingFromDock = true;
        try
        {
            if (!Tabs.SequenceEqual(documents))
            {
                Tabs.Clear();
                foreach (var doc in documents)
                    Tabs.Add(doc);
            }

            ActiveTab = activeDocument;
        }
        finally
        {
            _syncingFromDock = false;
        }
    }
}
