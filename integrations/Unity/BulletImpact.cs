using UnityEngine;
using UnityEngine.Rendering;

namespace DeathWish.Client
{
    // One pooled world-space mesh. Local +Y points out of the impacted surface.
    internal sealed class BulletImpact
    {
        internal const float DURATION_SECONDS = 0.07f;
        private const float FLASH_SCALE = 0.45f;
        private const float CONTACT_LIFT_METERS = 0.009f;
        private const int RIM_SEGMENTS = 22;
        private const int CROWN_SPIKES = 11;
        private const int SHARD_VERTICES = 6;

        private const int HALO_CENTER = 0;
        private const int HALO_RIM = 1;
        private const int CORE_TOP = HALO_RIM + RIM_SEGMENTS;
        private const int CORE_RIDGE = CORE_TOP + 1;
        private const int CORE_FOOT = CORE_RIDGE + RIM_SEGMENTS;
        private const int FIRST_SHARD = CORE_FOOT + RIM_SEGMENTS;
        private const int VERTEX_COUNT = FIRST_SHARD + CROWN_SPIKES * SHARD_VERTICES;

        private static readonly Vector3[] Circle = BuildCircle();
        private static readonly int[] Indices = BuildIndices();
        private static readonly Vector3 Contact = Vector3.up * CONTACT_LIFT_METERS;
        private static readonly Color WhiteHot = new Color32(255, 255, 242, 255);

        private readonly GameObject _root;
        private readonly Mesh _mesh;
        private readonly MeshRenderer _renderer;
        private readonly Vector3[] _vertices = new Vector3[VERTEX_COUNT];
        private readonly Color32[] _colors = new Color32[VERTEX_COUNT];
        private readonly Shard[] _shards = new Shard[CROWN_SPIKES];
        private Color _edge;
        private Color _gold;
        private Color _coreColor;
        private Color _light;
        private float _size;

        private struct Shard
        {
            public Vector3 Axis;
            public Vector3 Side;
            public Vector3 Ridge;
            public float Length;
            public float Width;
        }

        internal BulletImpact(Transform parent, Material sharedMaterial)
        {
            _root = new GameObject("BulletImpact");
            _root.transform.SetParent(parent, false);
            _mesh = new Mesh { name = "BulletImpact" };
            _mesh.MarkDynamic();
            _mesh.vertices = _vertices;
            _mesh.colors32 = _colors;
            _mesh.SetTriangles(Indices, 0, false);
            _mesh.bounds = new Bounds(Vector3.up * 0.15f, new Vector3(0.8f, 0.6f, 0.8f));
            _root.AddComponent<MeshFilter>().sharedMesh = _mesh;
            _renderer = _root.AddComponent<MeshRenderer>();
            _renderer.sharedMaterial = sharedMaterial;
            _renderer.shadowCastingMode = ShadowCastingMode.Off;
            _renderer.receiveShadows = false;
            _renderer.enabled = false;
        }

        internal void Play(Vector3 point, Vector3 normal, ShotTarget target, uint seed)
        {
            float spin = Random01(ref seed) * 360f;
            Quaternion facing = Quaternion.FromToRotation(Vector3.up, normal.normalized) *
                Quaternion.AngleAxis(spin, Vector3.up);
            _root.transform.SetPositionAndRotation(point, facing);
            SetPalette(target);
            PrepareShards(ref seed);
            _renderer.enabled = true;
            Render(0f);
        }

        private void SetPalette(ShotTarget target)
        {
            switch (target)
            {
                case ShotTarget.Protected:
                    _edge = new Color32(13, 108, 226, 255);
                    _gold = new Color32(65, 220, 255, 255);
                    _light = new Color32(207, 252, 255, 255);
                    _size = 0.92f;
                    break;
                case ShotTarget.Head:
                    _edge = new Color32(200, 26, 27, 255);
                    _gold = new Color32(255, 108, 30, 255);
                    _light = new Color32(255, 222, 120, 255);
                    _size = 0.95f;
                    break;
                case ShotTarget.Body:
                    _edge = new Color32(219, 111, 37, 255);
                    _gold = new Color32(255, 214, 144, 255);
                    _light = new Color32(255, 247, 216, 255);
                    _size = 0.78f;
                    break;
                default:
                    _edge = new Color32(232, 74, 7, 255);
                    _gold = new Color32(255, 202, 10, 255);
                    _light = new Color32(255, 248, 156, 255);
                    _size = 1f;
                    break;
            }
            _coreColor = target == ShotTarget.Terrain ? (Color)new Color32(255, 239, 12, 255) : _gold;
        }

        private void PrepareShards(ref uint seed)
        {
            for (int i = 0; i < _shards.Length; i++)
            {
                float angle = (i + Random01(ref seed) * 0.58f) * (2f * Mathf.PI / CROWN_SPIKES);
                var lateral = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle));
                float rise = Mathf.Lerp(0.18f, 0.94f, Random01(ref seed));
                Vector3 axis = lateral * Mathf.Sqrt(1f - rise * rise) + Vector3.up * rise;
                Vector3 side = Vector3.Cross(Vector3.up, axis).normalized;
                float length = Mathf.Lerp(0.31f, 0.65f, Random01(ref seed));
                _shards[i] = new Shard
                {
                    Axis = axis,
                    Side = side,
                    Ridge = Vector3.Cross(axis, side),
                    Length = length * _size,
                    Width = length * _size * 0.16f
                };
            }
        }

        private static float Random01(ref uint seed)
        {
            seed = unchecked(seed * 1664525u + 1013904223u);
            return (seed >> 8) * (1f / 16777216f);
        }

        internal void Render(float ageSeconds)
        {
            if (ageSeconds >= DURATION_SECONDS)
            {
                Clear();
                return;
            }
            if (_renderer == null || !_renderer.enabled)
            {
                return;
            }

            float phase = Mathf.Clamp01(ageSeconds / DURATION_SECONDS);
            float remaining = 1f - Mathf.SmoothStep(0f, 1f, phase);
            float size = Mathf.Lerp(0.35f, 1f, remaining) * FLASH_SCALE;
            Color hot = Color.Lerp(_coreColor, WhiteHot, remaining);
            DrawContact(size * _size, remaining, remaining);
            for (int i = 0; i < CROWN_SPIKES; i++)
            {
                Shard shard = _shards[i];
                DrawShard(i, Contact + Vector3.up * (0.028f * size), shard, shard.Length * size,
                    shard.Width * size, 0.24f, hot, _edge, remaining);
            }
            _mesh.vertices = _vertices;
            _mesh.colors32 = _colors;
        }

        private void DrawContact(float scale, float opacity, float flash)
        {
            _vertices[HALO_CENTER] = Contact * 0.55f;
            _colors[HALO_CENTER] = Alpha(_gold, 0.62f * opacity);
            _vertices[CORE_TOP] = Contact + Vector3.up * (0.172f * scale);
            _colors[CORE_TOP] = Alpha(Color.Lerp(_light, WhiteHot, flash), opacity);
            Color32 ridgeColor = Alpha(Color.Lerp(_coreColor, WhiteHot, flash), opacity);
            for (int i = 0; i < RIM_SEGMENTS; i++)
            {
                Vector3 ray = Circle[i];
                bool longTip = (i & 1) == 0;
                _vertices[HALO_RIM + i] = _vertices[HALO_CENTER] + ray * (0.35f * scale);
                _colors[HALO_RIM + i] = Alpha(_edge, 0f);
                _vertices[CORE_RIDGE + i] = Contact + (ray * (longTip ? 0.195f : 0.126f) +
                    Vector3.up * (longTip ? 0.065f : 0.115f)) * scale;
                _colors[CORE_RIDGE + i] = ridgeColor;
                _vertices[CORE_FOOT + i] = Contact + ray * ((longTip ? 0.27f : 0.155f) * scale);
                _colors[CORE_FOOT + i] = Alpha(_edge, opacity);
            }
        }

        // Each splinter has two pointed ends and a four-sided, faceted cross section.
        private void DrawShard(int index, Vector3 tail, Shard shard, float length, float width,
            float shoulder, Color hot, Color edge, float opacity)
        {
            int first = FIRST_SHARD + index * SHARD_VERTICES;
            Vector3 middle = tail + shard.Axis * (length * shoulder);
            Vector3 side = shard.Side * width;
            Vector3 ridge = shard.Ridge * (width * 0.58f);
            _vertices[first] = tail;
            _vertices[first + 1] = middle + side;
            _vertices[first + 2] = middle + ridge;
            _vertices[first + 3] = middle - side;
            _vertices[first + 4] = middle - ridge;
            _vertices[first + 5] = tail + shard.Axis * length;
            _colors[first] = Alpha(_light, opacity);
            _colors[first + 1] = Alpha(edge, opacity);
            _colors[first + 2] = Alpha(hot, opacity);
            _colors[first + 3] = Alpha(Color.Lerp(hot, edge, 0.35f), opacity);
            _colors[first + 4] = Alpha(_gold, opacity);
            _colors[first + 5] = Alpha(edge, opacity);
        }

        private static Color32 Alpha(Color color, float alpha)
        {
            color.a = alpha;
            return color;
        }

        private static Vector3[] BuildCircle()
        {
            var circle = new Vector3[RIM_SEGMENTS];
            for (int i = 0; i < circle.Length; i++)
            {
                float angle = i * 2f * Mathf.PI / circle.Length;
                circle[i] = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle));
            }
            return circle;
        }

        private static int[] BuildIndices()
        {
            var indices = new int[12 * RIM_SEGMENTS + 24 * CROWN_SPIKES];
            int next = 0;
            void Triangle(int a, int b, int c)
            {
                indices[next++] = a;
                indices[next++] = b;
                indices[next++] = c;
            }
            void Splinter(int i)
            {
                int first = FIRST_SHARD + i * SHARD_VERTICES;
                for (int side = 0; side < 4; side++)
                {
                    int a = first + 1 + side;
                    int b = first + 1 + (side + 1) % 4;
                    Triangle(first, b, a);
                    Triangle(first + 5, a, b);
                }
            }
            // With transparent geometry the contact core must cover the overlapping spike bases.
            for (int i = 0; i < RIM_SEGMENTS; i++)
            {
                Triangle(HALO_CENTER, HALO_RIM + i, HALO_RIM + (i + 1) % RIM_SEGMENTS);
            }
            for (int i = 0; i < CROWN_SPIKES; i++)
            {
                Splinter(i);
            }
            for (int i = 0; i < RIM_SEGMENTS; i++)
            {
                int j = (i + 1) % RIM_SEGMENTS;
                Triangle(CORE_RIDGE + i, CORE_FOOT + i, CORE_FOOT + j);
                Triangle(CORE_RIDGE + i, CORE_FOOT + j, CORE_RIDGE + j);
                Triangle(CORE_TOP, CORE_RIDGE + i, CORE_RIDGE + j);
            }
            return indices;
        }

        internal void Clear()
        {
            if (_renderer != null)
            {
                _renderer.enabled = false;
            }
        }

        internal void Dispose()
        {
            if (_root != null)
            {
                Object.Destroy(_root);
            }
            if (_mesh != null)
            {
                Object.Destroy(_mesh);
            }
        }
    }
}
