namespace FallbackPlan.ArchitectureTests;

/// <summary>
/// Restricts a test to runs that ask for a rebuild of the whole tree, by
/// setting <c>FALLBACKPLAN_REBUILD_TESTS=1</c>: the source-archive job, or a
/// developer who wants the answer. Everywhere else the test reports as
/// skipped with this reason, never as a pass. Two builds of every program
/// under src cost minutes of every processor a runner has, which the matrix
/// would take from the suites it is waiting on.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false)]
public sealed class RebuildConditionAttribute : ConditionBaseAttribute
{
    /// <summary>The opt-in variable the source-archive job sets.</summary>
    public const string Variable = "FALLBACKPLAN_REBUILD_TESTS";

    /// <summary>Restricts the test to runs that ask for a rebuild.</summary>
    public RebuildConditionAttribute()
        : base(ConditionMode.Include)
    {
    }

    /// <inheritdoc />
    public override bool ShouldRun => Environment.GetEnvironmentVariable(Variable) == "1";

    /// <inheritdoc />
    public override string? IgnoreMessage =>
        $"Runs only where a rebuild of the whole tree is asked for ({Variable}=1) — the source-archive job asks; this run did not.";

    /// <inheritdoc />
    public override string GroupName => "Rebuild";
}
