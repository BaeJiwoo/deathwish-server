using DeathWish.Protocol;
using UnityEngine;
using UnityEngine.UI;

namespace DeathWish.Client
{
    internal sealed class DamageScreenFeedback : MonoBehaviour
    {
        private const float MERGE_ANGLE_DEGREES = 16f;
        private const float CENTIDEGREES_PER_DEGREE = 100f;
        private const float HOLD_SECONDS = 0.25f;
        private const float VISIBLE_SECONDS = 1.2f;
        private const float CRITICAL_HEALTH_FRACTION = 0.30f;
        private const float PULSE_PERIOD_SECONDS = 0.85f;

        [SerializeField] private DamageVignetteGraphic _vignette = null;
        [SerializeField] private Image[] _arcs = null;
        private float[] _yawDegrees;
        private float[] _shownAtSeconds;
        private float _injury = -1f;

        internal void SetHealth(ushort health, ushort maximum = GaitPlayer.MAX_HEALTH)
        {
            float injury = Mathf.Clamp01(1f - health / (float)maximum);
            if (_vignette == null || _injury == injury)
            {
                return;
            }
            _injury = injury;
            _vignette.SetInjury(_injury);
            _vignette.gameObject.SetActive(_injury > 0f);
            _vignette.canvasRenderer.SetAlpha(_injury);
        }

        internal void ShowIncoming(short worldYawCentidegrees, float nowSeconds)
        {
            if (_arcs.Length == 0) return;
            if (_yawDegrees == null)
            {
                _yawDegrees = new float[_arcs.Length];
                _shownAtSeconds = new float[_arcs.Length];
            }

            float worldYawDegrees = worldYawCentidegrees / CENTIDEGREES_PER_DEGREE;
            int chosen = 0;
            int available = -1;
            float closest = MERGE_ANGLE_DEGREES;
            bool hasMatch = false;
            for (int i = 0; i < _arcs.Length; i++)
            {
                bool isLive = _arcs[i].gameObject.activeSelf && nowSeconds - _shownAtSeconds[i] < VISIBLE_SECONDS;
                if (!isLive)
                {
                    if (available < 0)
                    {
                        available = i;
                    }
                    continue;
                }

                float angle = Mathf.Abs(Mathf.DeltaAngle(worldYawDegrees, _yawDegrees[i]));
                if (angle <= closest)
                {
                    closest = angle;
                    chosen = i;
                    hasMatch = true;
                }
                else if (!hasMatch && _shownAtSeconds[i] < _shownAtSeconds[chosen])
                {
                    chosen = i;
                }
            }
            if (!hasMatch && available >= 0)
            {
                chosen = available;
            }

            _yawDegrees[chosen] = worldYawDegrees;
            _shownAtSeconds[chosen] = nowSeconds;
            _arcs[chosen].canvasRenderer.SetAlpha(1f);
            _arcs[chosen].gameObject.SetActive(true);
        }

        internal void Render(float cameraYawDegrees, float nowSeconds)
        {
            if (_injury > 1f - CRITICAL_HEALTH_FRACTION)
            {
                float pulse = 0.5f + 0.5f * Mathf.Cos(2f * Mathf.PI * nowSeconds / PULSE_PERIOD_SECONDS);
                _vignette.canvasRenderer.SetAlpha(_injury * (0.87f + 0.13f * pulse));
            }

            if (_shownAtSeconds == null) return;
            for (int i = 0; i < _arcs.Length; i++)
            {
                Image arc = _arcs[i];
                if (!arc.gameObject.activeSelf)
                {
                    continue;
                }
                float ageSeconds = nowSeconds - _shownAtSeconds[i];
                if (ageSeconds >= VISIBLE_SECONDS)
                {
                    arc.gameObject.SetActive(false);
                    continue;
                }
                float relativeYaw = Mathf.DeltaAngle(cameraYawDegrees, _yawDegrees[i]);
                arc.rectTransform.localRotation = Quaternion.Euler(0f, 0f, -relativeYaw);
                arc.canvasRenderer.SetAlpha(1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(HOLD_SECONDS, VISIBLE_SECONDS, ageSeconds)));
            }
        }

        internal void Clear()
        {
            SetHealth(GaitPlayer.MAX_HEALTH);
            foreach (Image arc in _arcs)
            {
                if (arc != null)
                {
                    arc.gameObject.SetActive(false);
                }
            }
        }
    }
}
