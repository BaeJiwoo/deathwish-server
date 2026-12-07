using System.Diagnostics.CodeAnalysis;

using DeathWish.Protocol;

namespace DeathWish.Server;

internal sealed class WorldCommandQueue
{
    private readonly object _sync = new();
    private readonly Queue<WorldCommand> _commands = new();
    private readonly HashSet<WorldAdmission> _admissions = new();
    private readonly int _capacity;
    private readonly TimeProvider _timeProvider;
    private bool _accepting = true;
    private bool _teamAdmissionLocked;

    /// <summary>The world loop seals its current roster atomically with joins and departures.</summary>
    internal bool TrySealTeamRoster(IEnumerable<WorldAdmission> roster)
    {
        lock (_sync)
        {
            if (_commands.Count != 0 || _admissions.Any(a => a.IsDeparted || a.Session.IsDisconnected) ||
                !_admissions.SetEquals(roster))
            {
                return false;
            }
            _teamAdmissionLocked = true;
            return true;
        }
    }

    internal void ReopenTeamRoster()
    {
        lock (_sync)
        {
            _teamAdmissionLocked = false;
        }
    }

    internal int PendingCount { get { lock (_sync) return _commands.Count; } }
    internal int AdmissionCount { get { lock (_sync) return _admissions.Count; } }
    internal bool IsAccepting { get { lock (_sync) return _accepting; } }

    internal bool HasAdmissionCapacity(int reservedSeats)
    {
        lock (_sync)
        {
            return _accepting && _admissions.Count + reservedSeats < _capacity;
        }
    }

    internal WorldCommandQueue(int capacity, TimeProvider? timeProvider = null)
    {
        if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
        _capacity = capacity;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    internal bool TryEnqueueJoin(IWorldSession session, [NotNullWhen(true)] out WorldAdmission? admission,
        SnapshotMode mode = SnapshotMode.Positions, CharacterId? character = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        lock (_sync)
        {
            admission = null;
            if (!_accepting || _teamAdmissionLocked || session.IsDisconnected || _admissions.Count >= _capacity)
            {
                return false;
            }

            admission = new WorldAdmission(session, _timeProvider, mode, character);
            _admissions.Add(admission);
            _commands.Enqueue(new WorldCommand(WorldCommandType.Join, admission));
            return true;
        }
    }

    internal void EnqueueLeave(WorldAdmission admission)
    {
        lock (_sync)
        {
            if (!_admissions.Contains(admission) || admission.IsDeparted) return;

            // Every reservation permits one Join and one Leave; pending commands never exceed twice capacity.
            admission.MarkDeparted();
            _commands.Enqueue(new WorldCommand(WorldCommandType.Leave, admission));
        }
    }

    internal bool TryDequeue(out WorldCommand command)
    {
        lock (_sync) return _commands.TryDequeue(out command);
    }

    internal void Release(WorldAdmission admission)
    {
        lock (_sync) _admissions.Remove(admission);
    }

    internal void Complete()
    {
        lock (_sync)
        {
            _accepting = false;
            foreach (WorldAdmission admission in _admissions) admission.MarkDeparted();
            _commands.Clear();
            _admissions.Clear();
        }
    }
}
