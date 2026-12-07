using System.Numerics;
using DeathWish.Protocol;
using DeathWish.Server.Physics;

namespace DeathWish.Server;

public sealed partial class GameWorld
{
    private const long COUNTDOWN_MICROSECONDS = 3_000_000;
    private const long MATCH_DURATION_MICROSECONDS = 300_000_000;
    private const long CLOCK_UPDATE_MICROSECONDS = 250_000;
    private readonly Dictionary<MatchTeam, SpawnMarker[]> _teamSpawns = new();

    private volatile MatchPhase _teamPhase;
    private MatchTeam _winner;
    private long _matchId;
    private long _deadlineMicroseconds;
    private long _nextClockUpdateMicroseconds;
    private int _blueKills;
    private int _redKills;
    private bool _teamStateDirty;
    private bool IsTeamWorld => RoomId == JoinRoomRequest.TEAM_ROOM_ID;
    internal bool IsTeamAdmissionLocked => _teamPhase is MatchPhase.Playing or MatchPhase.Finished;

    private SpawnMarker? ChooseTeamSpawn(MatchTeam team)
    {
        SpawnMarker[] markers = _teamSpawns[team];
        var living = _players.Values.Where(player => player.State.IsAlive).ToArray();
        var occupied = living.Select(player => player.State.Position).ToArray();
        var enemies = living.Where(player => player.Team != team).Select(player => player.State.Position).ToArray();
        var positions = markers.Select(marker => marker.Position).ToArray();
        int index = SpawnSelector.Select(positions, occupied, HasTerrainLineOfSight, _spawnRotation, enemies);
        _spawnRotation = (_spawnRotation + 1) % markers.Length;
        return index < 0 ? null : markers[index];
    }

    private MatchTeam NextTeam()
    {
        int blue = _players.Values.Count(p => p.Team == MatchTeam.Blue);
        return blue <= _players.Count - blue ? MatchTeam.Blue : MatchTeam.Red;
    }

    private void UpdateTeamPhase(bool rosterChanged)
    {
        if (_players.Count == 0)
        {
            if (_matchId == 0)
            {
                return;
            }
            Commands.ReopenTeamRoster();
            _matchId = 0;
            _blueKills = 0;
            _redKills = 0;
            _winner = MatchTeam.None;
            _teamPhase = MatchPhase.Waiting;
            _deadlineMicroseconds = 0;
            return;
        }
        if (_matchId == 0)
        {
            _matchId = _lastPlayerId;
        }
        if (IsTeamAdmissionLocked)
        {
            if (_teamPhase == MatchPhase.Playing && rosterChanged)
            {
                bool blue = _players.Values.Any(p => p.Team == MatchTeam.Blue);
                bool red = _players.Values.Any(p => p.Team == MatchTeam.Red);
                if (!blue || !red)
                {
                    FinishTeamMatch(blue ? MatchTeam.Blue : MatchTeam.Red);
                }
            }
            return;
        }
        bool full = _players.Count == TeamMatchState.CAPACITY &&
            _players.Keys.All(a => !a.IsDeparted && !a.Session.IsDisconnected);
        if (!full)
        {
            _teamPhase = MatchPhase.Waiting;
            _deadlineMicroseconds = 0;
        }
        else if (_teamPhase == MatchPhase.Waiting || rosterChanged)
        {
            _teamPhase = MatchPhase.Countdown;
            _deadlineMicroseconds = SimulationTimeMicroseconds + COUNTDOWN_MICROSECONDS;
        }
        else if (SimulationTimeMicroseconds >= _deadlineMicroseconds && Commands.TrySealTeamRoster(_players.Keys))
        {
            DiscardLobbyInput();
            _teamPhase = MatchPhase.Playing;
            _deadlineMicroseconds = SimulationTimeMicroseconds + MATCH_DURATION_MICROSECONDS;
            _teamStateDirty = true;
        }
    }

    private void DiscardLobbyInput()
    {
        foreach (WorldAdmission admission in _players.Keys)
        {
            int shots = admission.Movement.DiscardDeadInput();
            for (int i = 0; i < shots; i++)
            {
                admission.Session.Send(ActionCodec.EncodeResult("Raycast rejected: match inactive"));
            }
        }
    }

    private void FinishTeamMatch(MatchTeam winner)
    {
        _winner = winner;
        _teamPhase = MatchPhase.Finished;
        _teamStateDirty = true;
    }

    private void FinishAndPublishTeamMatch(bool rosterChanged)
    {
        if (_players.Count == 0)
        {
            return;
        }
        if (_teamPhase == MatchPhase.Playing && SimulationTimeMicroseconds >= _deadlineMicroseconds)
        {
            FinishTeamMatch(_blueKills == _redKills ? MatchTeam.None :
                _blueKills > _redKills ? MatchTeam.Blue : MatchTeam.Red);
        }
        if (_teamPhase == MatchPhase.Finished && !_teamStateDirty)
        {
            return;
        }
        bool needsClock = _teamPhase is MatchPhase.Playing or MatchPhase.Countdown;
        if (!rosterChanged && !_teamStateDirty && (!needsClock || SimulationTimeMicroseconds < _nextClockUpdateMicroseconds))
        {
            return;
        }
        _nextClockUpdateMicroseconds = SimulationTimeMicroseconds + CLOCK_UPDATE_MICROSECONDS;
        _teamStateDirty = false;
        var slots = new long[TeamMatchState.CAPACITY];
        int blue = 0;
        int red = JoinRoomRequest.TEAM_SIZE;
        foreach (WorldPlayer player in _players.Values)
        {
            int index = player.Team == MatchTeam.Blue ? blue++ : red++;
            slots[index] = player.State.PlayerId;
        }
        byte[] frame = new TeamMatchState(_matchId, SimulationTimeMicroseconds, _deadlineMicroseconds, _teamPhase, _winner,
            _blueKills, _redKills, slots).Encode();
        foreach (WorldAdmission admission in _players.Keys)
        {
            admission.Session.Send(frame);
        }
    }
}
