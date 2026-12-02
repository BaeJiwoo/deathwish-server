using System.Globalization;
using System.Text.RegularExpressions;
using DeathWish.Protocol;
using UnityEngine;

namespace DeathWish.Client
{
    internal enum ShotTarget { Miss, Terrain, Body, Head, Protected }

    internal sealed class RifleCoverQuery
    {
        private const int COVER_MASK = Physics.DefaultRaycastLayers;
        private const int QUERY_CAPACITY = 16;
        private readonly RaycastHit[] _hits = new RaycastHit[QUERY_CAPACITY];
        private readonly Collider[] _overlaps = new Collider[QUERY_CAPACITY];

        internal bool TryFind(Vector3 chest, Vector3 muzzle, Vector3 aim, Collider ownBarrier,
            out Vector3 contact, out Vector3 normal)
        {
            Vector3 barrel = muzzle - chest;
            float length = barrel.magnitude;
            Vector3 barrelDirection = length > 0f ? barrel / length : aim;
            if (OverlapsCover(chest, ownBarrier))
            {
                contact = chest;
                normal = -barrelDirection;
                return true;
            }
            return Sweep(chest, barrelDirection, length, ownBarrier, out contact, out normal) ||
                Sweep(muzzle, aim, CameraRay.MUZZLE_CLEARANCE_METERS, ownBarrier, out contact, out normal);
        }

        private bool OverlapsCover(Vector3 point, Collider ownBarrier)
        {
            Collider[] overlaps = _overlaps;
            int count = Physics.OverlapSphereNonAlloc(point, CameraRay.BARREL_RADIUS_METERS, overlaps,
                COVER_MASK, QueryTriggerInteraction.Ignore);
            if (count == overlaps.Length)
            {
                overlaps = Physics.OverlapSphere(point, CameraRay.BARREL_RADIUS_METERS, COVER_MASK,
                    QueryTriggerInteraction.Ignore);
                count = overlaps.Length;
            }
            for (int index = 0; index < count; index++)
            {
                if (overlaps[index] != ownBarrier)
                {
                    return true;
                }
            }
            return false;
        }

        private bool Sweep(Vector3 origin, Vector3 direction, float length, Collider ownBarrier,
            out Vector3 contact, out Vector3 normal)
        {
            RaycastHit[] hits = _hits;
            int count = Physics.SphereCastNonAlloc(origin, CameraRay.BARREL_RADIUS_METERS, direction, hits,
                length, COVER_MASK, QueryTriggerInteraction.Ignore);
            if (count == hits.Length)
            {
                hits = Physics.SphereCastAll(origin, CameraRay.BARREL_RADIUS_METERS, direction, length,
                    COVER_MASK, QueryTriggerInteraction.Ignore);
                count = hits.Length;
            }
            float nearest = float.PositiveInfinity;
            contact = normal = Vector3.zero;
            for (int index = 0; index < count; index++)
            {
                RaycastHit hit = hits[index];
                if (hit.collider == ownBarrier || hit.distance >= nearest)
                {
                    continue;
                }
                nearest = hit.distance;
                // PhysX can return a zero point and an inverted sweep direction for an initial overlap.
                contact = hit.distance > 0f ? hit.point : origin;
                normal = hit.distance > 0f && hit.normal.sqrMagnitude > Mathf.Epsilon
                    ? hit.normal.normalized : -direction;
            }
            return !float.IsPositiveInfinity(nearest);
        }
    }

    internal readonly struct ClientShot
    {
        public readonly CameraRay Request;
        public readonly Ray Aim;
        public readonly Vector3 TrailStart;
        public readonly ulong TraceId;

        public ClientShot(CameraRay request, Ray aim, Vector3 trailStart, ulong traceId = 0)
        {
            Request = request;
            Aim = aim;
            TrailStart = trailStart;
            TraceId = traceId;
        }
    }

    internal sealed class RaycastFeedback
    {
        private const int HISTORY_SIZE = 16;
        private const float MISS_RANGE_METERS = 100f;
        private const float TRAIL_SECONDS = 0.075f;
        private const float SURFACE_PROBE_METERS = 0.06f;
        private const float SURFACE_MATCH_METERS = 0.02f;
        private const float TRACE_WIDTH_METERS = 0.028f;
        private const float MIN_SEGMENT_METERS = 0.001f;
        private const float GIZMO_SECONDS = 4f;
        private const string NUMBER = @"(-?\d+\.\d{2})";
        private static readonly Regex HitReport = new Regex(
            @"\ARaycast hit (terrain|player \d+) at \(" + NUMBER + ", " + NUMBER + ", " + NUMBER +
            @"\), " + NUMBER + @" m(?: \[(Head|Body|Protected)\])?\z", RegexOptions.CultureInvariant);
        private static readonly Color TrailColor = new Color(1f, 0.89f, 0.62f);
        private static readonly Color TerrainColor = new Color(1f, 0.55f, 0.12f);
        private static readonly Color BodyColor = new Color(1f, 0.94f, 0.84f);
        private static readonly Color HeadColor = new Color(1f, 0.2f, 0.32f);
        private static readonly Color ProtectedColor = new Color(0.52f, 0.91f, 1f);
        private readonly Transform _parent;
        private readonly Material _material;
        private readonly Trace[] _traces = new Trace[HISTORY_SIZE];
        private readonly Impact[] _history = new Impact[HISTORY_SIZE];
        private readonly RaycastHit[] _coverHits = new RaycastHit[HISTORY_SIZE];
        private int _nextTrace;
        private int _nextImpact;

        private sealed class Trace
        {
            public LineRenderer Line;
            public ulong LocalId;
            public float StartSeconds;
        }

        private sealed class Impact
        {
            public BulletImpact Burst;
            public bool Playing;
            public Vector3 Origin;
            public Vector3 End;
            public Color HitColor;
            public bool HasHit;
            public float StartSeconds;
            public float GizmoUntil = float.NegativeInfinity;
        }

        public RaycastFeedback(Transform parent, Shader shader)
        {
            _parent = parent;
            _material = new Material(shader);
        }

        // A hit report includes the authoritative endpoint and distance; a miss only acknowledges the saved aim.
        internal static bool TryResolve(ClientShot shot, string report, out Vector3 origin, out Vector3 end,
            out ShotTarget target)
        {
            bool hasMuzzle = shot.Request.MuzzleOffset.HasValue;
            origin = hasMuzzle ? shot.TrailStart : shot.Aim.origin;
            end = hasMuzzle ? MuzzleRay(shot, shot.Aim.GetPoint(CameraReach(shot))).GetPoint(MISS_RANGE_METERS)
                : shot.Aim.GetPoint(MISS_RANGE_METERS);
            target = ShotTarget.Miss;
            if (report == "Raycast miss")
            {
                return true;
            }

            Match match = HitReport.Match(report ?? string.Empty);
            if (!match.Success || !ReadNumber(match.Groups[2], out float x) || !ReadNumber(match.Groups[3], out float y) ||
                !ReadNumber(match.Groups[4], out float z) || !ReadNumber(match.Groups[5], out float distance) ||
                distance < 0 || distance > MISS_RANGE_METERS ||
                (match.Groups[1].Value == "terrain" && match.Groups[6].Success))
            {
                return false;
            }
            end = new Vector3(x, y, z);
            if (!hasMuzzle)
            {
                origin = end - shot.Aim.direction * distance;
            }
            target = match.Groups[1].Value == "terrain" ? ShotTarget.Terrain :
                match.Groups[6].Value == "Head" ? ShotTarget.Head :
                match.Groups[6].Value == "Protected" ? ShotTarget.Protected : ShotTarget.Body;
            return true;
        }

        private static bool ReadNumber(Group group, out float value)
        {
            return float.TryParse(group.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
                !float.IsInfinity(value) && !float.IsNaN(value);
        }

        public void ShowLocalTrace(ClientShot shot, Collider ownBarrier, float now)
        {
            Vector3 aimEnd = Clip(shot.Aim, CameraReach(shot), ownBarrier);
            Vector3 end = Clip(MuzzleRay(shot, aimEnd), MISS_RANGE_METERS, ownBarrier);
            ShowTrace(shot.TrailStart, end, shot.TraceId, now);
        }

        private static float CameraReach(ClientShot shot) =>
            MISS_RANGE_METERS + Vector3.Distance(shot.Aim.origin, shot.TrailStart);

        private static Ray MuzzleRay(ClientShot shot, Vector3 aimPoint)
        {
            Vector3 direction = aimPoint - shot.TrailStart;
            if (Vector3.Dot(direction, shot.Aim.direction) <= 0f)
            {
                direction = shot.Aim.direction;
            }
            return new Ray(shot.TrailStart, direction);
        }

        public void ShowRemoteTrace(Vector3 muzzle, Vector3 direction, Collider ownBarrier, float now)
        {
            ShowTrace(muzzle, Clip(new Ray(muzzle, direction), MISS_RANGE_METERS, ownBarrier), 0, now);
        }

        private Vector3 Clip(Ray ray, float rangeMeters, Collider ownBarrier)
        {
            const int MASK = Physics.DefaultRaycastLayers;
            if (!Physics.Raycast(ray, out RaycastHit first, rangeMeters, MASK, QueryTriggerInteraction.Ignore))
            {
                return ray.GetPoint(rangeMeters);
            }
            if (first.collider != ownBarrier)
            {
                return first.point;
            }

            // The shooter's field passes its own shots; nearer overlapping cover still blocks them.
            RaycastHit[] hits = _coverHits;
            int count = Physics.RaycastNonAlloc(ray, hits, rangeMeters, MASK, QueryTriggerInteraction.Ignore);
            if (count == hits.Length)
            {
                hits = Physics.RaycastAll(ray, rangeMeters, MASK, QueryTriggerInteraction.Ignore);
                count = hits.Length;
            }
            float nearest = rangeMeters;
            for (int index = 0; index < count; index++)
            {
                if (hits[index].collider != ownBarrier)
                {
                    nearest = Mathf.Min(nearest, hits[index].distance);
                }
            }
            return ray.GetPoint(nearest);
        }

        private void ShowTrace(Vector3 start, Vector3 end, ulong localId, float now)
        {
            if ((end - start).sqrMagnitude < MIN_SEGMENT_METERS * MIN_SEGMENT_METERS)
            {
                return;
            }
            Trace trace = _traces[_nextTrace] ??= new Trace { Line = MakeLine("BulletTrail", 2) };
            _nextTrace = (_nextTrace + 1) % _traces.Length;
            trace.StartSeconds = now;
            trace.LocalId = localId;
            trace.Line.SetPosition(0, start);
            trace.Line.SetPosition(1, end);
            trace.Line.startWidth = TRACE_WIDTH_METERS;
            trace.Line.endWidth = TRACE_WIDTH_METERS * 0.5f;
            FadeTrace(trace, 0f);
        }

        public void ConfirmShot(ClientShot shot, Vector3 origin, Vector3 end, ShotTarget target, float now,
            Collider ownBarrier = null)
        {
            bool hasHit = target != ShotTarget.Miss;
            if (hasHit && shot.TraceId != 0)
            {
                foreach (Trace trace in _traces)
                {
                    if (trace?.LocalId == shot.TraceId && now - trace.StartSeconds < TRAIL_SECONDS && trace.Line.enabled)
                    {
                        trace.Line.SetPosition(1, end);
                        break;
                    }
                }
            }

            Impact impact = _history[_nextImpact] ??= new Impact();
            _nextImpact = (_nextImpact + 1) % _history.Length;
            impact.Origin = origin;
            impact.End = end;
            impact.StartSeconds = now;
            impact.GizmoUntil = now + GIZMO_SECONDS;
            impact.HasHit = hasHit;
            impact.Playing = hasHit;
            if (!hasHit)
            {
                impact.Burst?.Clear();
                return;
            }
            impact.HitColor = target switch
            {
                ShotTarget.Body => BodyColor,
                ShotTarget.Head => HeadColor,
                ShotTarget.Protected => ProtectedColor,
                _ => TerrainColor
            };
            Vector3 path = end - origin;
            Vector3 incoming = path.sqrMagnitude > MIN_SEGMENT_METERS * MIN_SEGMENT_METERS
                ? path.normalized : shot.Aim.direction;
            Vector3 normal = target == ShotTarget.Terrain ? SurfaceNormal(end, incoming, ownBarrier) : -incoming;
            impact.Burst ??= new BulletImpact(_parent, _material);
            impact.Burst.Play(end, normal, target, unchecked((uint)(shot.TraceId ^ (shot.TraceId >> 32))));
        }

        private Vector3 SurfaceNormal(Vector3 point, Vector3 incoming, Collider ownBarrier)
        {
            // The wire hit point is rounded to centimetres. Only nearby geometry may orient the burst.
            const float maxSquared = SURFACE_MATCH_METERS * SURFACE_MATCH_METERS;
            float bestSquared = maxSquared;
            Vector3 normal = -incoming;
            ProbeSurface(point, incoming, ownBarrier, ref bestSquared, ref normal);
            if (bestSquared == maxSquared)
            {
                // At grazing angles rounding can move an entire short ray off the face.
                ProbeSurface(point, Vector3.right * (incoming.x < 0f ? -1f : 1f), ownBarrier, ref bestSquared, ref normal);
                ProbeSurface(point, Vector3.up * (incoming.y < 0f ? -1f : 1f), ownBarrier, ref bestSquared, ref normal);
                ProbeSurface(point, Vector3.forward * (incoming.z < 0f ? -1f : 1f), ownBarrier, ref bestSquared, ref normal);
            }
            return Vector3.Dot(normal, incoming) > 0f ? -normal : normal;
        }

        private void ProbeSurface(Vector3 point, Vector3 direction, Collider ownBarrier, ref float bestSquared,
            ref Vector3 normal)
        {
            var probe = new Ray(point - direction * SURFACE_PROBE_METERS, direction);
            float length = 2f * SURFACE_PROBE_METERS;
            RaycastHit[] hits = _coverHits;
            int count = Physics.RaycastNonAlloc(probe, hits, length, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            if (count == hits.Length)
            {
                hits = Physics.RaycastAll(probe, length, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                count = hits.Length;
            }
            for (int index = 0; index < count; index++)
            {
                RaycastHit hit = hits[index];
                float distanceSquared = (hit.point - point).sqrMagnitude;
                if (hit.collider != ownBarrier && distanceSquared < bestSquared && hit.normal.sqrMagnitude > Mathf.Epsilon)
                {
                    normal = hit.normal;
                    bestSquared = distanceSquared;
                }
            }
        }

        private LineRenderer MakeLine(string name, int count)
        {
            var obj = new GameObject(name);
            obj.transform.SetParent(_parent, false);
            var line = obj.AddComponent<LineRenderer>();
            line.sharedMaterial = _material;
            line.useWorldSpace = true;
            line.positionCount = count;
            line.enabled = false;
            line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            line.receiveShadows = false;
            return line;
        }

        public void Update(float now)
        {
            foreach (Trace trace in _traces)
            {
                if (trace?.Line != null && trace.Line.enabled)
                {
                    FadeTrace(trace, now - trace.StartSeconds);
                }
            }
            foreach (Impact impact in _history)
            {
                if (impact != null && impact.Playing)
                {
                    float ageSeconds = now - impact.StartSeconds;
                    impact.Burst.Render(ageSeconds);
                    impact.Playing = ageSeconds < BulletImpact.DURATION_SECONDS;
                }
            }
        }

        private static void FadeTrace(Trace trace, float age)
        {
            trace.Line.enabled = age < TRAIL_SECONDS;
            if (!trace.Line.enabled)
            {
                return;
            }
            Color color = TrailColor;
            float opacity = trace.LocalId == 0 ? 0.63f : 0.95f;
            color.a = opacity * (1f - Mathf.Clamp01(age / TRAIL_SECONDS));
            trace.Line.startColor = color;
            color.a *= 0.65f;
            trace.Line.endColor = color;
        }

        public void DrawGizmos(float now)
        {
            foreach (Impact effect in _history)
            {
                if (effect == null || now > effect.GizmoUntil)
                {
                    continue;
                }
                Gizmos.color = effect.HasHit ? effect.HitColor : Color.cyan;
                Gizmos.DrawLine(effect.Origin, effect.End);
                Gizmos.DrawWireSphere(effect.Origin, 0.06f);
                if (effect.HasHit)
                {
                    Gizmos.DrawWireSphere(effect.End, 0.13f);
                }
            }
        }

        public void Clear()
        {
            foreach (Trace trace in _traces)
            {
                if (trace?.Line != null)
                {
                    trace.Line.enabled = false;
                    trace.LocalId = 0;
                }
            }
            foreach (Impact impact in _history)
            {
                if (impact != null)
                {
                    impact.Burst?.Clear();
                    impact.Playing = false;
                    impact.GizmoUntil = float.NegativeInfinity;
                }
            }
        }

        public void Dispose()
        {
            foreach (Trace trace in _traces)
            {
                if (trace?.Line != null)
                {
                    UnityEngine.Object.Destroy(trace.Line.gameObject);
                }
            }
            foreach (Impact impact in _history)
            {
                impact?.Burst?.Dispose();
            }
            UnityEngine.Object.Destroy(_material);
        }
    }
}
