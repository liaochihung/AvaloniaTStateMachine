namespace StateMachine.Avalonia.ViewModels;

public enum EditorMode
{
    Monitor,
    Design,
}

public enum WorkspaceLayoutMode
{
    Single,
    SplitHorizontal,
    SplitVertical,
    ThreePane,
}

public enum SemanticTone
{
    Normal,
    Positive,
    Negative,
}

public enum UnsavedChangesChoice
{
    Save,
    Discard,
    Cancel,
}

public static class SemanticToneExtensions
{
    private static readonly HashSet<string> PositiveNames =
        new(StringComparer.OrdinalIgnoreCase) { "True", "Ok", "Done" };

    private static readonly HashSet<string> NegativeNames =
        new(StringComparer.OrdinalIgnoreCase) { "False", "Reject", "Timeout", "Fault" };

    public static SemanticTone FromPortName(string? portName) =>
        portName is not null && PositiveNames.Contains(portName) ? SemanticTone.Positive
        : portName is not null && NegativeNames.Contains(portName) ? SemanticTone.Negative
        : SemanticTone.Normal;
}