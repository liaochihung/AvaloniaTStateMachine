using Dock.Model.Mvvm.Controls;
using StateMachine.Avalonia.ViewModels;

namespace StateMachine.Avalonia.Docking;

internal sealed class GraphDockDocument : Document
{
    private readonly Action<string?> _onOpenSubMachine;
    private readonly Action<string, string> _onOpenCode;

    public GraphDocumentViewModel Document { get; }

    public GraphDockDocument(
        GraphDocumentViewModel document,
        Action<string?> onOpenSubMachine,
        Action<string, string> onOpenCode)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(onOpenSubMachine);
        ArgumentNullException.ThrowIfNull(onOpenCode);

        Document = document;
        _onOpenSubMachine = onOpenSubMachine;
        _onOpenCode = onOpenCode;

        Id = document.Name;
        Title = document.DisplayTitle;
        CanClose = true;
        CanFloat = true;
        CanPin = false;
    }

    public void RequestOpenSubMachine(string? subMachineRef) => _onOpenSubMachine(subMachineRef);

    public void RequestOpenCode(string nodeId) => _onOpenCode(Document.Name, nodeId);
}
