namespace Scenarios;

public static class ScenarioCatalog
{
    // Baselines (no virtual-thread library) come from Baselines/Baselines.cs;
    // virtual-thread cases from VirtualThreads/VirtualThreadScenarios.cs.
    public static IReadOnlyList<IScenario> All => [.. Baselines.All, .. VirtualThreadScenarios.All];
}
