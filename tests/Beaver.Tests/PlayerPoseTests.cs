using System.IO;
using Beaver.Save;
using Beaver.Sim;
using Xunit;

namespace Beaver.Tests;

public class PlayerPoseTests
{
    [Fact]
    public void Pose_Command_Records_The_Issuing_Player()
    {
        var sim = new Simulation();
        sim.Execute(new SetPlayerPoseCommand(1, 2, 3, 0.5f));
        sim.Execute(new SetPlayerPoseCommand(7, 8, 9, -1f), playerId: 3);
        Assert.Equal(3f, sim.State.Players[Simulation.LocalPlayerId].Z);
        Assert.Equal(7f, sim.State.Players[3].X);
        Assert.Equal(2, sim.State.Players.Count);
    }

    [Fact]
    public void Pose_Survives_Save_And_Load()
    {
        string dir = Path.Combine(Path.GetTempPath(), "beaver-pose-" + System.Guid.NewGuid());
        try
        {
            var saves = new SaveSystem(dir);
            var sim = new Simulation();
            sim.Execute(new SetPlayerPoseCommand(-12.5f, 30f, 44f, 2f));
            saves.Save("p", sim.State, "test");
            var pose = saves.Load("p").State.Players[Simulation.LocalPlayerId];
            Assert.Equal(-12.5f, pose.X);
            Assert.Equal(44f, pose.Z);
            Assert.Equal(2f, pose.Yaw);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public void Old_Saves_Without_Players_Load()
    {
        string dir = Path.Combine(Path.GetTempPath(), "beaver-pose-" + System.Guid.NewGuid());
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "old.json"), "{\"FormatVersion\":1,\"State\":{\"Money\":5,\"Players\":null}}");
            var state = new SaveSystem(dir).Load("old").State;
            Assert.Empty(state.Players);
            Assert.Equal(5, state.Money);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
}
