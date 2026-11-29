using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

namespace DeathWish.Client
{
    internal sealed class ClipGaitAnimator : MonoBehaviour
    {
        private PlayableGraph _graph;
        private AnimationMixerPlayable _mixer;
        private const int DIRECTION_COUNT = 8;
        private const float DEGREES_PER_DIRECTION = 45f;
        private static readonly string[] WALK_RESOURCES = {
            "ShooterWalk", "ShooterWalkForwardRight", "ShooterWalkRight", "ShooterWalkBackwardRight",
            "ShooterWalkBackward", "ShooterWalkBackwardLeft", "ShooterWalkLeft", "ShooterWalkForwardLeft"
        };
        private readonly AnimationClipPlayable[] _walks = new AnimationClipPlayable[DIRECTION_COUNT];
        private readonly double[] _durationsSeconds = new double[DIRECTION_COUNT];

        internal static ClipGaitAnimator TryCreate(GameObject model)
        {
            var walks = new AnimationClip[DIRECTION_COUNT];
            for (int index = 0; index < walks.Length; index++)
            {
                walks[index] = Resources.Load<AnimationClip>(WALK_RESOURCES[index]);
                if (walks[index] == null || walks[index].length <= 0f)
                {
                    Debug.LogWarning($"Bob requires {WALK_RESOURCES[index]} animation clip.");
                    return null;
                }
            }
            var stand = Resources.Load<AnimationClip>("ShooterStand");
            if (stand == null)
            {
                Debug.LogWarning("Bob requires ShooterStand animation clip.");
                return null;
            }
            var player = model.AddComponent<ClipGaitAnimator>();
            player.Initialize(walks, stand);
            return player;
        }

        private void Initialize(AnimationClip[] walks, AnimationClip stand)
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
            _mixer = AnimationMixerPlayable.Create(_graph, DIRECTION_COUNT + 1);
            var idle = AnimationClipPlayable.Create(_graph, stand);
            _graph.Connect(idle, 0, _mixer, 0);
            for (int index = 0; index < DIRECTION_COUNT; index++)
            {
                _walks[index] = AnimationClipPlayable.Create(_graph, walks[index]);
                _durationsSeconds[index] = walks[index].length;
                _graph.Connect(_walks[index], 0, _mixer, index + 1);
            }
            _mixer.SetInputWeight(0, 1f);
            output.SetSourcePlayable(_mixer);
            _graph.Play();
        }

        internal void Sample(double phase, float walkWeight, float movementRelativeToAimDegrees)
        {
            // The delayed snapshot timeline drives both the actor's position and its clip time.
            float sector = Mathf.Repeat(movementRelativeToAimDegrees, 360f) / DEGREES_PER_DIRECTION;
            int first = Mathf.FloorToInt(sector);
            int second = (first + 1) % DIRECTION_COUNT;
            float blend = sector - first;
            _mixer.SetInputWeight(0, 1f - walkWeight);
            for (int index = 0; index < DIRECTION_COUNT; index++)
            {
                _walks[index].SetTime(phase * _durationsSeconds[index]);
                float weight = index == first ? 1f - blend : index == second ? blend : 0f;
                _mixer.SetInputWeight(index + 1, walkWeight * weight);
            }
            _graph.Evaluate(0f);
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
