using UnityEngine;
using UnityEngine.UI;

namespace DeathWish.Client
{
    internal sealed class CrosshairHitFeedback : MonoBehaviour
    {
        private const float MARKER_SECONDS = 0.18f;
        private const float HOLD_SECONDS = 0.07f;
        private const int SAMPLE_RATE_HZ = 44100;
        private static readonly Color HeadColor = new Color32(255, 61, 64, 255);
        [SerializeField] private CanvasGroup _marker = null;
        [SerializeField] private Image[] _strokes = null;
        [SerializeField] private AudioSource _audio = null;
        private AudioClip _bodyTick;
        private AudioClip _headTick;
        private float _shownAt;

        private void Awake()
        {
            _bodyTick = MakeTick("Body hit", 0.05f, 1250f, 850f);
            _headTick = MakeTick("Head hit", 0.075f, 1850f, 2800f);
        }

        private static AudioClip MakeTick(string name, float seconds, float startHz, float endHz)
        {
            var samples = new float[Mathf.RoundToInt(seconds * SAMPLE_RATE_HZ)];
            float phase = 0f;
            for (int i = 0; i < samples.Length; i++)
            {
                float progress = (float)i / (samples.Length - 1);
                phase += 2f * Mathf.PI * Mathf.Lerp(startHz, endHz, progress) / SAMPLE_RATE_HZ;
                float attack = Mathf.Min(1f, progress * 35f);
                float decay = (1f - progress) * Mathf.Exp(-4f * progress);
                samples[i] = attack * decay * (0.75f * Mathf.Sin(phase) + 0.25f * Mathf.Sin(phase * 2f));
            }
            var clip = AudioClip.Create(name, samples.Length, 1, SAMPLE_RATE_HZ, false);
            clip.SetData(samples, 0);
            return clip;
        }

        public void Show(ShotTarget target, float now)
        {
            if (target != ShotTarget.Head && target != ShotTarget.Body)
            {
                return;
            }
            bool head = target == ShotTarget.Head;
            foreach (Image stroke in _strokes)
            {
                stroke.color = head ? HeadColor : Color.white;
            }
            _shownAt = now;
            _marker.alpha = 1f;
            _marker.gameObject.SetActive(true);
            if (_audio.isActiveAndEnabled)
            {
                _audio.PlayOneShot(head ? _headTick : _bodyTick);
            }
        }

        public void Render(float now)
        {
            if (!_marker.gameObject.activeSelf)
            {
                return;
            }
            float age = now - _shownAt;
            _marker.alpha = 1f - Mathf.InverseLerp(HOLD_SECONDS, MARKER_SECONDS, age);
            if (age >= MARKER_SECONDS)
            {
                Clear();
            }
        }

        public void Clear()
        {
            if (_marker != null)
            {
                _marker.gameObject.SetActive(false);
            }
        }

        private void OnDestroy()
        {
            Object.Destroy(_bodyTick);
            Object.Destroy(_headTick);
        }
    }
}
