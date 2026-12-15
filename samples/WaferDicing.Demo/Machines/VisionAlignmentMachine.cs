using StateMachine.Core;
using WaferDicing.Demo.Simulation;

namespace WaferDicing.Demo.Machines;

public sealed class VisionAlignmentMachine : VisionAlignmentMachineBase
{
    private const int CaptureLatencyMs = 250;

    private readonly IWaferDicingControlStatus _control;
    private readonly AsyncResultSlot<AlignmentResult> _resultSlot;
    private readonly int _attemptIndex;

    private long _sequenceId;
    private AlignmentResult? _lastResult;

    public VisionAlignmentMachine(
        IWaferDicingControlStatus control,
        AsyncResultSlot<AlignmentResult> resultSlot,
        int attemptIndex = 0,
        TimeProvider? timeProvider = null)
        : base(timeProvider: timeProvider)
    {
        ArgumentNullException.ThrowIfNull(control);
        ArgumentNullException.ThrowIfNull(resultSlot);
        ArgumentOutOfRangeException.ThrowIfNegative(attemptIndex);

        _control = control;
        _resultSlot = resultSlot;
        _attemptIndex = attemptIndex;
    }

    protected override StepOutcome OnTriggerCaptureTick(StepContext context)
    {
        if (!_control.DwellElapsed(context))
            return StepOutcome.Stay;

        var armed = _resultSlot.ArmedSequenceId;
        _sequenceId = armed == long.MinValue ? 1 : armed + 1;
        _resultSlot.Arm(_sequenceId);
        return StepOutcome.Next;
    }

    protected override StepOutcome OnWaitResultTick(StepContext context)
    {
        if (_resultSlot.TryConsume(_sequenceId, out var result))
        {
            _lastResult = result;
            return StepOutcome.Next;
        }

        if (_control.VisionMode != SimulatedVisionMode.Timeout
            && context.StepElapsed >= TimeSpan.FromMilliseconds(CaptureLatencyMs)
            && !_resultSlot.HasValue)
        {
            _resultSlot.Publish(_sequenceId, SimulateAlignmentResult());
        }

        return StepOutcome.Stay;
    }

    protected override string EvaluateEvaluateResult(DecisionContext context) =>
        _lastResult is { IsAligned: true } ? EvaluateResultPorts.Aligned : EvaluateResultPorts.Failed;

    private AlignmentResult SimulateAlignmentResult()
    {
        var aligned = _control.VisionMode switch
        {
            SimulatedVisionMode.Pass => true,
            SimulatedVisionMode.RetryThenPass => _attemptIndex >= 1,
            _ => false,
        };

        return new AlignmentResult(aligned, aligned ? 0.0 : 12.0, aligned ? 0.0 : 8.0);
    }
}
