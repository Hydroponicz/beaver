using Beaver.Sim;
using Godot;

namespace Beaver.Workers;

/// <summary>
/// One woodcutter on screen (placeholder look: a red capsule with a hard hat and an axe). Follows the
/// sim's position smoothly, swings the axe on every hit, shows a name/status tag up close and a rope
/// to the log while hauling. Display only: everything it shows comes from the <see cref="Worker"/> data.
/// </summary>
public partial class WorkerView : Node3D
{
    public int WorkerId { get; private set; }

    private Node3D _axePivot = null!;
    private Label3D _tag = null!;
    private MeshInstance3D _rope = null!;
    private double _swing = -1; // seconds into the current swing, -1 = resting
    private bool _placed;

    private const float SwingTime = 0.45f;

    public void Init(Worker w)
    {
        WorkerId = w.Id;
        Name = $"Worker{w.Id}";
        var shirt = new StandardMaterial3D { AlbedoColor = new Color("B8483B") };
        var dark = new StandardMaterial3D { AlbedoColor = new Color("2E2E33") };
        var hat = new StandardMaterial3D { AlbedoColor = new Color("F2711C") };
        var wood = new StandardMaterial3D { AlbedoColor = new Color("8A6440") };
        var steel = new StandardMaterial3D { AlbedoColor = new Color("B9BEC4"), Metallic = 0.6f, Roughness = 0.35f };

        AddChild(new MeshInstance3D { Mesh = new CapsuleMesh { Radius = 0.32f, Height = 1.7f }, Position = new Vector3(0, 0.85f, 0), MaterialOverride = shirt });
        // Hard hat with a brim pointing forward (+X is "forward" for the sim's facing angle).
        AddChild(new MeshInstance3D { Mesh = new CylinderMesh { TopRadius = 0.2f, BottomRadius = 0.27f, Height = 0.16f }, Position = new Vector3(0, 1.72f, 0), MaterialOverride = hat });
        AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.16f, 0.03f, 0.34f) }, Position = new Vector3(0.3f, 1.65f, 0), MaterialOverride = hat });
        AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.08f, 0.08f, 0.26f) }, Position = new Vector3(0.3f, 1.45f, 0), MaterialOverride = dark });

        // The axe hangs from the right shoulder and swings forward-down around the pivot's Z axis.
        _axePivot = new Node3D { Name = "Axe", Position = new Vector3(0.05f, 1.25f, 0.36f) };
        AddChild(_axePivot);
        _axePivot.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.05f, 0.8f, 0.05f) }, Position = new Vector3(0, -0.35f, 0), MaterialOverride = wood });
        _axePivot.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.2f, 0.15f, 0.03f) }, Position = new Vector3(0.08f, -0.7f, 0), MaterialOverride = steel });
        SetAxe(Rest);

        _tag = new Label3D
        {
            // Same size on screen at any distance, small enough not to cover the view up close.
            Billboard = BaseMaterial3D.BillboardModeEnum.Enabled, Position = new Vector3(0, 2.15f, 0), FontSize = 30, PixelSize = 0.0007f,
            FixedSize = true, OutlineSize = 8, Modulate = Colors.White,
        };
        AddChild(_tag);

        _rope = new MeshInstance3D { Mesh = new CylinderMesh { TopRadius = 0.02f, BottomRadius = 0.02f, Height = 1f, RadialSegments = 6 }, MaterialOverride = new StandardMaterial3D { AlbedoColor = new Color("C9B07A") }, Visible = false, TopLevel = true };
        AddChild(_rope);
    }

    private const float Rest = 0.35f;   // radians: axe hanging slightly forward
    private const float Raised = -2.3f; // over the shoulder
    private const float Down = 1.4f;    // the strike

    private void SetAxe(float angle) => _axePivot.Rotation = new Vector3(0, 0, angle); // + = forward (toward +X)

    /// <summary>Play one swing (called when this woodcutter's hit or branch cut lands).</summary>
    public void Swing() => _swing = 0;

    public void UpdateFrom(Worker w, GameState state, Vector3 cameraPos, double delta)
    {
        var world = Game.Instance.Sim.World;
        var target = new Vector3(w.X, world.Height(w.X, w.Z), w.Z);
        if (!_placed || GlobalPosition.DistanceTo(target) > 8f) { GlobalPosition = target; _placed = true; }
        else GlobalPosition = GlobalPosition.Lerp(target, 1f - Mathf.Exp(-14f * (float)delta));
        // Sim facing is atan2(z, x) with +X forward; Godot yaw turns -Z, so rotate by -facing.
        float yaw = -w.Facing;
        Rotation = new Vector3(0, Mathf.LerpAngle(Rotation.Y, yaw, 1f - Mathf.Exp(-12f * (float)delta)), 0);

        // Axe: quick strike, slower recovery.
        if (_swing >= 0)
        {
            _swing += delta;
            float t = (float)(_swing / SwingTime);
            float a = t < 0.35f ? Mathf.Lerp(Rest, Raised, t / 0.35f)
                : t < 0.5f ? Mathf.Lerp(Raised, Down, (t - 0.35f) / 0.15f)
                : t < 1f ? Mathf.Lerp(Down, Rest, (t - 0.5f) / 0.5f) : Rest;
            SetAxe(a);
            if (t >= 1f) _swing = -1;
        }

        // Name and what they're up to, only when you're close enough to read it.
        float dist = cameraPos.DistanceTo(GlobalPosition);
        _tag.Visible = dist < 30f;
        if (_tag.Visible)
        {
            _tag.Text = $"{w.Name}\n{WorkerDb.Describe(state, w)}";
            _tag.Modulate = new Color(w.Task == WorkerTask.Unpaid ? new Color("F0604D") : Colors.White, Mathf.Clamp((30f - dist) / 8f, 0f, 1f));
        }

        UpdateRope(w, state);
    }

    private void UpdateRope(Worker w, GameState state)
    {
        _rope.Visible = false;
        if (w.Task != WorkerTask.Hauling) return;
        var tree = state.Trees.Find(t => t.Id == w.TreeId);
        var piece = tree?.Pieces.Find(p => p.Start == w.PieceStart && !p.IsStump);
        if (tree == null || piece?.Pose == null) return;
        var log = Beaver.Trees.TreeManager.Instance?.PieceOf(tree.Id, piece.Start);
        Vector3 butt;
        if (log != null && IsInstanceValid(log)) butt = log.AxisWorld().A;
        else
        {
            var (b, _) = WorkerSystem.Ends(tree, piece);
            butt = new Vector3(b.X, b.Y, b.Z);
        }
        var hand = GlobalTransform * new Vector3(-0.1f, 1.0f, 0.3f);
        float len = hand.DistanceTo(butt);
        if (len < 0.05f) return;
        _rope.Visible = true;
        var dir = (butt - hand) / len;
        var up = Mathf.Abs(dir.Dot(Vector3.Forward)) > 0.95f ? Vector3.Right : Vector3.Forward;
        var x = dir.Cross(up).Normalized();
        _rope.GlobalTransform = new Transform3D(new Basis(x, dir * len, x.Cross(dir)), (hand + butt) * 0.5f);
    }
}
