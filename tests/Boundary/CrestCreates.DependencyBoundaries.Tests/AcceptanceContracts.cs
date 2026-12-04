using System.Text.Json;

namespace CrestCreates.DependencyBoundaries.Tests;

internal sealed record AcceptanceContracts(
    string[] AccountabilityTests,
    string[] DurableMemoryCases,
    string[] DurableMemorySharedTests,
    string[] DurableMemoryPostgreSqlGroups,
    string[] DurableMemoryPostgreSqlTests)
{
    public static AcceptanceContracts Required { get; } = Read();

    private static AcceptanceContracts Read()
    {
        var path = Path.Combine(
            DependencyBoundaryTestsHelpers.FindRepoRoot().FullName,
            "tests/Boundary/CrestCreates.DependencyBoundaries.Tests/AcceptanceContracts.json");
        return JsonSerializer.Deserialize<AcceptanceContracts>(File.ReadAllText(path))
            ?? throw new InvalidDataException($"No acceptance contracts in {path}.");
    }
}
