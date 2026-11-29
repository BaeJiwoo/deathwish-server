using System.Numerics;
using DeathWish.Protocol;

namespace DeathWish.Server;

internal sealed class MovementMailbox
{
    internal const int INPUT_TIMEOUT_MS = 250;
    private bool _barriersSubscribed;
    private short? _requestedBarrierYaw;
    private long _barrierTimestamp;

    private readonly object _sync = new();
    private readonly TimeProvider _timeProvider;
    private const int MAX_PENDING_ACTIONS = 16;
    // A null ray represents one jump press.
    private readonly Queue<CameraRay?> _actions = new();
    private MoveInput _latest;
    private AimAngles? _latestAim;
    private long _receivedTimestamp;
    private bool _hasInput;
    private bool _isClosed;

    internal MovementMailbox(TimeProvider timeProvider)
    {
        _timeProvider = timeProvider;
    }

    /// <summary>Thread-safe latest-input replacement. Rejected sequences do not refresh the receive timestamp.</summary>
    internal bool TrySetInput(MoveInput input, AimAngles? aim = null)
    {
        input.Validate();
        lock (_sync)
        {
            if (_isClosed || (_hasInput && !MoveInput.IsNewerSequence(input.Sequence, _latest.Sequence)))
            {
                return false;
            }

            _receivedTimestamp = _timeProvider.GetTimestamp();
            _latest = input;
            _latestAim = aim ?? _latestAim;
            _hasInput = true;
            return true;
        }
    }

    /// <summary>The world loop reads a copied direction; expired input stays sequenced but produces zero movement.</summary>
    internal Vector3 GetDirection() => GetDirection(out _);

    /// <summary>The world loop takes one atomic movement and aim sample. Aim persists when movement expires.</summary>
    internal Vector3 GetDirection(out AimAngles? aim)
    {
        lock (_sync)
        {
            aim = _latestAim;
            if (_isClosed || !_hasInput)
            {
                return Vector3.Zero;
            }

            TimeSpan age = _timeProvider.GetElapsedTime(_receivedTimestamp, _timeProvider.GetTimestamp());
            if (age >= TimeSpan.FromMilliseconds(INPUT_TIMEOUT_MS))
            {
                return Vector3.Zero;
            }

            var direction = new Vector3(_latest.X, 0, _latest.Z);
            return direction.LengthSquared() > 1 ? Vector3.Normalize(direction) : direction;
        }
    }

    internal void EnqueueAction(CameraRay? ray)
    {
        lock (_sync)
        {
            if (_isClosed)
            {
                return;
            }
            if (_actions.Count >= MAX_PENDING_ACTIONS)
            {
                throw new InvalidDataException("Too many pending player actions.");
            }
            _actions.Enqueue(ray);
        }
    }

    internal bool BarriersSubscribed
    {
        get { lock (_sync) { return _barriersSubscribed; } }
    }

    internal void SubscribeBarriers()
    {
        lock (_sync)
        {
            _barriersSubscribed = !_isClosed;
        }
    }

    internal void RequestBarrier(short yawCentidegrees)
    {
        lock (_sync)
        {
            long now = _timeProvider.GetTimestamp();
            if (_isClosed || !_barriersSubscribed || (_requestedBarrierYaw.HasValue && IsBarrierRequestFresh(now)))
            {
                return;
            }
            _requestedBarrierYaw = yawCentidegrees;
            _barrierTimestamp = now;
        }
    }

    /// <summary>The world loop consumes at most one press. Later movement cannot replace its captured yaw.</summary>
    internal bool TryTakeBarrierRequest(out short yawCentidegrees)
    {
        lock (_sync)
        {
            yawCentidegrees = _requestedBarrierYaw.GetValueOrDefault();
            bool hasPress = _requestedBarrierYaw.HasValue && IsBarrierRequestFresh(_timeProvider.GetTimestamp());
            _requestedBarrierYaw = null;
            return hasPress;
        }
    }

    private bool IsBarrierRequestFresh(long now) =>
        _timeProvider.GetElapsedTime(_barrierTimestamp, now) < TimeSpan.FromMilliseconds(INPUT_TIMEOUT_MS);

    internal bool TryTakeAction(out CameraRay? ray)
    {
        lock (_sync)
        {
            return _actions.TryDequeue(out ray);
        }
    }

    /// <summary>The world loop discards dead-player input and counts shots that still need a FIFO reply.</summary>
    internal int DiscardDeadInput()
    {
        lock (_sync)
        {
            int rejectedShots = 0;
            _requestedBarrierYaw = null;
            while (_actions.TryDequeue(out CameraRay? action))
            {
                if (action.HasValue)
                {
                    rejectedShots++;
                }
            }
            _latest = new MoveInput(_latest.Sequence, 0, 0);
            _latestAim = null;
            return rejectedShots;
        }
    }

    internal void Close()
    {
        lock (_sync)
        {
            _isClosed = true;
            _barriersSubscribed = false;
            _requestedBarrierYaw = null;
            _actions.Clear();
            _hasInput = false;
            _latest = default;
            _latestAim = null;
        }
    }
}
