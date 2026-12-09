namespace Scenarios;

// One measured case. The harness calls Setup once, then RunAsync repeatedly and divides the elapsed time by
// OperationsPerRun. A synchronous case returns a completed ValueTask. A case that can't run on a platform
// throws from Setup, and the harness records the exception instead of a time.
public interface IScenario
{
    // Short group name, e.g. "lock", "start-join", "fork-join", "handoff", "nesting".
    string Group { get; }

    // Unique name within the catalog, e.g. "lock/vlock-uncontended".
    string Name { get; }

    int OperationsPerRun { get; }

    void Setup();

    ValueTask RunAsync();
}
