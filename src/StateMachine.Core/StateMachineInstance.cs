namespace StateMachine.Core;

public class StateMachineInstance
{
    public const int DefaultLinkHopLimit = 16;
    public const int DefaultHistoryCapacity = 256;
    public const string DefaultStopOutcome = "Done";

    private readonly StateMachineDefinition _definition;
    private readonly MachineStepHandlers _handlers;
    private readonly TimeProvider _timeProvider;
    private readonly int _linkHopLimit;
    private readonly TransitionRingBuffer _history;

    private MachineRunState _state = MachineRunState.Idle;
    private NodeDefinition? _current;
    private DateTimeOffset _enteredUtc;
    private bool _enteredAtUtcSet;
    private string? _finalOutcome;
    private string? _faultCode;
    private string? _faultMessage;
    private string? _abortReason;
    private int _linkHops;

    public StateMachineInstance(
        StateMachineDefinition definition,
        MachineStepHandlers? handlers = null,
        TimeProvider? timeProvider = null,
        int linkHopLimit = DefaultLinkHopLimit,
        int historyCapacity = DefaultHistoryCapacity)
    {
        var validation = GraphValidator.Validate(definition);
        if (!validation.IsValid)
            throw new ArgumentException(
                $"狀態機圖表驗證失敗：{string.Join("; ", validation.Diagnostics.Select(d => d.Message))}",
                nameof(definition));

        _definition = definition;
        _handlers = handlers ?? new MachineStepHandlers();
        _timeProvider = timeProvider ?? TimeProvider.System;
        _linkHopLimit = linkHopLimit;
        _history = new TransitionRingBuffer(historyCapacity);
    }

    public string Name => _definition.Name;

    public MachineRunState State => _state;

    public string? CurrentNodeId => _current?.Id;

    public string? FinalOutcome => _finalOutcome;

    public string? FaultCode => _faultCode;

    public string? FaultMessage => _faultMessage;

    public string? AbortReason => _abortReason;

    public bool Start()
    {
        if (_state != MachineRunState.Idle)
            return false;

        _state = MachineRunState.Running;
        _finalOutcome = null;
        _faultCode = null;
        _faultMessage = null;
        _abortReason = null;

        var start = _definition.Nodes.Single(n => n.Kind == NodeKind.Start);
        _linkHops = 0;
        Enter(start.Id, port: null, isInitial: true);
        return true;
    }

    public bool Tick()
    {
        if (_state != MachineRunState.Running)
            return false;

        _linkHops = 0;
        return TickCurrent();
    }

    public bool Pause()
    {
        if (_state != MachineRunState.Running)
            return false;

        _state = MachineRunState.Paused;
        return true;
    }

    public bool Resume()
    {
        if (_state != MachineRunState.Paused)
            return false;

        _state = MachineRunState.Running;
        return true;
    }

    public bool StepOnce()
    {
        if (_state != MachineRunState.Paused)
            return false;

        _linkHops = 0;
        return TickCurrent();
    }

    public bool Reset()
    {
        if (_state == MachineRunState.Idle)
            return false;

        _state = MachineRunState.Idle;
        _current = null;
        _enteredAtUtcSet = false;
        _finalOutcome = null;
        _faultCode = null;
        _faultMessage = null;
        _abortReason = null;
        _history.Clear();
        return true;
    }

    public bool Abort(string reason)
    {
        if (_state is MachineRunState.Completed or MachineRunState.Faulted or MachineRunState.Aborted or MachineRunState.Idle)
            return false;

        _state = MachineRunState.Aborted;
        _abortReason = reason;
        return true;
    }

    public MachineRuntimeSnapshot CaptureSnapshot()
    {
        TimeSpan? elapsed = _current is { Kind: NodeKind.Step } && _enteredAtUtcSet
            ? _timeProvider.GetUtcNow() - _enteredUtc
            : null;

        return new MachineRuntimeSnapshot(
            _definition.Name,
            _state,
            _current?.Id,
            elapsed,
            _finalOutcome,
            _faultCode,
            _faultMessage,
            _abortReason,
            _history.ToArray());
    }

    protected virtual void OnStepEnter(NodeDefinition node)
    {
    }

    protected virtual void OnStepExit(NodeDefinition node)
    {
    }

    protected virtual StepOutcome OnStepTick(NodeDefinition node, StepContext context) =>
        _handlers.Steps.TryGetValue(node.Id, out var handler) ? handler(context) : StepOutcome.Stay;

    protected virtual string OnDecisionEvaluate(NodeDefinition node, DecisionContext context) =>
        _handlers.Decisions.TryGetValue(node.Id, out var evaluator) ? evaluator(context) : throw new InvalidOperationException($"Decision 節點 '{node.Id}' 未註冊評估函式。");

    private bool TickCurrent()
    {
        var node = _current;
        if (node is null)
            return false;

        switch (node.Kind)
        {
            case NodeKind.Step:
                return TickStep(node);
            case NodeKind.Decision:
                return TickDecision(node);
            default:
                Fault("NO_ACTIVE_NODE", $"當前節點 '{node.Id}' 不可 Tick。");
                return true;
        }
    }

    private bool TickStep(NodeDefinition node)
    {
        if (node.TimeoutMs is > 0 && _enteredAtUtcSet)
        {
            var elapsed = _timeProvider.GetUtcNow() - _enteredUtc;
            if (elapsed > TimeSpan.FromMilliseconds(node.TimeoutMs.Value))
            {
                if (FindTarget(node, "Timeout") is { } timeoutTarget)
                {
                    ExitCurrent();
                    Enter(timeoutTarget.Id, "Timeout");
                }
                else
                {
                    Fault("STEP_TIMEOUT", $"節點 '{node.Id}' 超過 TimeoutMs={node.TimeoutMs} 且無 'Timeout' 出口。");
                }

                return true;
            }
        }

        var context = new StepContext(_definition.Name, node.Id, _enteredAtUtcSet ? _timeProvider.GetUtcNow() - _enteredUtc : TimeSpan.Zero);

        StepOutcome outcome;
        try
        {
            outcome = OnStepTick(node, context);
        }
        catch (Exception ex)
        {
            Fault("UNHANDLED_EXCEPTION", ex.Message);
            return true;
        }

        switch (outcome.Kind)
        {
            case StepOutcomeKind.Stay:
                return true;
            case StepOutcomeKind.Next:
                return ResolvePort(node, "Next") ?? true;
            case StepOutcomeKind.To:
                return outcome.Port is null
                    ? FaultResult("MISSING_EXIT", $"StepOutcome.To 缺少 port（節點 '{node.Id}'）。")
                    : ResolvePort(node, outcome.Port) ?? true;
            case StepOutcomeKind.Fault:
                if (FindTarget(node, "Fault") is { } faultTarget)
                {
                    ExitCurrent();
                    Enter(faultTarget.Id, "Fault");
                }
                else
                {
                    Fault(outcome.FaultCode ?? "FAULT", outcome.FaultMessage ?? string.Empty);
                }

                return true;
            default:
                return true;
        }
    }

    private bool TickDecision(NodeDefinition node)
    {
        string port;
        try
        {
            port = OnDecisionEvaluate(node, new DecisionContext(_definition.Name, node.Id));
        }
        catch (Exception ex)
        {
            Fault("UNHANDLED_EXCEPTION", ex.Message);
            return true;
        }

        return string.IsNullOrWhiteSpace(port)
            ? FaultResult("MISSING_EXIT", $"Decision '{node.Id}' 回傳空 port。")
            : ResolvePort(node, port) ?? true;
    }

    private bool? ResolvePort(NodeDefinition node, string port)
    {
        if (FindTarget(node, port) is not { } target)
            return FaultResult("MISSING_EXIT", $"節點 '{node.Id}' 找不到出口 '{port}'。");

        ExitCurrent();
        Enter(target.Id, port);
        return true;
    }

    private NodeDefinition? FindTarget(NodeDefinition node, string port)
    {
        var transition = _definition.Outgoing(node.Id)
            .FirstOrDefault(t => string.Equals(NormalizePort(t.Port), port, StringComparison.Ordinal));
        return transition is null ? null : _definition.NodeById(transition.Target);
    }

    private static string NormalizePort(string? port) =>
        string.IsNullOrWhiteSpace(port) ? "Next" : port;

    private void Enter(string nodeId, string? port, bool isInitial = false)
    {
        var target = _definition.NodeById(nodeId)
            ?? throw new InvalidOperationException($"目標節點 '{nodeId}' 不存在。");

        if (!isInitial)
            _history.Add(new TransitionRecord(_current?.Id ?? string.Empty, port, target.Id, _timeProvider.GetUtcNow()));

        _current = target;

        switch (target.Kind)
        {
            case NodeKind.Step:
                _enteredUtc = _timeProvider.GetUtcNow();
                _enteredAtUtcSet = true;
                OnStepEnter(target);
                break;
            case NodeKind.Stop:
                _enteredAtUtcSet = false;
                _finalOutcome = string.IsNullOrWhiteSpace(target.StopOutcome) ? DefaultStopOutcome : target.StopOutcome;
                _state = MachineRunState.Completed;
                break;
            case NodeKind.Start:
                _enteredAtUtcSet = false;
                var exit = _definition.Outgoing(target.Id).Single();
                var startTarget = _definition.NodeById(exit.Target)!;
                Enter(startTarget.Id, NormalizePort(exit.Port));
                break;
            case NodeKind.Link:
                _enteredAtUtcSet = false;
                _linkHops++;
                if (_linkHops > _linkHopLimit)
                {
                    Fault("LINK_LOOP", $"Link 跳轉超過上限 {_linkHopLimit} 次。");
                    break;
                }

                if (string.IsNullOrWhiteSpace(target.LinkTarget) || _definition.NodeById(target.LinkTarget) is not { } linkTarget)
                {
                    Fault("MISSING_EXIT", $"Link '{target.Id}' 的 LinkTarget 无效。");
                    break;
                }

                Enter(linkTarget.Id, "Link");
                break;
            default:
                _enteredAtUtcSet = false;
                break;
        }
    }

    private void ExitCurrent()
    {
        if (_current is { Kind: NodeKind.Step } step)
            OnStepExit(step);
    }

    private bool FaultResult(string code, string message)
    {
        Fault(code, message);
        return true;
    }

    private void Fault(string code, string message)
    {
        ExitCurrent();
        _current = null;
        _enteredAtUtcSet = false;
        _faultCode = code;
        _faultMessage = message;
        _state = MachineRunState.Faulted;
    }

    private sealed class TransitionRingBuffer(int capacity)
    {
        private readonly TransitionRecord?[] _buffer = new TransitionRecord?[capacity];
        private int _head;
        private int _count;

        public void Add(TransitionRecord record)
        {
            _buffer[_head] = record;
            _head = (_head + 1) % _buffer.Length;
            if (_count < _buffer.Length)
                _count++;
        }

        public void Clear()
        {
            Array.Clear(_buffer);
            _head = 0;
            _count = 0;
        }

        public IReadOnlyList<TransitionRecord> ToArray()
        {
            var start = (_head - _count + _buffer.Length) % _buffer.Length;
            var result = new TransitionRecord[_count];
            for (var i = 0; i < _count; i++)
                result[i] = _buffer[(start + i) % _buffer.Length]!;
            return result;
        }
    }
}