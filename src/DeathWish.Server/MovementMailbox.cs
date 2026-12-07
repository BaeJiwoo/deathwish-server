using System.Numerics;
using DeathWish.Protocol;

namespace DeathWish.Server;

internal sealed class MovementMailbox
{
    internal const int INPUT_TIMEOUT_MS = 250;
    internal const int CONNECTION_TIMEOUT_SECONDS = 15;
    private const float CENTIDEGREES_PER_RADIAN = 18_000f / MathF.PI;
    private bool _barriersSubscribed;
    internal volatile bool IsSkillHudSubscribed;
    private short? _requestedBarrierYaw;
    private bool _requestsEquippedSkill;
    private long _barrierTimestamp;

    private readonly object _sync = new();
    private readonly TimeProvider _timeProvider;
    private const int MAX_PENDING_ACTIONS = 16;
    // A null ray represents one jump press.
    private readonly Queue<CameraRay?> _actions = new();
    private MoveInput _latest;
    private AimAngles? _latestAim;
    private long _receivedTimestamp;
    private long _connectionTimestamp;
    private long _dashTimestamp;
    private Vector3? _dashDirection;
    private bool _hasInput;
    private bool _isClosed;

    internal MovementMailbox(TimeProvider timeProvider)
    {
        _timeProvider = timeProvider;
        _receivedTimestamp = _timeProvider.GetTimestamp();
        _connectionTimestamp = _receivedTimestamp;
    }

    /// <summary>Checks accepted Unity input against a monotonic clock. Called on the world thread.</summary>
    internal bool HasConnectionTimedOut()
    {
        lock (_sync)
        {
            return !_isClosed && _timeProvider.GetElapsedTime(_connectionTimestamp, _timeProvider.GetTimestamp()) >=
                TimeSpan.FromSeconds(CONNECTION_TIMEOUT_SECONDS);
        }
    }

    internal void StartConnectionTimeout()
    {
        lock (_sync)
        {
            _connectionTimestamp = _timeProvider.GetTimestamp();
        }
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
            _connectionTimestamp = _receivedTimestamp;
            _latest = input;
            _latestAim = aim ?? _latestAim;
            bool hasStandingDashPress = (input.Buttons & (MovementButtons.Dash | MovementButtons.Crouch)) == MovementButtons.Dash;
            if (hasStandingDashPress &&
                (!_dashDirection.HasValue || IsExpired(_dashTimestamp, _receivedTimestamp)))
            {
                var direction = new Vector3(input.X, 0, input.Z);
                if (direction == Vector3.Zero && _latestAim.HasValue)
                {
                    float yaw = _latestAim.Value.YawCentidegrees / CENTIDEGREES_PER_RADIAN;
                    direction = new Vector3(MathF.Sin(yaw), 0, MathF.Cos(yaw));
                }
                _dashDirection = direction;
                _dashTimestamp = _receivedTimestamp;
            }
            _hasInput = true;
            return true;
        }
    }

    /// <summary>The world loop reads a copied direction; expired input stays sequenced but produces zero movement.</summary>
    internal Vector3 GetDirection() => GetDirection(out _);

    /// <summary>The world loop takes one atomic movement and aim sample. Aim persists when movement expires.</summary>
    internal Vector3 GetDirection(out AimAngles? aim) => GetDirection(out aim, out _, out _);

    /// <summary>The world loop takes current held input and consumes the first unexpired dash press exactly once.</summary>
    internal Vector3 GetDirection(out AimAngles? aim, out MovementButtons heldButtons, out Vector3? dashDirection)
    {
        lock (_sync)
        {
            aim = _latestAim;
            heldButtons = MovementButtons.None;
            long now = _timeProvider.GetTimestamp();
            dashDirection = _dashDirection.HasValue && !IsExpired(_dashTimestamp, now) ? _dashDirection : null;
            _dashDirection = null;
            if (_isClosed || !_hasInput || IsExpired(_receivedTimestamp, now))
            {
                return Vector3.Zero;
            }

            heldButtons = _latest.Buttons & (MovementButtons.Crouch | MovementButtons.Sprint);
            var direction = new Vector3(_latest.X, 0, _latest.Z);
            return direction.LengthSquared() > 1 ? Vector3.Normalize(direction) : direction;
        }
    }

    private bool IsExpired(long received, long now) =>
        _timeProvider.GetElapsedTime(received, now) >= TimeSpan.FromMilliseconds(INPUT_TIMEOUT_MS);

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

    internal void RequestBarrier(short yawCentidegrees, bool useEquippedSkill = false)
    {
        lock (_sync)
        {
            long now = _timeProvider.GetTimestamp();
            if (_isClosed || !_barriersSubscribed || (_requestedBarrierYaw.HasValue && IsBarrierRequestFresh(now)))
            {
                return;
            }
            _requestedBarrierYaw = yawCentidegrees;
            _requestsEquippedSkill = useEquippedSkill;
            _barrierTimestamp = now;
        }
    }

    /// <summary>The world loop consumes at most one press. Later movement cannot replace its captured yaw.</summary>
    internal bool TryTakeBarrierRequest(out short yawCentidegrees, out bool useEquippedSkill)
    {
        lock (_sync)
        {
            useEquippedSkill = _requestsEquippedSkill;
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
            _dashDirection = null;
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
            _dashDirection = null;
        }
    }
}
