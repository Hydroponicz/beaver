namespace Beaver.Sim;

/// <summary>Where a player was standing and facing when the game was saved.</summary>
public sealed class PlayerPose
{
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }
    /// <summary>Camera yaw (radians, same convention as the camera rig).</summary>
    public float Yaw { get; set; }
}

/// <summary>Record the issuing player's position (sent before saving; each player's own machine is authoritative for it).</summary>
public sealed record SetPlayerPoseCommand(float X, float Y, float Z, float Yaw) : ISimCommand
{
    public void Execute(SimContext ctx) =>
        ctx.State.Players[ctx.PlayerId] = new PlayerPose { X = X, Y = Y, Z = Z, Yaw = Yaw };
}
