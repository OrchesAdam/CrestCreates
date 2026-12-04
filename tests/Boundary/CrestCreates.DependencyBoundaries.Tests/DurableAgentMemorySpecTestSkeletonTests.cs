using CrestCreates.Agent.Memory.Persistence.Testing.Manifest;
using Xunit;

namespace CrestCreates.DependencyBoundaries.Tests;

public class DurableAgentMemorySpecTestSkeletonTests
{
    [Fact]
    public void SkeletonSharedMethods_Should_MatchApprovedAcceptanceContract()
    {
        var names = AcceptanceContracts.Required.DurableMemorySharedTests;
        var expected = DurableAgentMemorySpecTestSkeleton.SharedRequiredMethodNames
            .Select(entry => entry.Name)
            .ToArray();

        Assert.True(
            names.Length == expected.Length
            && names.SequenceEqual(expected, StringComparer.Ordinal),
            $"The acceptance contract must define exactly the 31 frozen shared skeleton names.{Environment.NewLine}"
            + $"Approved names ({names.Length}): {string.Join(", ", names)}{Environment.NewLine}"
            + $"Skeleton names ({expected.Length}): {string.Join(", ", expected)}");
    }

    [Fact]
    public void SkeletonPostgreSqlGroups_Should_MatchApprovedAcceptanceContract()
    {
        var groups = AcceptanceContracts.Required.DurableMemoryPostgreSqlGroups;
        var expected = DurableAgentMemorySpecTestSkeleton.PostgreSqlRequiredGroupNames
            .Select(entry => entry.Name)
            .ToArray();

        Assert.True(
            groups.Length == expected.Length
            && groups.SequenceEqual(expected, StringComparer.Ordinal),
            $"The acceptance contract must define exactly the 6 frozen PostgreSQL group names.{Environment.NewLine}"
            + $"Approved groups: {string.Join(", ", groups)}{Environment.NewLine}"
            + $"Skeleton groups: {string.Join(", ", expected)}");
    }

    [Fact]
    public void SkeletonPostgreSqlMethods_Should_MatchApprovedAcceptanceContract()
    {
        var methods = AcceptanceContracts.Required.DurableMemoryPostgreSqlTests;
        var expected = DurableAgentMemorySpecTestSkeleton.PostgreSqlRequiredMethodNames
            .Select(entry => entry.Name)
            .ToArray();

        Assert.True(
            methods.Length == expected.Length
            && methods.SequenceEqual(expected, StringComparer.Ordinal),
            $"The acceptance contract must define exactly the 7 frozen PostgreSQL method names.{Environment.NewLine}"
            + $"Approved methods: {string.Join(", ", methods)}{Environment.NewLine}"
            + $"Skeleton methods: {string.Join(", ", expected)}");
    }

    [Fact]
    public void SkeletonUnion_Should_ContainExactly44UniqueNames()
    {
        var names = DurableAgentMemorySpecTestSkeleton.SpecRequiredTestNames;
        Assert.True(names.Count == 44, $"Spec skeleton union must contain 44 names, got {names.Count}.");
        Assert.True(
            names.Distinct(StringComparer.Ordinal).Count() == 44,
            "Spec skeleton union must not contain duplicate names.");
        Assert.True(
            DurableAgentMemorySpecTestSkeleton.OwningSliceByName.Keys.Count() == 44,
            "Every skeleton name must record an owning Slice.");
    }

    [Fact]
    public void SkeletonOwningSlices_Should_BeWithin2To11()
    {
        var invalid = DurableAgentMemorySpecTestSkeleton.OwningSliceByName
            .Where(pair => pair.Value is < 2 or > 11)
            .Select(pair => $"{pair.Key}@{pair.Value}")
            .ToArray();
        Assert.True(invalid.Length == 0, $"Skeleton owning Slices must be within 2-11: {string.Join(", ", invalid)}");
    }
}
