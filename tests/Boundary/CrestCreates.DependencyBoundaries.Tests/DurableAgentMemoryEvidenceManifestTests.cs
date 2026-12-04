using CrestCreates.Agent.Memory.Persistence.Testing.Manifest;
using Xunit;

namespace CrestCreates.DependencyBoundaries.Tests;

public class DurableAgentMemoryEvidenceManifestTests
{
    [Fact]
    public void ManifestCaseIds_Should_MatchApprovedAcceptanceCases()
    {
        var expectedIds = AcceptanceContracts.Required.DurableMemoryCases;
        var manifestIds = DurableAgentMemoryCaseManifest.Cases
            .Select(caseItem => caseItem.CaseId)
            .ToArray();

        Assert.True(
            expectedIds.Length == DurableAgentMemoryCaseManifest.CaseCount,
            $"The acceptance contract must define exactly {DurableAgentMemoryCaseManifest.CaseCount} cases, got {expectedIds.Length}.");
        Assert.True(
            expectedIds.SequenceEqual(manifestIds, StringComparer.Ordinal),
            $"Approved Case IDs and the manifest must be identical.{Environment.NewLine}"
            + $"Approved: {string.Join(", ", expectedIds)}{Environment.NewLine}"
            + $"Manifest: {string.Join(", ", manifestIds)}");
        Assert.True(
            expectedIds.Distinct(StringComparer.Ordinal).Count() == expectedIds.Length,
            "Approved Case IDs must not contain duplicates.");
    }

    [Fact]
    public void ManifestEvidence_Should_HaveExactly98UniqueTuples()
    {
        var tuples = DurableAgentMemoryCaseManifest.EvidenceTuples;
        Assert.True(
            tuples.Count == DurableAgentMemoryCaseManifest.EvidenceTupleCount,
            $"Manifest must contain exactly {DurableAgentMemoryCaseManifest.EvidenceTupleCount} evidence tuples, got {tuples.Count}.");

        var duplicates = tuples
            .GroupBy(tuple => (tuple.CaseId, tuple.Kind, tuple.ExactFullyQualifiedTestName))
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToArray();
        Assert.True(
            duplicates.Length == 0,
            $"Evidence tuples must be unique by (CaseId, EvidenceKind, FQN): {string.Join(", ", duplicates)}");
    }

    [Fact]
    public void ManifestEvidenceCounts_Should_MatchFrozenPerKindCounts()
    {
        var counts = DurableAgentMemoryCaseManifest.EvidenceCountByKind;
        Assert.Equal(28, counts[DurableAgentMemoryEvidenceKind.InMemorySemantic]);
        Assert.Equal(24, counts[DurableAgentMemoryEvidenceKind.PostgreSqlSemantic]);
        Assert.Equal(5, counts[DurableAgentMemoryEvidenceKind.PostgreSqlConcurrency]);
        Assert.Equal(8, counts[DurableAgentMemoryEvidenceKind.PostgreSqlRestart]);
        Assert.Equal(10, counts[DurableAgentMemoryEvidenceKind.PostgreSqlFailureInjection]);
        Assert.Equal(2, counts[DurableAgentMemoryEvidenceKind.CrashWorker]);
        Assert.Equal(5, counts[DurableAgentMemoryEvidenceKind.PostgreSqlComposition]);
        Assert.Equal(3, counts[DurableAgentMemoryEvidenceKind.AccountabilityComposition]);
        Assert.Equal(5, counts[DurableAgentMemoryEvidenceKind.RecallExpansionParity]);
        Assert.Equal(2, counts[DurableAgentMemoryEvidenceKind.Migration]);
        Assert.Equal(1, counts[DurableAgentMemoryEvidenceKind.JsonArchitecture]);
        Assert.Equal(3, counts[DurableAgentMemoryEvidenceKind.Boundary]);
        Assert.Equal(1, counts[DurableAgentMemoryEvidenceKind.NativeAot]);
        Assert.Equal(1, counts[DurableAgentMemoryEvidenceKind.CanonicalBuild]);
        var total = counts.Values.Sum();
        Assert.True(
            total == 98,
            $"Per-kind evidence counts must sum to the frozen total of 98, got {total}.");
    }

    [Fact]
    public void EveryCase_Should_HaveAtLeastOneEvidenceTuple()
    {
        var empty = DurableAgentMemoryCaseManifest.Cases
            .Where(caseItem => caseItem.Evidence.Count == 0)
            .Select(caseItem => caseItem.CaseId)
            .ToArray();
        Assert.True(empty.Length == 0, $"Every Case must have at least one requirement: {string.Join(", ", empty)}");
    }

    [Fact]
    public void EvidenceOwningSlices_Should_BeWithin2To11()
    {
        var invalid = DurableAgentMemoryCaseManifest.EvidenceTuples
            .Where(tuple => tuple.OwningSlice is < 2 or > 11)
            .Select(tuple => $"{tuple.CaseId}/{tuple.Kind}@{tuple.OwningSlice}")
            .ToArray();
        Assert.True(invalid.Length == 0, $"Evidence owning Slices must be within 2-11: {string.Join(", ", invalid)}");
    }

    [Fact]
    public void EvidenceTuples_Should_CarryExactFullyQualifiedTestNames()
    {
        var malformed = DurableAgentMemoryCaseManifest.EvidenceTuples
            .Where(tuple => tuple.ExactFullyQualifiedTestName.Count(character => character == '.') < 2
                || string.IsNullOrWhiteSpace(tuple.ExactFullyQualifiedTestName))
            .Select(tuple => $"{tuple.CaseId}/{tuple.Kind}")
            .ToArray();
        Assert.True(malformed.Length == 0, $"Evidence tuples must carry a namespace-qualified FQN: {string.Join(", ", malformed)}");
    }
}
