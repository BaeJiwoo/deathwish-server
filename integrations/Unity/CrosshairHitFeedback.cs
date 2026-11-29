using UnityEngine;
using UnityEngine.UI;

namespace DeathWish.Client
{
    internal sealed class CrosshairHitFeedback
    {
        private const float MARKER_SECONDS = 0.18f;
        private const float HOLD_SECONDS = 0.07f;
        private const int SAMPLE_RATE_HZ = 44100;
        private static readonly Color HeadColor = new Color32(255, 61, 64, 255);
        private readonly CanvasGroup _marker;
        private readonly Image[] _strokes = new Image[4];
        private readonly AudioSource _audio;
        private readonly AudioClip _bodyTick;
        private readonly AudioClip _headTick;
        private float _shownAt;

        public CrosshairHitFeedback(Transform hud)
        {
            var root = new GameObject("HitMarker", typeof(RectTransform), typeof(CanvasGroup), typeof(AudioSource));
            root.transform.SetParent(hud, false);
            _marker = root.GetComponent<CanvasGroup>();
            _marker.blocksRaycasts = false;
            _marker.interactable = false;
            _audio = root.GetComponent<AudioSource>();
            _audio.playOnAwake = false;
            _audio.spatialBlend = 0f;
            _audio.volume = 0.45f;
            _bodyTick = MakeTick("Body hit", 0.05f, 1250f, 850f);
            _headTick = MakeTick("Head hit", 0.075f, 1850f, 2800f);

            for (int i = 0; i < _strokes.Length; i++)
            {
                var stroke = new GameObject("Stroke", typeof(RectTransform), typeof(Image), typeof(Shadow));
                var rect = (RectTransform)stroke.transform;
                rect.SetParent(root.transform, false);
                rect.localRotation = Quaternion.Euler(0f, 0f, 45f + 90f * i);
                rect.anchoredPosition = (Vector2)rect.right * 11f;
                rect.sizeDelta = new Vector2(9f, 2.5f);
                _strokes[i] = stroke.GetComponent<Image>();
                _strokes[i].raycastTarget = false;
                stroke.GetComponent<Shadow>().effectDistance = new Vector2(1f, -1f);
            }
            root.SetActive(false);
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

        public void Update(float now)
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

        public void Dispose()
        {
            if (_marker != null)
            {
                Object.Destroy(_marker.gameObject);
            }
            Object.Destroy(_bodyTick);
            Object.Destroy(_headTick);
        }
    }
}
