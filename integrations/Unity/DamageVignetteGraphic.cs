using UnityEngine;
using UnityEngine.UI;

namespace DeathWish.Client
{
    [RequireComponent(typeof(CanvasRenderer))]
    internal sealed class DamageVignetteGraphic : MaskableGraphic
    {
        private const int RING_SEGMENTS = 96;
        private const int STEM_SEGMENTS = 12;
        private const int BRANCH_GENERATIONS = 2;
        private const int SEED = 53621;
        private static readonly float[] BandDepths = { 0f, 0.20f, 0.52f, 0.78f, 1f };
        private static readonly Color32[] BandColors = {
            new Color32(69, 0, 9, 233), new Color32(119, 4, 20, 190), new Color32(143, 10, 25, 90),
            new Color32(126, 9, 28, 24), new Color32(112, 7, 16, 0)
        };
        private float _injury;

        internal void SetInjury(float injury)
        {
            if (_injury != injury)
            {
                _injury = injury;
                SetVerticesDirty();
            }
        }

        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();
            Rect area = rectTransform.rect;
            if (_injury <= 0f || area.width < 1f || area.height < 1f)
            {
                return;
            }

            float unit = Mathf.Min(area.width, area.height);
            AddVignette(mesh, area);
            var random = new System.Random(SEED);
            AddEdge(mesh, random, new Vector2(area.xMin, area.yMin), Vector2.right, Vector2.up, area.width, unit);
            AddEdge(mesh, random, new Vector2(area.xMax, area.yMin), Vector2.up, Vector2.left, area.height, unit);
            AddEdge(mesh, random, new Vector2(area.xMax, area.yMax), Vector2.left, Vector2.down, area.width, unit);
            AddEdge(mesh, random, new Vector2(area.xMin, area.yMax), Vector2.down, Vector2.right, area.height, unit);
        }

        private void AddVignette(VertexHelper mesh, Rect area)
        {
            for (int point = 0; point <= RING_SEGMENTS; point++)
            {
                // Every quadrant includes an exact corner so a wide viewport has no uncovered wedges.
                float perimeter = point * 4f / RING_SEGMENTS;
                float side = perimeter - Mathf.Floor(perimeter);
                Vector2 outer;
                switch (Mathf.FloorToInt(perimeter) % 4)
                {
                    case 0: outer = new Vector2(Mathf.Lerp(area.xMin, area.xMax, side), area.yMin); break;
                    case 1: outer = new Vector2(area.xMax, Mathf.Lerp(area.yMin, area.yMax, side)); break;
                    case 2: outer = new Vector2(Mathf.Lerp(area.xMax, area.xMin, side), area.yMax); break;
                    default: outer = new Vector2(area.xMin, Mathf.Lerp(area.yMax, area.yMin, side)); break;
                }
                float angle = perimeter * Mathf.PI * 0.5f;
                float variation = 1f + 0.08f * Mathf.Cos(9f * angle) + 0.045f * Mathf.Sin(17f * angle);
                float depth = Mathf.Lerp(0.16f, 0.48f, _injury) * variation;
                for (int band = 0; band < BandDepths.Length; band++)
                {
                    Vector2 position = Vector2.Lerp(outer, area.center, depth * BandDepths[band]);
                    int index = mesh.currentVertCount;
                    mesh.AddVert(position, BandColors[band], Vector2.zero);
                    if (point > 0 && band > 0)
                    {
                        AddQuad(mesh, index - BandDepths.Length - 1, index - BandDepths.Length, index, index - 1);
                    }
                }
            }
        }

        private void AddEdge(VertexHelper mesh, System.Random random, Vector2 origin, Vector2 tangent,
            Vector2 inward, float edgeLength, float unit)
        {
            int count = Mathf.Clamp(Mathf.RoundToInt(5f * edgeLength / unit), 4, 18);
            for (int i = 0; i < count; i++)
            {
                Vector2 root = origin + tangent * ((i + Range(random, 0.12f, 0.88f)) * edgeLength / count) - inward * unit * 0.003f;
                Vector2 direction = (inward + tangent * Range(random, -0.68f, 0.68f)).normalized;
                float length = unit * Range(random, 0.07f, 0.19f) * Mathf.Lerp(0.48f, 1f, _injury);
                AddVein(mesh, random, root, direction, length, unit * Range(random, 0.0013f, 0.0032f),
                    BRANCH_GENERATIONS, Range(random, 0.65f, 1f));
            }
        }

        private static void AddVein(VertexHelper mesh, System.Random random, Vector2 root, Vector2 direction,
            float length, float halfWidth, int generation, float opacity)
        {
            Vector2 normal = new Vector2(-direction.y, direction.x);
            float sweep = Range(random, -0.16f, 0.16f);
            float wave = Range(random, 0.08f, 0.16f);
            float frequency = Range(random, 5f, 10f);
            float phase = Range(random, 0f, 2f * Mathf.PI);
            int start = mesh.currentVertCount;
            Vector2 branchRoot = root;
            Vector2 twigRoot = root;
            for (int i = 0; i <= STEM_SEGMENTS; i++)
            {
                float t = i / (float)STEM_SEGMENTS;
                float envelope = Mathf.Sin(t * Mathf.PI);
                float bend = sweep * t * t + (wave * Mathf.Sin(phase + t * frequency) +
                    0.022f * Mathf.Sin(phase + t * 21f)) * envelope;
                Vector2 center = root + length * (direction * t + normal * bend);
                if (i == 5)
                {
                    branchRoot = center;
                }
                if (i == 8)
                {
                    twigRoot = center;
                }
                float width = halfWidth * Mathf.Lerp(1f, 0.18f, t);
                byte alpha = (byte)(225f * opacity * (1f - t * t));
                var core = new Color32(105, 3, 20, alpha);
                var fringe = new Color32(195, 13, 36, 0);
                mesh.AddVert(center - normal * (2.7f * width), fringe, Vector2.zero);
                mesh.AddVert(center - normal * (0.45f * width), core, Vector2.zero);
                mesh.AddVert(center + normal * (0.45f * width), core, Vector2.zero);
                mesh.AddVert(center + normal * (2.7f * width), fringe, Vector2.zero);
                if (i > 0)
                {
                    int index = start + i * 4;
                    for (int band = 0; band < 3; band++)
                    {
                        AddQuad(mesh, index + band - 4, index + band - 3, index + band + 1, index + band);
                    }
                }
            }

            if (generation > 0)
            {
                float slope = Range(random, 0.43f, 1.22f);
                AddVein(mesh, random, branchRoot, (direction - normal * slope).normalized,
                    length * Range(random, 0.32f, 0.55f), halfWidth * 0.56f, generation - 1, opacity * 0.82f);
                if (generation == BRANCH_GENERATIONS)
                {
                    AddVein(mesh, random, twigRoot, (direction + normal * slope).normalized,
                        length * Range(random, 0.27f, 0.48f), halfWidth * 0.45f, generation - 1, opacity * 0.75f);
                }
            }
        }

        private static float Range(System.Random random, float min, float max) => Mathf.Lerp(min, max, (float)random.NextDouble());

        private static void AddQuad(VertexHelper mesh, int a, int b, int c, int d)
        {
            mesh.AddTriangle(a, b, c);
            mesh.AddTriangle(a, c, d);
        }
    }
}
