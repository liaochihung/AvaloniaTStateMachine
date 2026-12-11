using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace StateMachine.Avalonia.ViewModels;

public sealed partial class WorkspacePaneViewModel : ObservableObject
{
    public ObservableCollection<GraphDocumentViewModel> Tabs { get; } = [];

    [ObservableProperty]
    private GraphDocumentViewModel? _activeTab;

    public void OpenTab(GraphDocumentViewModel document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!Tabs.Contains(document))
            Tabs.Add(document);
        ActiveTab = document;
    }

    public void CloseTab(GraphDocumentViewModel document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var index = Tabs.IndexOf(document);
        if (index < 0)
            return;

        Tabs.RemoveAt(index);
        if (ReferenceEquals(ActiveTab, document))
            ActiveTab = Tabs.Count > 0 ? Tabs[Math.Min(index, Tabs.Count - 1)] : null;
    }

    public void SelectTab(GraphDocumentViewModel? document)
    {
        if (document is not null && Tabs.Contains(document))
            ActiveTab = document;
    }
}