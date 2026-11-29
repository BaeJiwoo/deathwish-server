using System;
using System.Collections.Generic;
using DeathWish.Protocol;
using UnityEngine;

namespace DeathWish.Client
{
    internal sealed class CombatAudio : IDisposable
    {
        private const uint HALF_CYCLE_UNITS = GaitPlayer.PHASE_UNITS_PER_CYCLE / 2;
        private const float PROBE_START_METERS = 0.15f;
        private const float GROUND_TOLERANCE_METERS = 0.10f;
        private const float MIN_SUPPORT_NORMAL_Y = 0.6f;
        private const float SHOT_RANGE_METERS = 55f;
        private const float STEP_RANGE_METERS = 16f;

        private readonly Dictionary<long, StepSample> _steps = new Dictionary<long, StepSample>();
        private readonly VoicePool _localShots;
        private readonly VoicePool _worldShots;
        private readonly VoicePool _localSteps;
        private readonly VoicePool _worldSteps;
        private readonly AudioClip _rifle;
        private readonly AudioClip[] _footfalls;
        private readonly GameObject _root;

        internal CombatAudio(Transform owner)
        {
            _root = new GameObject("Combat Audio");
            _root.transform.SetParent(owner, false);
            _rifle = Resources.Load<AudioClip>("CombatSounds/Rifle");
            _footfalls = new[] {
                Resources.Load<AudioClip>("CombatSounds/Step1"), Resources.Load<AudioClip>("CombatSounds/Step2"),
                Resources.Load<AudioClip>("CombatSounds/Step3")
            };
            _localShots = new VoicePool(_root.transform, 4, true, SHOT_RANGE_METERS);
            _worldShots = new VoicePool(_root.transform, 12, false, SHOT_RANGE_METERS);
            _localSteps = new VoicePool(_root.transform, 2, true, STEP_RANGE_METERS);
            _worldSteps = new VoicePool(_root.transform, 8, false, STEP_RANGE_METERS);
        }

        internal void PlayShot(Vector3 position, bool isLocal)
        {
            (isLocal ? _localShots : _worldShots).Play(_rifle, position, isLocal ? 0.78f : 0.95f);
        }

        internal void UpdateSteps(long id, uint life, uint phase, bool isWalking, LocomotionMode mode,
            Vector3 feet, bool isLocal)
        {
            bool hadPrevious = _steps.TryGetValue(id, out StepSample previous);
            _steps[id] = new StepSample(life, phase, isWalking);
            if (!isWalking || !hadPrevious || !previous.WasWalking || previous.Life != life)
            {
                return;
            }

            uint advance = unchecked(phase - previous.Phase);
            // The 16.16 clock wraps. Skip resyncs and large gaps instead of replaying missed contacts.
            if (advance >= GaitPlayer.PHASE_UNITS_PER_CYCLE || phase / HALF_CYCLE_UNITS == previous.Phase / HALF_CYCLE_UNITS)
            {
                return;
            }
            // The scene's solid colliders belong to the active map; actors and effects are render-only.
            if (!Physics.Raycast(feet + Vector3.up * PROBE_START_METERS, Vector3.down, out RaycastHit support,
                PROBE_START_METERS + GROUND_TOLERANCE_METERS, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) ||
                support.normal.y < MIN_SUPPORT_NORMAL_Y)
            {
                return;
            }

            int variation = (int)(((ulong)id + phase / HALF_CYCLE_UNITS) % (uint)_footfalls.Length);
            float volume = mode == LocomotionMode.Crouch ? 0.18f : mode == LocomotionMode.Walk ? 0.38f : 0.58f;
            (isLocal ? _localSteps : _worldSteps).Play(_footfalls[variation], feet, volume);
        }

        internal void Remove(long id) => _steps.Remove(id);

        internal void Clear()
        {
            _steps.Clear();
            _localShots.Stop();
            _worldShots.Stop();
            _localSteps.Stop();
            _worldSteps.Stop();
        }

        public void Dispose()
        {
            Clear();
            UnityEngine.Object.Destroy(_root);
        }

        private readonly struct StepSample
        {
            internal readonly uint Life;
            internal readonly uint Phase;
            internal readonly bool WasWalking;

            internal StepSample(uint life, uint phase, bool wasWalking)
            {
                Life = life;
                Phase = phase;
                WasWalking = wasWalking;
            }
        }

        private sealed class VoicePool
        {
            private readonly Transform _parent;
            private readonly AudioSource[] _voices;
            private readonly bool _isLocal;
            private readonly float _rangeMeters;
            private int _next;

            internal VoicePool(Transform parent, int capacity, bool isLocal, float rangeMeters)
            {
                _parent = parent;
                _voices = new AudioSource[capacity];
                _isLocal = isLocal;
                _rangeMeters = rangeMeters;
            }

            internal void Play(AudioClip clip, Vector3 position, float volume)
            {
                if (clip == null)
                {
                    return;
                }
                AudioSource source = _voices[_next];
                if (source == null)
                {
                    var host = new GameObject(_isLocal ? "Local Audio" : "World Audio");
                    host.transform.SetParent(_parent, false);
                    source = host.AddComponent<AudioSource>();
                    source.playOnAwake = false;
                    source.spatialBlend = _isLocal ? 0f : 1f;
                    source.dopplerLevel = 0f;
                    source.rolloffMode = AudioRolloffMode.Linear;
                    source.minDistance = 1f;
                    source.maxDistance = _rangeMeters;
                    _voices[_next] = source;
                }
                _next = (_next + 1) % _voices.Length;
                source.Stop();
                source.transform.position = position;
                source.clip = clip;
                source.volume = volume;
                source.Play();
            }

            internal void Stop()
            {
                foreach (AudioSource source in _voices)
                {
                    if (source != null)
                    {
                        source.Stop();
                        source.clip = null;
                    }
                }
                _next = 0;
            }
        }
    }
}
