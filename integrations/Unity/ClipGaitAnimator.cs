using System;
using DeathWish.Protocol;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

namespace DeathWish.Client
{
    internal sealed class ClipGaitAnimator : MonoBehaviour
    {
        private const int STAND = 0;
        private const int CROUCH_IDLE = 1;
        private const int DIRECTION_COUNT = 8;
        private const int WALK_START = 2;
        private const int RUN_START = WALK_START + DIRECTION_COUNT;
        private const int CROUCH_WALK_START = RUN_START + DIRECTION_COUNT;
        private const int SPRINT_START = CROUCH_WALK_START + DIRECTION_COUNT;
        private const int CLIP_COUNT = SPRINT_START + DIRECTION_COUNT;
        private const float DEGREES_PER_DIRECTION = 45f;
        private const double CROUCH_IDLE_DURATION_SECONDS = 61d / 30d;
        private static readonly string[] GROUPS = { "ShooterWalk", "ShooterRun", "ShooterCrouchWalk", "ShooterSprint" };
        private static readonly string[] DIRECTION_SUFFIXES = {
            "", "ForwardRight", "Right", "BackwardRight", "Backward", "BackwardLeft", "Left", "ForwardLeft"
        };

        private PlayableGraph _graph;
        private AnimationMixerPlayable _mixer;
        private readonly AnimationClipPlayable[] _motions = new AnimationClipPlayable[CLIP_COUNT];
        private readonly double[] _durationsSeconds = new double[CLIP_COUNT];
        private readonly float[] _weights = new float[CLIP_COUNT];
        private readonly float[] _lastWeights = new float[CLIP_COUNT];

        internal static ClipGaitAnimator TryCreate(GameObject model)
        {
            var clips = new AnimationClip[CLIP_COUNT];
            for (int index = 0; index < clips.Length; index++)
            {
                string name;
                if (index < WALK_START)
                {
                    name = index == STAND ? "ShooterStand" : "ShooterCrouchIdle";
                }
                else
                {
                    int motion = index - WALK_START;
                    name = GROUPS[motion / DIRECTION_COUNT] + DIRECTION_SUFFIXES[motion % DIRECTION_COUNT];
                }
                clips[index] = Resources.Load<AnimationClip>(name);
                if (clips[index] == null || clips[index].length <= 0f)
                {
                    Debug.LogWarning($"Bob requires the {name} animation clip.");
                    return null;
                }
            }

            var player = model.AddComponent<ClipGaitAnimator>();
            player.Initialize(clips);
            return player;
        }

        private void Initialize(AnimationClip[] clips)
        {
            var animator = GetComponent<Animator>();
            if (animator == null)
            {
                animator = gameObject.AddComponent<Animator>();
            }
            animator.applyRootMotion = false;
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;

            _graph = PlayableGraph.Create("Bob locomotion");
            _graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
            var output = AnimationPlayableOutput.Create(_graph, "Lower body", animator);
            _mixer = AnimationMixerPlayable.Create(_graph, clips.Length);
            for (int index = 0; index < clips.Length; index++)
            {
                _motions[index] = AnimationClipPlayable.Create(_graph, clips[index]);
                _durationsSeconds[index] = clips[index].length;
                _graph.Connect(_motions[index], 0, _mixer, index);
            }
            _mixer.SetInputWeight(STAND, 1f);
            _lastWeights[STAND] = 1f;
            output.SetSourcePlayable(_mixer);
            _graph.Play();
        }

        internal void Sample(double phase, GaitPlayer previous, GaitPlayer next, float fraction,
            float movementRelativeToAimDegrees, double serverTimeSeconds)
        {
            float sector = Mathf.Repeat(movementRelativeToAimDegrees, 360f) / DEGREES_PER_DIRECTION;
            int direction = Mathf.FloorToInt(sector) % DIRECTION_COUNT;
            float directionFraction = sector - Mathf.Floor(sector);
            Array.Clear(_weights, 0, _weights.Length);
            AddPose(previous, 1f - fraction, direction, directionFraction);
            AddPose(next, fraction, direction, directionFraction);

            for (int index = 0; index < _motions.Length; index++)
            {
                float weight = _weights[index];
                if (weight != _lastWeights[index])
                {
                    _mixer.SetInputWeight(index, weight);
                    _lastWeights[index] = weight;
                }
                if (weight > 0f)
                {
                    // Locomotion cycles are distance-driven, while crouched idle follows the snapshot clock.
                    double clipPhase = index == CROUCH_IDLE
                        ? serverTimeSeconds % CROUCH_IDLE_DURATION_SECONDS / CROUCH_IDLE_DURATION_SECONDS : phase;
                    _motions[index].SetTime(clipPhase * _durationsSeconds[index]);
                }
            }
            _graph.Evaluate(0f);
        }

        private void AddPose(GaitPlayer gait, float weight, int direction, float directionFraction)
        {
            if (!gait.IsWalking)
            {
                _weights[gait.Mode == LocomotionMode.Crouch ? CROUCH_IDLE : STAND] += weight;
                return;
            }

            int start = gait.Mode switch
            {
                LocomotionMode.Sprint => RUN_START,
                LocomotionMode.Crouch => CROUCH_WALK_START,
                LocomotionMode.Dash => SPRINT_START,
                _ => WALK_START
            };
            _weights[start + direction] += weight * (1f - directionFraction);
            _weights[start + (direction + 1) % DIRECTION_COUNT] += weight * directionFraction;
        }

        private void OnDestroy()
        {
            if (_graph.IsValid())
            {
                _graph.Destroy();
            }
        }
    }
}
