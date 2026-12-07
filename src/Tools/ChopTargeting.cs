using Beaver.Core;
using Beaver.Trees;
using Godot;

namespace Beaver.Tools;

/// <summary>What the axe would hit right now. Branch &gt;= 0 means a branch (limbing) instead of the trunk.</summary>
public readonly record struct ChopTarget(int TreeId, int PieceStart, Vector3 Point, Vector3 Normal, float Height, float Angle, Node3D Frame, int Branch = -1)
{
    public bool IsBranch => Branch >= 0;
}

/// <summary>
/// Finds the trunk under the crosshair within reach. Falls back to aim assist (closest trunk
/// to the aim ray) so controllers don't need pixel-perfect aim.
/// </summary>
public static class ChopTargeting
{
    public static ChopTarget? Find(Camera3D camera, Vector3 chest, float reach, float assist, Rid exclude)
    {
        using var _ = Profiler.Measure("Axe.Target");
        Vector3 from = camera.GlobalPosition;
        Vector3 dir = -camera.GlobalBasis.Z;
        float length = from.DistanceTo(chest) + reach + 1f;

        var query = PhysicsRayQueryParameters3D.Create(from, from + dir * length, Layers.Choppable, new Godot.Collections.Array<Rid> { exclude });
        query.CollideWithAreas = true; // branch hitboxes are Area3Ds
        var hit = camera.GetWorld3D().DirectSpaceState.IntersectRay(query);
        if (hit.Count > 0)
        {
            var point = hit["position"].AsVector3();
            if (hit["collider"].AsGodotObject() is Area3D area && area.GetParent() is TreePiece piece && point.DistanceTo(chest) <= reach)
            {
                int branch = TreePiece.BranchFromShape(area, hit["shape"].AsInt32());
                if (branch >= 0) return Make(piece, point) with { Branch = branch, Normal = hit["normal"].AsVector3() };
            }
            else if (hit["collider"].AsGodotObject() is Node3D frame && frame.HasMeta(TreeMeta.TreeId) && point.DistanceTo(chest) <= reach)
                return Make(frame, point);
        }

        if (assist <= 0 || TreeManager.Instance == null) return null;

        // Aim assist: closest trunk axis to the aim ray, within radius + assist and reach.
        ChopTarget? best = null;
        float bestDistance = float.MaxValue;
        foreach (var t in TreeManager.Instance.Targets())
        {
            Vector3 a = t.Frame.GlobalTransform * new Vector3(0, t.StartHeight, 0);
            Vector3 b = t.Frame.GlobalTransform * new Vector3(0, t.EndHeight, 0);
            ClosestPoints(from, dir, a, b, out float rayT, out Vector3 onRay, out Vector3 onAxis);
            if (rayT < 0) continue;
            float distance = onRay.DistanceTo(onAxis);
            if (distance > t.Radius + assist || distance >= bestDistance) continue;
            var outward = onRay - onAxis;
            var axisDir = (b - a).Normalized();
            outward -= axisDir * outward.Dot(axisDir);
            if (outward.LengthSquared() < 1e-6f) outward = -dir;
            var surface = onAxis + outward.Normalized() * t.Radius;
            if (surface.DistanceTo(chest) > reach) continue;
            bestDistance = distance;
            best = Make(t.Frame, surface);
        }
        return best;
    }

    private static ChopTarget Make(Node3D frame, Vector3 point)
    {
        var local = frame.GlobalTransform.AffineInverse() * point;
        float angle = Mathf.Atan2(local.Z, local.X);
        var normal = (frame.GlobalBasis * new Vector3(Mathf.Cos(angle), 0, Mathf.Sin(angle))).Normalized();
        return new ChopTarget(frame.GetMeta(TreeMeta.TreeId).AsInt32(), frame.GetMeta(TreeMeta.PieceStart).AsInt32(), point, normal, local.Y, angle, frame);
    }

    /// <summary>Closest points between an infinite ray and a segment.</summary>
    private static void ClosestPoints(Vector3 origin, Vector3 dir, Vector3 a, Vector3 b, out float rayT, out Vector3 onRay, out Vector3 onSegment)
    {
        Vector3 u = dir, v = b - a, w = origin - a;
        float uu = u.Dot(u), uv = u.Dot(v), vv = v.Dot(v), uw = u.Dot(w), vw = v.Dot(w);
        float denom = uu * vv - uv * uv;
        float s = denom < 1e-6f ? 0 : (uv * vw - vv * uw) / denom;
        float t = denom < 1e-6f ? (vv > 0 ? vw / vv : 0) : (uu * vw - uv * uw) / denom;
        t = Mathf.Clamp(t, 0f, 1f);
        // Re-project onto the ray for the clamped segment point.
        onSegment = a + v * t;
        s = (onSegment - origin).Dot(u) / uu;
        rayT = s;
        onRay = origin + u * s;
    }
}
