using System.Linq;
using Beaver.Sim.Trees;

namespace Beaver.Sim.World;

/// <summary>
/// Generated trees have no sim data until someone touches them. The presentation layer refers
/// to an untouched tree by a negative id (<see cref="VirtualId"/>); commands resolve it here,
/// which "claims" the tree: real <see cref="TreeData"/> is created from the generator and saved
/// from then on, and the generated copy is hidden. Deterministic, so co-op hosts and clients agree.
/// </summary>
public static class TreeClaims
{
    public static int VirtualId(int sourceId) => -sourceId - 2;
    public static int SourceOf(int virtualId) => -virtualId - 2;
    public static bool IsVirtual(int treeId) => treeId <= -2; // -1 stays "no tree"

    /// <summary>The tree for an id, claiming a generated tree if needed. Null if there is none.</summary>
    public static TreeData? Resolve(SimContext ctx, int treeId)
    {
        var s = ctx.State;
        if (!IsVirtual(treeId)) return s.Trees.FirstOrDefault(t => t.Id == treeId);
        int source = SourceOf(treeId);
        if (s.ClaimedSources.Contains(source)) return s.Trees.FirstOrDefault(t => t.Source == source);
        if (ctx.Sim.World.Forest.Get(source) is not { } gen) return null;
        var tree = ForestGen.MakeData(gen, s.NextTreeId++);
        s.Trees.Add(tree);
        s.ClaimedSources.Add(source);
        ctx.Emit(new TreeClaimed(source, tree.Id));
        return tree;
    }
}
