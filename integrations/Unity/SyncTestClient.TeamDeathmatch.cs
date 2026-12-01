using System;
using System.Collections.Generic;
using System.Runtime.Serialization;
using DeathWish.Protocol;
using UnityEngine;

namespace DeathWish.Client
{
    public sealed partial class SyncTestClient
    {
        private const float CLOSE_CAMERA_DISTANCE_METERS = 1.65f;
        private const float PLAYER_HEIGHT_METERS = 1.8f;
        private const float PLAYER_DIAMETER_METERS = 0.65f;
        private const float ARENA_FIRE_INTERVAL_SECONDS = 0.23f;
        private const float SHOT_STATUS_SECONDS = 0.65f;
        private const float REMOTE_HEADING_THRESHOLD_METERS = 0.002f;
        private readonly Dictionary<long, ArenaWeaponVisual> _arenaWeapons = new Dictionary<long, ArenaWeaponVisual>();
        private ArenaWeaponVisual _cameraWeapon;
        private Transform _localBody;
        private Mesh _arenaBodyMesh;
        private readonly Dictionary<long, MatchPlayer> _matchPlayers = new Dictionary<long, MatchPlayer>();
        private readonly Dictionary<long, long> _respawnSnapshotTicks = new Dictionary<long, long>();
        private TeamDeathmatchHud _matchHud;
        private MatchState _matchState;
        private bool _isTeamDeathmatch;
        private bool _isScoreboardOpen;
        private MapSpawn[] _arenaSpawns = Array.Empty<MapSpawn>();
        private Material _redMaterial;
        private Material _blueMaterial;
        private Material _weaponMaterial;
        private Material _weaponAccentMaterial;
        private Material _muzzleFlashMaterial;
        private float _nextShotSeconds;
        private float _shotStatusUntilSeconds;
        private ArenaShotOutcome _shotOutcome;

        [DataContract]
        private sealed class MapSpawn
        {
            [DataMember(Name = "position", IsRequired = true)] public float[] Position { get; set; }
            [DataMember(Name = "forward", IsRequired = true)] public float[] Forward { get; set; }
        }

        private void ReadMatchUpdates()
        {
            MatchState state = _client.LatestMatchState;
            if (state != null && state != _matchState)
            {
                ApplyMatchState(state);
            }
            while (_client.TryReadKillEvent(out KillEvent kill))
            {
                _matchHud.AddKill(kill, Time.unscaledTime);
            }
            while (_client.TryReadArenaShot(out ArenaShot shot))
            {
                ShowArenaShot(shot);
            }
            _matchHud.ExpireKills(Time.unscaledTime);
        }

        private void ShowArenaShot(ArenaShot shot)
        {
            float nowSeconds = Time.unscaledTime;
            Vector3 origin = new Vector3(shot.OriginMeters.X, shot.OriginMeters.Y, shot.OriginMeters.Z);
            Vector3 end = new Vector3(shot.EndMeters.X, shot.EndMeters.Y, shot.EndMeters.Z);
            Vector3 trailStart = origin;
            _arenaWeapons.TryGetValue(shot.ShooterPlayerId, out ArenaWeaponVisual weapon);
            if (shot.ShooterPlayerId == _playerId)
            {
                _shotOutcome = shot.Outcome;
                _shotStatusUntilSeconds = nowSeconds + SHOT_STATUS_SECONDS;
                if (_cameraWeapon?.IsVisible == true)
                {
                    weapon = _cameraWeapon;
                }
            }
            else if (weapon != null)
            {
                weapon.Fire(nowSeconds, (end - origin).normalized);
                PoseArenaWeapon(_markers[shot.ShooterPlayerId], weapon, false, nowSeconds);
            }

            if (weapon?.IsVisible == true)
            {
                trailStart = weapon.MuzzlePosition;
            }
            if (shot.ShooterPlayerId != _playerId)
            {
                _worldAudio?.PlayShot(trailStart, false);
            }
            _feedback?.ShowArenaShot(origin, end, trailStart, shot.Outcome, nowSeconds);
        }

        private void ApplyMatchState(MatchState state)
        {
            foreach (MatchPlayer player in state.Players)
            {
                bool hasRespawned = player.Health > 0 && _matchPlayers.TryGetValue(player.PlayerId, out MatchPlayer prior) &&
                    (prior.Health == 0 || player.Deaths > prior.Deaths);
                if (hasRespawned)
                {
                    _blendStarts.Remove(player.PlayerId);
                    if (_lastTick < state.ServerTick)
                    {
                        _respawnSnapshotTicks[player.PlayerId] = state.ServerTick;
                    }
                    else if (player.PlayerId == _playerId && _positions.TryGetValue(_playerId, out Vector3 spawn))
                    {
                        _yawDegrees = ArenaSpawnYaw(spawn);
                    }
                }
            }
            _matchState = state;
            _matchPlayers.Clear();
            foreach (MatchPlayer player in state.Players)
            {
                _matchPlayers.Add(player.PlayerId, player);
            }
            if (_matchPlayers.TryGetValue(_playerId, out MatchPlayer self))
            {
                SetLocalHealth((byte)self.Health);
                _matchHud.SetMatch(state, self);
                if (self.Health == 0 || state.Phase != MatchPhase.Playing)
                {
                    _actions.Clear();
                }
            }
        }

        private void SetScoreboardOpen(bool isOpen)
        {
            isOpen = isOpen && _isTeamDeathmatch && _matchState != null;
            if (isOpen == _isScoreboardOpen)
            {
                return;
            }

            _isScoreboardOpen = isOpen;
            if (isOpen)
            {
                _actions.Clear();
                _nextInputSeconds = 0;
            }
            _matchHud.SetScoreboardVisible(isOpen);
        }

        private bool CanPlay()
        {
            return !_isTeamDeathmatch ||
                (_matchState?.Phase == MatchPhase.Playing && CanShowMatchPlayer(_playerId));
        }

        private bool CanShowMatchPlayer(long playerId)
        {
            return _matchPlayers.TryGetValue(playerId, out MatchPlayer player) && player.Health > 0 &&
                (!_respawnSnapshotTicks.TryGetValue(playerId, out long tick) || _lastTick >= tick);
        }

        private void ApplySnapshot(WorldSnapshot snapshot, double nowSeconds)
        {
            // If a target arrives early, continue from the current blend to keep the path continuous.
            float fraction = BlendFraction(nowSeconds);
            bool isLocalRespawn = _respawnSnapshotTicks.TryGetValue(_playerId, out long localSpawnTick) &&
                snapshot.ServerTick >= localSpawnTick;
            foreach (var player in _positions)
            {
                bool hasPlayerLeftMatch = _matchState != null &&
                    !_matchPlayers.ContainsKey(player.Key);
                bool hasRespawned =
                    _respawnSnapshotTicks.TryGetValue(player.Key, out long spawnTick) && snapshot.ServerTick >= spawnTick;
                if (hasPlayerLeftMatch || hasRespawned)
                {
                    _blendStarts.Remove(player.Key);
                    _respawnSnapshotTicks.Remove(player.Key);
                }
                else
                {
                    _blendStarts[player.Key] = DisplayPosition(player.Key, player.Value, fraction);
                }
            }
            _blendStartSeconds = nowSeconds;
            SetPositions(snapshot);
            if (isLocalRespawn && _positions.TryGetValue(_playerId, out Vector3 spawn))
            {
                _yawDegrees = ArenaSpawnYaw(spawn);
            }
        }

        private float ArenaSpawnYaw(Vector3 position)
        {
            float nearestDistance = float.PositiveInfinity;
            float yaw = 0;
            foreach (MapSpawn spawn in _arenaSpawns)
            {
                var spawnPosition = new Vector3(spawn.Position[0], spawn.Position[1], spawn.Position[2]);
                float distance = (position - spawnPosition).sqrMagnitude;
                if (distance < nearestDistance)
                {
                    nearestDistance = distance;
                    yaw = Mathf.Atan2(spawn.Forward[0], spawn.Forward[2]) * Mathf.Rad2Deg;
                }
            }
            return yaw;
        }

        private void PoseArenaWeapon(Transform marker, ArenaWeaponVisual weapon, bool isLocalPlayer, float nowSeconds)
        {
            float pitchDegrees = isLocalPlayer ? _pitchDegrees : 0f;
            if (!isLocalPlayer && weapon.TryGetFiringDirection(nowSeconds, out Vector3 direction))
            {
                var heading = new Vector3(direction.x, 0f, direction.z);
                if (heading.sqrMagnitude > 0.001f)
                {
                    marker.rotation = Quaternion.LookRotation(heading);
                }
                pitchDegrees = -Mathf.Asin(Mathf.Clamp(direction.y, -1f, 1f)) * Mathf.Rad2Deg;
            }
            weapon.Pose(ArenaWeaponVisual.RightMountMeters, pitchDegrees, 1f, nowSeconds);
        }

        private void UpdateLocalWeaponView(float cameraDistanceMeters, float nowSeconds)
        {
            bool useCloseCameraWeapon = CanShowMatchPlayer(_playerId) &&
                cameraDistanceMeters < CLOSE_CAMERA_DISTANCE_METERS;
            _cameraWeapon.IsVisible = useCloseCameraWeapon;
            if (_localBody != null)
            {
                _localBody.gameObject.SetActive(!useCloseCameraWeapon);
            }
            if (_arenaWeapons.TryGetValue(_playerId, out ArenaWeaponVisual weapon))
            {
                weapon.IsVisible = !useCloseCameraWeapon;
            }
            if (useCloseCameraWeapon)
            {
                _cameraWeapon.Pose(new Vector3(0.24f, -0.22f, 0.51f), 0f, 0.58f, nowSeconds);
            }
        }

        private void RenderNameplates()
        {
            foreach (var marker in _markers)
            {
                if (marker.Key != _playerId && marker.Value.gameObject.activeSelf &&
                    _matchPlayers.TryGetValue(marker.Key, out MatchPlayer player))
                {
                    Color color = player.Team == TeamId.Red ? TeamDeathmatchHud.RedAccent : TeamDeathmatchHud.BlueAccent;
                    _matchHud.ShowNameplate(player, marker.Value.position, _sceneCamera, color);
                }
            }
        }

        private ArenaWeaponVisual CreateWeaponVisual(Transform parent, string name)
        {
            return new ArenaWeaponVisual(parent, name, _boxMesh, _weaponMaterial, _weaponAccentMaterial,
                _muzzleFlashMaterial);
        }

        private void RefreshArenaAimResult()
        {
            _aimResult.color = Color.white;
            if (!CanPlay())
            {
                _aimResult.text = string.Empty;
                return;
            }
            if (Time.unscaledTime >= _shotStatusUntilSeconds)
            {
                _aimResult.text = "LMB  Fire";
                return;
            }
            _aimResult.text = _shotOutcome switch
            {
                ArenaShotOutcome.Damage => "Hit",
                ArenaShotOutcome.PlayerContact => "No damage",
                ArenaShotOutcome.Terrain => "Cover",
                _ => "Miss"
            };
            if (_shotOutcome == ArenaShotOutcome.Damage)
            {
                _aimResult.color = new Color32(137, 255, 155, 255);
            }
        }

        private void CreateArenaMaterials()
        {
            _arenaBodyMesh = Resources.GetBuiltinResource<Mesh>("Cylinder.fbx");
            _redMaterial = new Material(_localMaterial) { color = TeamDeathmatchHud.RedAccent };
            _blueMaterial = new Material(_localMaterial) { color = TeamDeathmatchHud.BlueAccent };
            _weaponMaterial = new Material(_localMaterial) { color = new Color32(49, 64, 79, 255) };
            _weaponAccentMaterial = new Material(_localMaterial) { color = new Color32(241, 165, 49, 255) };
            _muzzleFlashMaterial = new Material(_localMaterial) { color = new Color32(255, 231, 128, 255) };
            _cameraWeapon = CreateWeaponVisual(_viewCamera, "Close camera weapon");
            _cameraWeapon.IsVisible = false;
        }

        private float ArenaCameraSide(Quaternion orbit)
        {
            float chestHeight = ArenaWeaponVisual.RightMountMeters.y - _shoulderCamera.HeightMeters;
            float chestDepth = _shoulderCamera.DistanceMeters + chestHeight * (orbit * Vector3.forward).y;
            float halfWidth = Mathf.Max(0f, chestDepth) * Mathf.Tan(_sceneCamera.fieldOfView * 0.5f * Mathf.Deg2Rad) * _sceneCamera.aspect;
            return _shoulderCamera.GetArenaSideMeters(halfWidth);
        }

        private void RenderArenaPlayer(long id, Vector3 position, float fraction, bool isLocal, float nowSeconds)
        {
            _markers.TryGetValue(id, out Transform marker);
            if (!CanShowMatchPlayer(id))
            {
                if (marker != null)
                {
                    marker.gameObject.SetActive(false);
                }
                _matchHud.HideNameplate(id);
                return;
            }

            Vector3 display = DisplayPosition(id, position, fraction);
            if (marker == null)
            {
                marker = new GameObject(isLocal ? $"Me {id}" : $"Player {id}").transform;
                marker.SetParent(transform, false);
                marker.position = position;
                marker.rotation = Quaternion.Euler(0f, ArenaSpawnYaw(position), 0f);
                Material material = _matchPlayers[id].Team == TeamId.Red ? _redMaterial : _blueMaterial;
                Bounds bounds = _arenaBodyMesh.bounds;
                var scale = new Vector3(PLAYER_DIAMETER_METERS / bounds.size.x, PLAYER_HEIGHT_METERS / bounds.size.y,
                    PLAYER_DIAMETER_METERS / bounds.size.z);
                Vector3 offset = Vector3.up * (PLAYER_HEIGHT_METERS / 2) - Vector3.Scale(bounds.center, scale);
                Transform body = CreateVisual("Body", _arenaBodyMesh, marker, offset, scale, material).transform;
                if (isLocal)
                {
                    _localBody = body;
                }
                _markers.Add(id, marker);
                _arenaWeapons.Add(id, CreateWeaponVisual(marker, "Gun"));
            }

            Vector3 travel = display - marker.position;
            travel.y = 0;
            if (isLocal)
            {
                marker.rotation = Quaternion.Euler(0f, _yawDegrees, 0f);
            }
            else if (!marker.gameObject.activeSelf)
            {
                marker.rotation = Quaternion.Euler(0f, ArenaSpawnYaw(display), 0f);
            }
            else if (travel.sqrMagnitude > REMOTE_HEADING_THRESHOLD_METERS * REMOTE_HEADING_THRESHOLD_METERS)
            {
                marker.rotation = Quaternion.LookRotation(travel);
            }
            marker.gameObject.SetActive(true);
            marker.position = display;
            PoseArenaWeapon(marker, _arenaWeapons[id], isLocal, nowSeconds);
        }

        private void ResetArena()
        {
            _isTeamDeathmatch = false;
            _isScoreboardOpen = false;
            _matchState = null;
            _matchPlayers.Clear();
            _respawnSnapshotTicks.Clear();
            _arenaWeapons.Clear();
            _localBody = null;
            _nextShotSeconds = 0;
            _shotStatusUntilSeconds = 0;
            if (_cameraWeapon != null)
            {
                _cameraWeapon.Reset();
                _cameraWeapon.IsVisible = false;
            }
            _matchHud?.Reset();
        }
    }
}
