namespace StateMachine.Core;

using System.Diagnostics;

public enum InterruptSignal : byte
{
    None = 0,
    EStop,
    SafetyGuard,
}

public sealed record SystemRuntimeSnapshot(
    IReadOnlyList<MachineRuntimeSnapshot> Stations,
    long TickCount,
    double LastScanTimeMs,
    double MaxScanTimeMs,
    double AvgScanTimeMs,
    InterruptSignal ActiveInterrupt,
    long OverrunCount = 0);

/// <summary>
/// PLC 風格單執行緒 Scan 協調器：單一高優先權 Scan Thread 依序 Tick 多張站別狀態機，
/// 週期最開頭攔截中斷旗標與 PreTickSafetyGuard，一旦觸發即全站級聯 Abort 並跳過所有 Tick。
/// </summary>
public sealed class ScanCoordinator : IDisposable
{
    private const double EmaAlpha = 0.1;

    private readonly List<StateMachineInstance> _stations = [];
    private readonly object _gate = new();
    private readonly object _cycleGate = new();
    private Thread? _loopThread;
    private volatile bool _stopRequested;
    private int _interrupt;
    private long _tickCount;
    private long _overrunCount;
    private double _lastScanTimeMs;
    private double _maxScanTimeMs;
    private double _avgScanTimeMs;
    private volatile bool _interruptHandled;
    private SystemRuntimeSnapshot? _snapshot;

    public Func<InterruptSignal?>? PreTickSafetyGuard { get; set; }

    public Action<InterruptSignal>? OnSafetyAbort { get; set; }

    public Action? OnBeforeScan { get; set; }

    public Action? OnAfterScan { get; set; }

    public Action? OnReset { get; set; }

    public InterruptSignal ActiveInterrupt => (InterruptSignal)Volatile.Read(ref _interrupt);

    public long TickCount => Volatile.Read(ref _tickCount);

    public long OverrunCount => Volatile.Read(ref _overrunCount);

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

    /// <summary>與背景 Scan 週期互斥的全站控制指令；完成後同步刷新快照，讓 UI 立即看到最新狀態。</summary>
    public int StartAll()
    {
        lock (_cycleGate)
        {
            if (ActiveInterrupt != InterruptSignal.None)
                return 0;

            var count = Stations.Count(s => s.Start());
            PublishCurrentSnapshot(ActiveInterrupt);
            return count;
        }
    }

    public int StartAllPaused()
    {
        lock (_cycleGate)
        {
            if (ActiveInterrupt != InterruptSignal.None)
                return 0;

            var count = 0;
            foreach (var station in Stations)
            {
                if (!station.Start())
                    continue;

                count++;
                if (station.State == MachineRunState.Running)
                    station.Pause();
            }

            PublishCurrentSnapshot(ActiveInterrupt);
            return count;
        }
    }

    public int PauseAll()
    {
        lock (_cycleGate)
        {
            var count = Stations.Count(s => s.Pause());
            PublishCurrentSnapshot(ActiveInterrupt);
            return count;
        }
    }

    public int ResumeAll()
    {
        lock (_cycleGate)
        {
            if (ActiveInterrupt != InterruptSignal.None)
                return 0;

            var count = Stations.Count(s => s.Resume());
            PublishCurrentSnapshot(ActiveInterrupt);
            return count;
        }
    }

    public int StepAllOnce()
    {
        lock (_cycleGate)
        {
            var signal = LatchInterrupt();
            if (signal != InterruptSignal.None)
            {
                HandleLatchedInterrupt(signal);
                PublishCurrentSnapshot(signal);
                return 0;
            }

            InvokeSafe(OnBeforeScan);
            var count = Stations.Count(s => s.StepOnce());
            PublishCurrentSnapshot(ActiveInterrupt);
            return count;
        }
    }

    /// <summary>重置全站、觸發 OnReset 清理共享狀態，並一併清除中斷锁存，讓機台可在 E-Stop 排除後重新運轉。</summary>
    public int ResetAll()
    {
        lock (_cycleGate)
        {
            var count = Stations.Count(s => s.Reset());
            OnReset?.Invoke();
            ClearInterrupt();
            PublishCurrentSnapshot(ActiveInterrupt);
            return count;
        }
    }

    /// <summary>清除中斷锁存與已處理旗標；TriggerInterrupt 本身維持 100% 無鎖，不受本方法影響。</summary>
    public void ClearInterrupt()
    {
        Volatile.Write(ref _interrupt, 0);
        _interruptHandled = false;
    }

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
            var cycleStart = Stopwatch.GetTimestamp();
            try
            {
                RunCycle(targetCycleMs);
            }
            catch
            {
                // Last-resort guard so an unexpected exception never silently terminates the scan thread.
            }

            if (_stopRequested)
                break;

            var remainingMs = targetCycleMs - Stopwatch.GetElapsedTime(cycleStart).TotalMilliseconds;
            if (remainingMs > 0)
                Thread.Sleep((int)Math.Ceiling(remainingMs));
        }
    }

    private void RunCycle(double? targetCycleMs = null)
    {
        lock (_cycleGate)
        {
            var cycleStart = Stopwatch.GetTimestamp();
            var signal = LatchInterrupt();

            if (signal != InterruptSignal.None)
            {
                HandleLatchedInterrupt(signal);
            }
            else
            {
                InvokeSafe(OnBeforeScan);
                foreach (var station in Stations)
                {
                    if (station.State == MachineRunState.Running)
                        station.Tick();
                }

                InvokeSafe(OnAfterScan);
            }

            var ticks = Interlocked.Increment(ref _tickCount);

            _lastScanTimeMs = Stopwatch.GetElapsedTime(cycleStart).TotalMilliseconds;
            _maxScanTimeMs = Math.Max(_maxScanTimeMs, _lastScanTimeMs);
            _avgScanTimeMs = ticks == 1
                ? _lastScanTimeMs
                : _avgScanTimeMs + EmaAlpha * (_lastScanTimeMs - _avgScanTimeMs);

            if (targetCycleMs is > 0 && _lastScanTimeMs > targetCycleMs.Value)
                Interlocked.Increment(ref _overrunCount);

            PublishCurrentSnapshot(signal);
        }
    }

    private void HandleLatchedInterrupt(InterruptSignal signal)
    {
        if (_interruptHandled)
            return;

        _interruptHandled = true;
        foreach (var station in Stations)
            station.Abort($"SafetyAbort:{signal}");

        try
        {
            OnSafetyAbort?.Invoke(signal);
        }
        catch
        {
            // Safety abort callback faults must not terminate the scan thread.
        }
    }

    private static void InvokeSafe(Action? callback)
    {
        if (callback is null)
            return;

        try
        {
            callback();
        }
        catch
        {
            // Keep scan loop alive even if an external hook throws.
        }
    }

    private void PublishCurrentSnapshot(InterruptSignal signal) =>
        Volatile.Write(ref _snapshot, new SystemRuntimeSnapshot(
            Stations.Select(s => s.CaptureSnapshot()).ToList(),
            Volatile.Read(ref _tickCount),
            _lastScanTimeMs,
            _maxScanTimeMs,
            _avgScanTimeMs,
            signal,
            Volatile.Read(ref _overrunCount)));

    private InterruptSignal LatchInterrupt()
    {
        var signal = ActiveInterrupt;
        if (signal != InterruptSignal.None)
            return signal;

        InterruptSignal? guard;
        try
        {
            guard = PreTickSafetyGuard?.Invoke();
        }
        catch
        {
            guard = InterruptSignal.SafetyGuard;
        }

        if (guard is { } tripped && tripped != InterruptSignal.None)
            Interlocked.CompareExchange(ref _interrupt, (int)tripped, 0);

        return ActiveInterrupt;
    }
}