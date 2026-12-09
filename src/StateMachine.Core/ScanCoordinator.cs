namespace StateMachine.Core;

public enum InterruptSignal : byte
{
    None = 0,
    EStop,
    SafetyGuard,
}

public sealed record SystemRuntimeSnapshot(
    IReadOnlyList<MachineRuntimeSnapshot> Stations,
    long TickCount,
    long LastScanTimeMs,
    double MaxScanTimeMs,
    double AvgScanTimeMs,
    InterruptSignal ActiveInterrupt);

/// <summary>
/// PLC 風格單執行緒 Scan 協調器：單一高優先權 Scan Thread 依序 Tick 多張站別狀態機，
/// 週期最開頭攔截中斷旗標與 PreTickSafetyGuard，一旦觸發即全站級聯 Abort 並跳過所有 Tick。
/// </summary>
public sealed class ScanCoordinator : IDisposable
{
    private readonly List<StateMachineInstance> _stations = [];
    private readonly object _gate = new();
    private Thread? _loopThread;
    private volatile bool _stopRequested;
    private int _interrupt;
    private long _tickCount;
    private long _lastScanTimeMs;
    private double _maxScanTimeMs;
    private double _avgScanTimeMs;
    private bool _interruptHandled;
    private SystemRuntimeSnapshot? _snapshot;

    public Func<InterruptSignal?>? PreTickSafetyGuard { get; set; }

    public Action<InterruptSignal>? OnSafetyAbort { get; set; }

    public Action? OnBeforeScan { get; set; }

    public Action? OnAfterScan { get; set; }

    public InterruptSignal ActiveInterrupt => (InterruptSignal)Volatile.Read(ref _interrupt);

    public long TickCount => Volatile.Read(ref _tickCount);

    public SystemRuntimeSnapshot? CurrentSnapshot => Volatile.Read(ref _snapshot);

    public IReadOnlyList<StateMachineInstance> Stations
    {
        get
        {
            lock (_gate)
                return _stations.ToArray();
        }
    }

    public bool AddStation(StateMachineInstance machine)
    {
        ArgumentNullException.ThrowIfNull(machine);

        lock (_gate)
        {
            EnsureStationListMutable();
            if (_stations.Contains(machine))
                return false;

            _stations.Add(machine);
        }

        return true;
    }

    public bool RemoveStation(StateMachineInstance machine)
    {
        ArgumentNullException.ThrowIfNull(machine);

        lock (_gate)
        {
            EnsureStationListMutable();
            return _stations.Remove(machine);
        }
    }

    public int StartAll() => Stations.Count(s => s.Start());

    public int PauseAll() => Stations.Count(s => s.Pause());

    public int ResumeAll() => Stations.Count(s => s.Resume());

    public int StepAllOnce() => Stations.Count(s => s.StepOnce());

    public int ResetAll() => Stations.Count(s => s.Reset());

    public void TriggerInterrupt(InterruptSignal signal)
    {
        if (signal == InterruptSignal.None)
            throw new ArgumentOutOfRangeException(nameof(signal), "中斷訊號不可為 None。");

        Interlocked.CompareExchange(ref _interrupt, (int)signal, 0);
    }

    /// <summary>無執行緒的確定性單一步進，供單元測試與除錯使用。</summary>
    public void ExecuteSingleCycle() => RunCycle();

    public void StartLoop(double targetCycleMs)
    {
        if (targetCycleMs <= 0)
            throw new ArgumentOutOfRangeException(nameof(targetCycleMs), $"週期必須為正毫秒，目前為 {targetCycleMs}。");

        lock (_gate)
        {
            if (_loopThread is not null)
                throw new InvalidOperationException("Scan 迴圈已在運行。");

            _stopRequested = false;
            var thread = new Thread(() => Loop(targetCycleMs))
            {
                IsBackground = true,
                Name = "ScanLoop",
                Priority = ThreadPriority.AboveNormal,
            };
            _loopThread = thread;
            thread.Start();
        }
    }

    public void StopLoop()
    {
        Thread? thread;
        lock (_gate)
        {
            _stopRequested = true;
            thread = _loopThread;
            _loopThread = null;
        }

        thread?.Join(TimeSpan.FromSeconds(5));
    }

    public void Dispose() => StopLoop();

    private void EnsureStationListMutable()
    {
        if (_loopThread is not null)
            throw new InvalidOperationException("Scan 迴圈運行期間禁止動態增刪站別。");
        if (_stations.Any(s => s.State is MachineRunState.Running or MachineRunState.Paused))
            throw new InvalidOperationException("有站別處於 Running/Paused，禁止動態增刪站別。");
    }

    private void Loop(double targetCycleMs)
    {
        while (!_stopRequested)
        {
            var cycleStart = Environment.TickCount64;
            RunCycle();
            if (_stopRequested)
                break;

            var remaining = (long)(targetCycleMs - (Environment.TickCount64 - cycleStart));
            if (remaining > 0)
                Thread.Sleep((int)remaining);
        }
    }

    private void RunCycle()
    {
        var cycleStart = Environment.TickCount64;
        var signal = LatchInterrupt();

        if (signal != InterruptSignal.None)
        {
            if (!_interruptHandled)
            {
                _interruptHandled = true;
                foreach (var station in Stations)
                    station.Abort($"SafetyAbort:{signal}");
                OnSafetyAbort?.Invoke(signal);
            }
        }
        else
        {
            OnBeforeScan?.Invoke();
            foreach (var station in Stations)
            {
                if (station.State == MachineRunState.Running)
                    station.Tick();
            }

            OnAfterScan?.Invoke();
        }

        Interlocked.Increment(ref _tickCount);

        var scanMs = Environment.TickCount64 - cycleStart;
        _lastScanTimeMs = scanMs;
        _maxScanTimeMs = Math.Max(_maxScanTimeMs, scanMs);
        _avgScanTimeMs += (scanMs - _avgScanTimeMs) / Math.Max(1, Volatile.Read(ref _tickCount));

        Volatile.Write(ref _snapshot, new SystemRuntimeSnapshot(
            Stations.Select(s => s.CaptureSnapshot()).ToList(),
            Volatile.Read(ref _tickCount),
            _lastScanTimeMs,
            _maxScanTimeMs,
            _avgScanTimeMs,
            signal));
    }

    private InterruptSignal LatchInterrupt()
    {
        var signal = ActiveInterrupt;
        if (signal != InterruptSignal.None)
            return signal;

        if (PreTickSafetyGuard?.Invoke() is { } guard && guard != InterruptSignal.None
            && Interlocked.CompareExchange(ref _interrupt, (int)guard, 0) == 0)
        {
            return guard;
        }

        return ActiveInterrupt;
    }
}