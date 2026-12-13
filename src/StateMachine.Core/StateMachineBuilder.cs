namespace StateMachine.Core;

/// <summary>
/// 純 C# Fluent Builder：以鏈式呼叫建立 StateMachineDefinition 與可執行 StateMachineInstance，
/// 節點座標自動以網格版面配置，供不需要視覺化編輯器的純程式碼機台使用。
/// </summary>
public sealed class StateMachineBuilder
{
    private const int RowsPerColumn = 6;
    private const double ColumnWidth = 240;
    private const double RowHeight = 130;

    private readonly string _name;
    private readonly List<NodeDefinition> _nodes = [];
    private readonly List<TransitionDefinition> _transitions = [];
    private readonly Dictionary<string, StepHandler> _steps = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DecisionEvaluator> _decisions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Action<StepContext>> _stepEnters = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Action<StepContext>> _stepExits = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SubMachineFactory> _subMachineFactoriesByNodeId = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SubMachineFactory> _subMachineFactoriesByRef = new(StringComparer.Ordinal);
    private Action<string>? _onAbort;
    private Action? _onReset;

    public StateMachineBuilder(string name)
    {
        if (!GraphValidator.IsValidIdentifier(name))
            throw new ArgumentException($"狀態機名稱 '{name}' 不是合法的 C# 識別字。", nameof(name));
        _name = name;
    }

    public StateMachineBuilder Start(string id = "start", string? title = null) =>
        AddNode(new NodeDefinition { Id = id, Kind = NodeKind.Start, Title = title });

    public StateMachineBuilder Stop(string id = "stop", string? outcome = StateMachineInstance.DefaultStopOutcome) =>
        AddNode(new NodeDefinition { Id = id, Kind = NodeKind.Stop, StopOutcome = outcome });

    public StateMachineBuilder Step(
        string id,
        int? timeoutMs = null,
        string? title = null,
        Action<StepContext>? onEnter = null,
        StepHandler? onTick = null,
        Action<StepContext>? onExit = null)
    {
        AddNode(new NodeDefinition { Id = id, Kind = NodeKind.Step, TimeoutMs = timeoutMs, Title = title });
        if (onEnter is not null)
            _stepEnters[id] = onEnter;
        if (onTick is not null)
            _steps[id] = onTick;
        if (onExit is not null)
            _stepExits[id] = onExit;
        return this;
    }

    public StateMachineBuilder Decision(string id, DecisionEvaluator evaluate, string? title = null)
    {
        AddNode(new NodeDefinition { Id = id, Kind = NodeKind.Decision, Title = title });
        _decisions[id] = evaluate;
        return this;
    }

    public StateMachineBuilder SubMachine(
        string id,
        string subMachineRef,
        SubMachineFactory? factory = null,
        string? title = null)
    {
        AddNode(new NodeDefinition { Id = id, Kind = NodeKind.SubMachine, SubMachineRef = subMachineRef, Title = title });
        if (factory is not null)
        {
            _subMachineFactoriesByNodeId[id] = factory;
            _subMachineFactoriesByRef.TryAdd(subMachineRef, factory);
        }
        return this;
    }

    public StateMachineBuilder Link(string id, string linkTarget, string? title = null) =>
        AddNode(new NodeDefinition { Id = id, Kind = NodeKind.Link, LinkTarget = linkTarget, Title = title });

    public StateMachineBuilder OnAbort(Action<string> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        _onAbort = handler;
        return this;
    }

    public StateMachineBuilder OnReset(Action handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        _onReset = handler;
        return this;
    }

    public StateMachineBuilder Transition(string source, string target, string? port = null)
    {
        _transitions.Add(new TransitionDefinition { Source = source, Port = port, Target = target });
        return this;
    }

    public StateMachineDefinition BuildDefinition() =>
        new()
        {
            Name = _name,
            Nodes = _nodes.ToArray(),
            Transitions = _transitions.ToArray(),
        };

    public StateMachineInstance BuildInstance(
        TimeProvider? timeProvider = null,
        ISubMachineResolver? subMachineResolver = null,
        int linkHopLimit = StateMachineInstance.DefaultLinkHopLimit,
        int historyCapacity = StateMachineInstance.DefaultHistoryCapacity)
    {
        var handlers = new MachineStepHandlers
        {
            Steps = _steps,
            Decisions = _decisions,
            StepEnters = _stepEnters,
            StepExits = _stepExits,
            OnAbort = _onAbort,
            OnReset = _onReset,
        };

        SubMachineFactory? factory = _subMachineFactoriesByNodeId.Count == 0 && _subMachineFactoriesByRef.Count == 0
            ? null
            : node => _subMachineFactoriesByNodeId.TryGetValue(node.Id, out var byId)
                ? byId(node)
                : _subMachineFactoriesByRef.TryGetValue(node.SubMachineRef ?? string.Empty, out var byRef)
                    ? byRef(node)
                    : null;

        return new StateMachineInstance(BuildDefinition(), handlers, timeProvider, factory, subMachineResolver, linkHopLimit, historyCapacity);
    }

    private StateMachineBuilder AddNode(NodeDefinition node)
    {
        if (_nodes.Any(n => string.Equals(n.Id, node.Id, StringComparison.Ordinal)))
            throw new ArgumentException($"節點 Id '{node.Id}' 重複。");

        var index = _nodes.Count;
        _nodes.Add(node with { X = index / RowsPerColumn * ColumnWidth, Y = index % RowsPerColumn * RowHeight });
        return this;
    }
}