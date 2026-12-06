using Xunit;

// Data registries (UpgradeDb, ChallengeDb) are static, so tests must not run in parallel.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
