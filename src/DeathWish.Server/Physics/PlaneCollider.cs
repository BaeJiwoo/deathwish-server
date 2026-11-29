using System.Numerics;
using BepuPhysics;
using BepuPhysics.Collidables;

namespace DeathWish.Server.Physics;

/// <summary>A horizontal rectangle. Width runs along X and depth along Z, both in meters.</summary>
internal sealed class PlaneCollider : Collider
{
    public float WidthMeters { get; }
    public float DepthMeters { get; }

    protected override Vector3 HalfSizeMeters => new(WidthMeters / 2, 0, DepthMeters / 2);

    public PlaneCollider(Vector3 centerWorldPositionMeters, float widthMeters, float depthMeters)
        : base(centerWorldPositionMeters)
    {
        if (!float.IsFinite(widthMeters) || widthMeters <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(widthMeters));
        }
        if (!float.IsFinite(depthMeters) || depthMeters <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(depthMeters));
        }

        WidthMeters = widthMeters;
        DepthMeters = depthMeters;
    }

    internal override void RegisterStatic(Simulation simulation)
    {
        var half = HalfSizeMeters;
        var a = new Vector3(-half.X, 0, -half.Z);
        var b = new Vector3(half.X, 0, -half.Z);
        var c = new Vector3(half.X, 0, half.Z);
        var d = new Vector3(-half.X, 0, half.Z);

        // A shared mesh lets Bepu discard internal-edge contacts when a fast player crosses the diagonal.
        var floor = new StaticMeshCollider(CenterWorldPositionMeters, half, [new Triangle(a, b, c), new Triangle(a, c, d)]);
        floor.RegisterStatic(simulation);
    }
}
