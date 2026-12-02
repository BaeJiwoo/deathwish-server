using DeathWish.Protocol;
using UnityEngine;
using UnityEngine.UI;

namespace DeathWish.Client
{
    internal sealed class DamageScreenFeedback
    {
        private const int MAX_BEARINGS = 8;
        private const float MERGE_ANGLE_DEGREES = 16f;
        private const float CENTIDEGREES_PER_DEGREE = 100f;
        private const float HOLD_SECONDS = 0.25f;
        private const float VISIBLE_SECONDS = 1.2f;
        private const int ARC_TEXTURE_SIZE = 128;
        private const float RING_RADIUS = 52f;
        private const float ARC_HALF_ANGLE_DEGREES = 30f;
        private const float CRITICAL_HEALTH_FRACTION = 0.30f;
        private const float PULSE_PERIOD_SECONDS = 0.85f;

        private readonly DamageVignetteGraphic _vignette;
        private readonly RectTransform _ring;
        private readonly Texture2D _texture;
        private readonly Sprite _sprite;
        private readonly Image[] _arcs = new Image[MAX_BEARINGS];
        private readonly float[] _yawDegrees = new float[MAX_BEARINGS];
        private readonly float[] _shownAtSeconds = new float[MAX_BEARINGS];
        private float _injury = -1f;

        internal DamageScreenFeedback(Transform aimHud)
        {
            var edge = new GameObject("DamageVignette", typeof(RectTransform), typeof(CanvasRenderer), typeof(DamageVignetteGraphic));
            var rect = (RectTransform)edge.transform;
            rect.SetParent(aimHud, false);
            rect.SetAsFirstSibling();
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
            _vignette = edge.GetComponent<DamageVignetteGraphic>();
            _vignette.raycastTarget = false;

            _ring = (RectTransform)new GameObject("IncomingDamageRing", typeof(RectTransform)).transform;
            _ring.SetParent(aimHud, false);
            _ring.anchorMin = _ring.anchorMax = new Vector2(0.5f, 0.5f);
            _ring.anchoredPosition = Vector2.zero;
            _ring.sizeDelta = Vector2.one * ARC_TEXTURE_SIZE;
            _texture = MakeArcTexture();
            _sprite = Sprite.Create(_texture, new Rect(0f, 0f, ARC_TEXTURE_SIZE, ARC_TEXTURE_SIZE),
                new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect);
            for (int i = 0; i < _arcs.Length; i++)
            {
                var arc = new GameObject("IncomingArc" + i, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
                var arcRect = (RectTransform)arc.transform;
                arcRect.SetParent(_ring, false);
                arcRect.anchorMin = Vector2.zero;
                arcRect.anchorMax = Vector2.one;
                arcRect.offsetMin = Vector2.zero;
                arcRect.offsetMax = Vector2.zero;
                _arcs[i] = arc.GetComponent<Image>();
                _arcs[i].raycastTarget = false;
                _arcs[i].sprite = _sprite;
            }
            Clear();
        }

        // The arc is baked once. Its hot inner lip and dark outer rim read on both light and dark scenery.
        private static Texture2D MakeArcTexture()
        {
            var pixels = new Color32[ARC_TEXTURE_SIZE * ARC_TEXTURE_SIZE];
            for (int y = 0; y < ARC_TEXTURE_SIZE; y++)
            {
                for (int x = 0; x < ARC_TEXTURE_SIZE; x++)
                {
                    float dx = x + 0.5f - ARC_TEXTURE_SIZE * 0.5f;
                    float dy = y + 0.5f - ARC_TEXTURE_SIZE * 0.5f;
                    float angle = Mathf.Abs(Mathf.Atan2(dx, dy) * Mathf.Rad2Deg);
                    float taper = Mathf.Clamp01(1f - angle / ARC_HALF_ANGLE_DEGREES);
                    float radius = Mathf.Sqrt(dx * dx + dy * dy);
                    float outerRadius = RING_RADIUS + 2.6f;
                    float innerRadius = outerRadius - 5.8f * Mathf.Sqrt(taper);
                    float arc = Mathf.Clamp01(Mathf.Min(outerRadius - radius, radius - innerRadius) + 0.5f) *
                        Mathf.Clamp01(taper * 14f);
                    float glow = Mathf.Clamp01(1f - Mathf.Abs(radius - RING_RADIUS) / 7f) *
                        Mathf.Clamp01(taper * 5f) * 0.28f;
                    Color tint = Color.Lerp(new Color32(236, 39, 43, 255), new Color32(255, 192, 132, 255),
                        Mathf.Clamp01(1.5f - (radius - innerRadius)) * taper);
                    float opacity = Mathf.Max(arc, glow);
                    Color pixel = Color.Lerp(new Color32(77, 2, 14, 255), tint, arc);
                    pixel.a = opacity;
                    pixels[y * ARC_TEXTURE_SIZE + x] = pixel;
                }
            }
            var texture = new Texture2D(ARC_TEXTURE_SIZE, ARC_TEXTURE_SIZE, TextureFormat.RGBA32, false);
            texture.name = "Directional damage arc";
            texture.wrapMode = TextureWrapMode.Clamp;
            texture.filterMode = FilterMode.Bilinear;
            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            return texture;
        }

        internal void SetHealth(byte health)
        {
            float injury = Mathf.Clamp01(1f - health / (float)GaitPlayer.MAX_HEALTH);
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

        internal void Dispose()
        {
            if (_vignette != null)
            {
                Object.Destroy(_vignette.gameObject);
            }
            if (_ring != null)
            {
                Object.Destroy(_ring.gameObject);
            }
            Object.Destroy(_sprite);
            Object.Destroy(_texture);
        }
    }
}
