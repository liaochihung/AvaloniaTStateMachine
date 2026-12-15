namespace StateMachine.Core;

public class StateMachineInstance
{
    public const int DefaultLinkHopLimit = 16;
    public const int DefaultHistoryCapacity = 256;
    public const string DefaultStopOutcome = "Done";

    private readonly StateMachineDefinition _definition;
    private readonly MachineStepHandlers _handlers;
    private readonly TimeProvider _timeProvider;
    private readonly SubMachineFactory? _subMachineFactory;
    private readonly int _linkHopLimit;
    private readonly TransitionRingBuffer _history;
    private readonly Dictionary<string, NodeDefinition> _nodesById;
    private readonly Dictionary<(string NodeId, string Port), NodeDefinition> _transitionsBySourcePort;
    private readonly NodeDefinition _startNode;
    private readonly NodeDefinition _startTargetNode;
    private readonly string _startExitPort;

    private MachineRunState _state = MachineRunState.Idle;
    private NodeDefinition? _current;
    private DateTimeOffset _enteredUtc;
    private TimeSpan _accumulatedElapsed;
    private bool _timing;
    private string? _finalOutcome;
    private string? _faultCode;
    private string? _faultMessage;
    private string? _abortReason;
    private int _linkHops;
    private StateMachineInstance? _activeSubMachine;

    public StateMachineInstance(
        StateMachineDefinition definition,
        MachineStepHandlers? handlers = null,
        TimeProvider? timeProvider = null,
        SubMachineFactory? subMachineFactory = null,
        ISubMachineResolver? subMachineResolver = null,
        int linkHopLimit = DefaultLinkHopLimit,
        int historyCapacity = DefaultHistoryCapacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(linkHopLimit);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(historyCapacity);

        var validation = GraphValidator.Validate(definition, subMachineResolver);
        if (!validation.IsValid)
            throw new ArgumentException(
                $"狀態機圖表驗證失敗：{string.Join("; ", validation.Diagnostics.Select(d => d.Message))}",
                nameof(definition));

        _definition = definition;
        _handlers = handlers ?? new MachineStepHandlers();
        _timeProvider = timeProvider ?? TimeProvider.System;
        _subMachineFactory = subMachineFactory;
        _linkHopLimit = linkHopLimit;
        _history = new TransitionRingBuffer(historyCapacity);

        _nodesById = new Dictionary<string, NodeDefinition>(definition.Nodes.Count, StringComparer.Ordinal);
        foreach (var node in definition.Nodes)
            _nodesById[node.Id] = node;

        _transitionsBySourcePort = new Dictionary<(string NodeId, string Port), NodeDefinition>(definition.Transitions.Count);
        foreach (var transition in definition.Transitions)
            _transitionsBySourcePort[(transition.Source, NormalizePort(transition.Port))] = _nodesById[transition.Target];

        _startNode = definition.Nodes.Single(n => n.Kind == NodeKind.Start);
        var startTransition = definition.Transitions.Single(t => string.Equals(t.Source, _startNode.Id, StringComparison.Ordinal));
        _startExitPort = NormalizePort(startTransition.Port);
        _startTargetNode = _nodesById[startTransition.Target];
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

        _linkHops = 0;
        _history.Clear();
        Enter(_startNode.Id, port: null, isInitial: true);
        return true;
    }

    public bool Tick()
    {
        if (_state != MachineRunState.Running)
            return false;

        _linkHops = 0;
        return TickCurrent(stepOnce: false);
    }

    public bool Pause()
    {
        if (_state != MachineRunState.Running)
            return false;

        if (_timing)
        {
            _accumulatedElapsed += _timeProvider.GetUtcNow() - _enteredUtc;
            _timing = false;
        }

        _activeSubMachine?.Pause();
        _state = MachineRunState.Paused;
        return true;
    }

    public bool Resume()
    {
        if (_state != MachineRunState.Paused)
            return false;

        if (_current is { Kind: NodeKind.Step or NodeKind.SubMachine })
        {
            _enteredUtc = _timeProvider.GetUtcNow();
            _timing = true;
        }

        _activeSubMachine?.Resume();
        _state = MachineRunState.Running;
        return true;
    }

    public bool StepOnce()
    {
        if (_state != MachineRunState.Paused)
            return false;

        _linkHops = 0;
        return TickCurrent(stepOnce: true);
    }

    public bool Reset()
    {
        if (_state == MachineRunState.Idle)
            return false;

        _activeSubMachine?.Reset();
        _activeSubMachine = null;
        _state = MachineRunState.Idle;
        _current = null;
        _timing = false;
        _accumulatedElapsed = TimeSpan.Zero;
        _finalOutcome = null;
        _faultCode = null;
        _faultMessage = null;
        _abortReason = null;
        OnReset();
        return true;
    }

    public bool Abort(string reason)
    {
        if (_state is MachineRunState.Completed or MachineRunState.Faulted or MachineRunState.Aborted or MachineRunState.Idle)
            return false;

        var elapsed = StepElapsedNow();
        _timing = false;
        _accumulatedElapsed = elapsed;

        _activeSubMachine?.Abort(reason);
        if (_current is { Kind: NodeKind.Step } step)
        {
            try
            {
                OnStepExit(step, new StepContext(_definition.Name, step.Id, elapsed));
            }
            catch
            {
                // 已在 Abort 清理路徑上，Exit hook 的二次例外直接隔離
            }
        }

        _state = MachineRunState.Aborted;
        _abortReason = reason;
        try
        {
            OnAbort(reason);
        }
        catch
        {
            // Abort hook 例外隔離，確保狀態已安全切換至 Aborted
        }

        return true;
    }

    public MachineRuntimeSnapshot CaptureSnapshot()
    {
        TimeSpan? elapsed = _current is { Kind: NodeKind.Step } ? StepElapsedNow() : null;

        return new MachineRuntimeSnapshot(
            _definition.Name,
            _state,
            _current?.Id,
            elapsed,
            _finalOutcome,
            _faultCode,
            _faultMessage,
            _abortReason,
            _history.ToArray(),
            _activeSubMachine?.CaptureSnapshot());
    }

    protected virtual void OnStepEnter(NodeDefinition node, StepContext context)
    {
        if (_handlers.StepEnters.TryGetValue(node.Id, out var onEnter))
            onEnter(context);
    }

    protected virtual void OnStepExit(NodeDefinition node, StepContext context)
    {
        if (_handlers.StepExits.TryGetValue(node.Id, out var onExit))
            onExit(context);
    }

    protected virtual StepOutcome OnStepTick(NodeDefinition node, StepContext context) =>
        _handlers.Steps.TryGetValue(node.Id, out var handler) ? handler(context) : StepOutcome.Stay;

    protected virtual string OnDecisionEvaluate(NodeDefinition node, DecisionContext context) =>
        _handlers.Decisions.TryGetValue(node.Id, out var evaluator) ? evaluator(context) : throw new InvalidOperationException($"Decision 節點 '{node.Id}' 未註冊評估函式。");

    protected virtual StateMachineInstance? OnCreateSubMachine(NodeDefinition node) =>
        _subMachineFactory?.Invoke(node);

    protected virtual void OnAbort(string reason) =>
        _handlers.OnAbort?.Invoke(reason);

    protected virtual void OnReset() =>
        _handlers.OnReset?.Invoke();

    private bool TickCurrent(bool stepOnce)
    {
        var node = _current;
        if (node is null)
            return false;

        switch (node.Kind)
        {
            case NodeKind.Step:
                return TickStep(node, stepOnce);
            case NodeKind.Decision:
                return TickDecision(node);
            case NodeKind.SubMachine:
                return TickSubMachine(node, stepOnce);
            default:
                Fault("NO_ACTIVE_NODE", $"當前節點 '{node.Id}' 不可 Tick。");
                return true;
        }
    }

    private bool TickStep(NodeDefinition node, bool stepOnce)
    {
        var elapsed = StepElapsedNow();
        if (node.TimeoutMs is > 0 && elapsed > TimeSpan.FromMilliseconds(node.TimeoutMs.Value))
        {
            if (FindTarget(node, "Timeout") is { } timeoutTarget)
            {
                if (ExitCurrent())
                    Enter(timeoutTarget.Id, "Timeout");
            }
            else
            {
                Fault("STEP_TIMEOUT", $"節點 '{node.Id}' 超過 TimeoutMs={node.TimeoutMs} 且無 'Timeout' 出口。");
            }

            return true;
        }

        var context = new StepContext(_definition.Name, node.Id, elapsed, stepOnce);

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
                    if (ExitCurrent())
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

    private bool TickSubMachine(NodeDefinition node, bool stepOnce)
    {
        if (_activeSubMachine is not { } child)
            return FaultResult("MISSING_SUBMACHINE", $"SubMachine 節點 '{node.Id}' 沒有活動子機台。");

        if (node.TimeoutMs is > 0 && StepElapsedNow() > TimeSpan.FromMilliseconds(node.TimeoutMs.Value))
        {
            child.Abort($"SubMachineTimeout:{node.Id}");
            _activeSubMachine = null;

            if (FindTarget(node, "Timeout") is { } timeoutTarget)
            {
                Enter(timeoutTarget.Id, "Timeout");
                return true;
            }

            return FaultResult("SUBMACHINE_TIMEOUT", $"SubMachine 節點 '{node.Id}' 超過 TimeoutMs={node.TimeoutMs} 且無 'Timeout' 出口。");
        }

        if (stepOnce)
            child.StepOnce();
        else
            child.Tick();

        HandleSubMachineTerminal(node, child);
        return true;
    }

    private void HandleSubMachineTerminal(NodeDefinition node, StateMachineInstance child)
    {
        switch (child.State)
        {
            case MachineRunState.Completed:
            {
                var outcome = child.FinalOutcome ?? DefaultStopOutcome;
                _activeSubMachine = null;

                if (FindTarget(node, outcome) is { } exactTarget)
                {
                    Enter(exactTarget.Id, outcome);
                    return;
                }

                if (FindTarget(node, "Next") is { } nextTarget)
                {
                    Enter(nextTarget.Id, "Next");
                    return;
                }

                Fault("MISSING_EXIT", $"SubMachine 節點 '{node.Id}' 無 '{outcome}' 出口也無 'Next' 出口。");
                return;
            }
            case MachineRunState.Faulted:
                if (FindTarget(node, "Fault") is { } faultTarget)
                {
                    _activeSubMachine = null;
                    Enter(faultTarget.Id, "Fault");
                    return;
                }

                Fault(child.FaultCode ?? "SUBMACHINE_FAULT", child.FaultMessage ?? string.Empty);
                return;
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

        if (!ExitCurrent())
            return true;

        Enter(target.Id, port);
        return true;
    }

    private NodeDefinition? FindTarget(NodeDefinition node, string port) =>
        _transitionsBySourcePort.TryGetValue((node.Id, port), out var target) ? target : null;

    private static string NormalizePort(string? port) =>
        string.IsNullOrWhiteSpace(port) ? "Next" : port;

    private void Enter(string nodeId, string? port, bool isInitial = false)
    {
        if (!_nodesById.TryGetValue(nodeId, out var target))
            throw new InvalidOperationException($"目標節點 '{nodeId}' 不存在。");

        if (!isInitial)
            _history.Add(new TransitionRecord(_current?.Id ?? string.Empty, port, target.Id, _timeProvider.GetUtcNow()));

        _current = target;

        switch (target.Kind)
        {
            case NodeKind.Step:
                _accumulatedElapsed = TimeSpan.Zero;
                _enteredUtc = _timeProvider.GetUtcNow();
                _timing = _state == MachineRunState.Running;
                try
                {
                    OnStepEnter(target, new StepContext(_definition.Name, target.Id, TimeSpan.Zero));
                }
                catch (Exception ex)
                {
                    Fault("UNHANDLED_EXCEPTION", ex.Message);
                }

                break;
            case NodeKind.Stop:
                _timing = false;
                _accumulatedElapsed = TimeSpan.Zero;
                _finalOutcome = string.IsNullOrWhiteSpace(target.StopOutcome) ? DefaultStopOutcome : target.StopOutcome;
                _state = MachineRunState.Completed;
                break;
            case NodeKind.Start:
                _timing = false;
                Enter(_startTargetNode.Id, _startExitPort);
                break;
            case NodeKind.Link:
                _timing = false;
                _accumulatedElapsed = TimeSpan.Zero;
                _linkHops++;
                if (_linkHops > _linkHopLimit)
                {
                    Fault("LINK_LOOP", $"Link 跳轉超過上限 {_linkHopLimit} 次。");
                    break;
                }

                if (string.IsNullOrWhiteSpace(target.LinkTarget) || !_nodesById.TryGetValue(target.LinkTarget, out var linkTarget))
                {
                    Fault("MISSING_EXIT", $"Link '{target.Id}' 的 LinkTarget 無效。");
                    break;
                }

                Enter(linkTarget.Id, "Link");
                break;
            case NodeKind.SubMachine:
                _accumulatedElapsed = TimeSpan.Zero;
                _enteredUtc = _timeProvider.GetUtcNow();
                _timing = _state == MachineRunState.Running;
                StateMachineInstance? child;
                try
                {
                    child = OnCreateSubMachine(target);
                }
                catch (Exception ex)
                {
                    Fault("UNHANDLED_EXCEPTION", ex.Message);
                    break;
                }

                if (child is null)
                {
                    Fault("MISSING_SUBMACHINE", $"SubMachine 節點 '{target.Id}' 無法建立子機台。");
                    break;
                }

                if (child.State != MachineRunState.Idle)
                    child.Reset();

                child.Start();
                _activeSubMachine = child;
                if (child.State is MachineRunState.Completed or MachineRunState.Faulted)
                {
                    HandleSubMachineTerminal(target, child);
                    break;
                }

                // 父機 Paused 時經 StepOnce() 進入子機：子機必須同步 Paused，
                // 否則下一次 StepOnce() 會打進子機 Running 分支而無法推進。
                if (_state == MachineRunState.Paused)
                    child.Pause();
                break;
            default:
                _timing = false;
                _accumulatedElapsed = TimeSpan.Zero;
                break;
        }
    }

    private bool ExitCurrent()
    {
        if (_current is not { Kind: NodeKind.Step } step)
            return true;

        try
        {
            OnStepExit(step, new StepContext(_definition.Name, step.Id, StepElapsedNow()));
            return true;
        }
        catch (Exception ex)
        {
            SetFaulted("UNHANDLED_EXCEPTION", ex.Message);
            return false;
        }
    }

    private TimeSpan StepElapsedNow() =>
        _accumulatedElapsed + (_timing ? _timeProvider.GetUtcNow() - _enteredUtc : TimeSpan.Zero);

    private bool FaultResult(string code, string message)
    {
        Fault(code, message);
        return true;
    }

    private void Fault(string code, string message)
    {
        if (_current is { Kind: NodeKind.Step })
        {
            try
            {
                OnStepExit(_current, new StepContext(_definition.Name, _current.Id, StepElapsedNow()));
            }
            catch
            {
                // 已在 Fault 路徑上，Exit hook 的二次例外直接吞掉，避免遞歸
            }
        }

        SetFaulted(code, message);
    }

    private void SetFaulted(string code, string message)
    {
        _timing = false;
        _accumulatedElapsed = TimeSpan.Zero;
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