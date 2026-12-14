namespace StateMachine.Core;

public enum MachineRunState
{
    Idle,
    Running,
    Paused,
    Completed,
    Faulted,
    Aborted,
}

public enum StepOutcomeKind
{
    Stay,
    Next,
    To,
    Fault,
}

public readonly record struct StepOutcome
{
    private StepOutcome(StepOutcomeKind kind, string? port, string? faultCode, string? faultMessage)
    {
        Kind = kind;
        Port = port;
        FaultCode = faultCode;
        FaultMessage = faultMessage;
    }

    public StepOutcomeKind Kind { get; }
    public string? Port { get; }
    public string? FaultCode { get; }
    public string? FaultMessage { get; }

    public static StepOutcome Stay { get; } = new(StepOutcomeKind.Stay, null, null, null);

    public static StepOutcome Next { get; } = new(StepOutcomeKind.Next, null, null, null);

    public static StepOutcome To(string port) =>
        new(StepOutcomeKind.To, port, null, null);

    public static StepOutcome Fault(string code, string message) =>
        new(StepOutcomeKind.Fault, null, code, message);
}

public readonly record struct StepContext(string MachineName, string NodeId, TimeSpan StepElapsed, bool IsStepOnce = false);

public readonly record struct DecisionContext(string MachineName, string NodeId);

public delegate StepOutcome StepHandler(StepContext context);

public delegate StateMachineInstance? SubMachineFactory(NodeDefinition node);

public delegate string DecisionEvaluator(DecisionContext context);

public sealed record MachineStepHandlers
{
    public IReadOnlyDictionary<string, StepHandler> Steps { get; init; } = new Dictionary<string, StepHandler>();

    public IReadOnlyDictionary<string, DecisionEvaluator> Decisions { get; init; } = new Dictionary<string, DecisionEvaluator>();

    public IReadOnlyDictionary<string, Action<StepContext>> StepEnters { get; init; } = new Dictionary<string, Action<StepContext>>();

    public IReadOnlyDictionary<string, Action<StepContext>> StepExits { get; init; } = new Dictionary<string, Action<StepContext>>();

    public Action<string>? OnAbort { get; init; }

    public Action? OnReset { get; init; }
}