using System.Collections.Generic;
using DeathWish.Protocol;
using UnityEngine;
using UnityEngine.Rendering;

namespace DeathWish.Client
{
    /// <summary>Applies complete authoritative barrier rosters on Unity's main thread.</summary>
    internal sealed class BarrierWorldView
    {
        private const float CENTIDEGREES_PER_DEGREE = 100f;
        private const float RIM_WIDTH_METERS = 0.045f;

        private static readonly Color32 RimColor = new Color32(147, 244, 255, 218);
        private static readonly Color32 FieldColor = new Color32(32, 169, 207, 22);
        private static readonly Color32 SideColor = new Color32(56, 196, 224, 150);

        private readonly Transform _root;
        private readonly Material _material;
        private readonly Mesh _mesh;
        private readonly Dictionary<long, Transform> _views = new Dictionary<long, Transform>();
        private readonly HashSet<long> _seen = new HashSet<long>();
        private readonly List<long> _removed = new List<long>();

        internal BarrierWorldView(Transform parent)
        {
            _root = new GameObject("Barriers").transform;
            _root.SetParent(parent, false);
            _mesh = BuildMesh();
            Shader shader = Resources.Load<Shader>("BarrierField");
            if (shader == null || !shader.isSupported)
            {
                // The shared mesh also carries a translucent face and a bright rim in vertex colours.
                shader = Resources.Load<Shader>("ShotFeedback");
                if (shader == null || !shader.isSupported)
                {
                    shader = Shader.Find("Sprites/Default");
                }
            }
            if (shader != null && shader.isSupported)
            {
                _material = new Material(shader) { name = "Barrier field" };
                if (_material.HasProperty("_PanelSize"))
                {
                    _material.SetVector("_PanelSize", new Vector4(BarrierState.WIDTH_METERS, BarrierState.HEIGHT_METERS, 0f, 0f));
                }
            }
        }

        internal void Apply(IReadOnlyList<BarrierState> roster)
        {
            _seen.Clear();
            bool transformsChanged = false;
            for (int index = 0; index < roster.Count; index++)
            {
                BarrierState state = roster[index];
                _seen.Add(state.OwnerId);
                if (!_views.TryGetValue(state.OwnerId, out Transform view))
                {
                    view = CreateView(state.OwnerId);
                    _views.Add(state.OwnerId, view);
                    transformsChanged = true;
                }

                var position = new Vector3(state.CenterX, state.CenterY, state.CenterZ);
                var rotation = Quaternion.Euler(0f, state.YawCentidegrees / CENTIDEGREES_PER_DEGREE, 0f);
                if (view.position != position || view.rotation != rotation)
                {
                    view.SetPositionAndRotation(position, rotation);
                    transformsChanged = true;
                }
            }

            _removed.Clear();
            foreach (long ownerId in _views.Keys)
            {
                if (!_seen.Contains(ownerId))
                {
                    _removed.Add(ownerId);
                }
            }
            foreach (long ownerId in _removed)
            {
                RemoveView(_views[ownerId]);
                _views.Remove(ownerId);
            }

            // The shoulder camera can sphere-cast before the next Unity physics step.
            if (transformsChanged)
            {
                Physics.SyncTransforms();
            }
        }

        internal Collider GetOwnedCollider(long playerId) =>
            _views.TryGetValue(playerId, out Transform view) ? view.GetComponent<BoxCollider>() : null;

        private Transform CreateView(long ownerId)
        {
            var barrier = new GameObject("Barrier " + ownerId);
            barrier.transform.SetParent(_root, false);
            barrier.AddComponent<BoxCollider>().size = new Vector3(
                BarrierState.WIDTH_METERS, BarrierState.HEIGHT_METERS, BarrierState.DEPTH_METERS);
            barrier.AddComponent<MeshFilter>().sharedMesh = _mesh;
            var renderer = barrier.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = _material;
            renderer.enabled = _material != null;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            return barrier.transform;
        }

        internal void Clear()
        {
            foreach (Transform view in _views.Values)
            {
                RemoveView(view);
            }
            _views.Clear();
            _seen.Clear();
            _removed.Clear();
        }

        private static void RemoveView(Transform view)
        {
            // Destroy is deferred. Disable immediately so an expired field cannot still obstruct the camera.
            if (view != null)
            {
                view.gameObject.SetActive(false);
                Object.Destroy(view.gameObject);
            }
        }

        internal void Dispose()
        {
            if (_root != null)
            {
                _root.gameObject.SetActive(false);
                Object.Destroy(_root.gameObject);
            }
            Object.Destroy(_mesh);
            Object.Destroy(_material);
        }

        private static Mesh BuildMesh()
        {
            Vector3 width = Vector3.right * BarrierState.WIDTH_METERS;
            Vector3 height = Vector3.up * BarrierState.HEIGHT_METERS;
            Vector3 depth = Vector3.forward * BarrierState.DEPTH_METERS;
            var vertices = new List<Vector3>();
            var colors = new List<Color32>();
            var uvs = new List<Vector2>();
            var indices = new List<int>();

            void AddQuad(int a, int b, int c, int d)
            {
                indices.Add(a);
                indices.Add(b);
                indices.Add(c);
                indices.Add(a);
                indices.Add(c);
                indices.Add(d);
            }

            void AddFace(Vector3 center, Vector3 across, Vector3 up, bool panel)
            {
                int start = vertices.Count;
                float insetX = panel ? RIM_WIDTH_METERS / across.magnitude : 0f;
                float insetY = panel ? RIM_WIDTH_METERS / up.magnitude : 0f;
                void Corner(float u, float v, Color32 tint)
                {
                    vertices.Add(center + (u - 0.5f) * across + (v - 0.5f) * up);
                    uvs.Add(new Vector2(u, v));
                    colors.Add(tint);
                }
                void Ring(float x, float y, Color32 tint)
                {
                    Corner(x, y, tint);
                    Corner(1f - x, y, tint);
                    Corner(1f - x, 1f - y, tint);
                    Corner(x, 1f - y, tint);
                }
                Ring(0f, 0f, panel ? RimColor : SideColor);
                if (panel)
                {
                    Ring(insetX, insetY, FieldColor);
                    for (int edge = 0; edge < 4; edge++)
                    {
                        int a = start + edge;
                        int b = start + (edge + 1) % 4;
                        AddQuad(a, b, b + 4, a + 4);
                    }
                    start += 4;
                }
                AddQuad(start, start + 1, start + 2, start + 3);
            }

            AddFace(depth * 0.5f, width, height, true);
            AddFace(depth * -0.5f, -width, height, true);
            AddFace(width * 0.5f, -depth, height, false);
            AddFace(width * -0.5f, depth, height, false);
            AddFace(height * 0.5f, width, -depth, false);
            AddFace(height * -0.5f, width, depth, false);
            var mesh = new Mesh { name = "Barrier volume" };
            mesh.SetVertices(vertices);
            mesh.SetColors(colors);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(indices, 0);
            mesh.RecalculateNormals();
            mesh.UploadMeshData(true);
            return mesh;
        }
    }
}
