namespace VirtualThreads;

/// <summary>A wait condition as a struct, so blocking code specialises on it instead of calling a delegate.</summary>
internal interface IVCondition
{
    bool IsTrue { get; }

    // What the condition waits on, for the deadlock report.
    object? Target { get; }
}
