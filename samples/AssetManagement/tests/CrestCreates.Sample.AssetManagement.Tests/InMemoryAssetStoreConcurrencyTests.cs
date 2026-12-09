using System.Collections.Concurrent;
using CrestCreates.Sample.AssetManagement.Domain.Entities;
using CrestCreates.Sample.AssetManagement.Persistence;

namespace CrestCreates.Sample.AssetManagement.Tests;

/// <summary>R5-01: the in-memory store treats the persisted stamp as a snapshot CAS, and the
/// check-and-update runs atomically — two snapshots carrying the same stamp cannot both commit.</summary>
public sealed class InMemoryAssetStoreConcurrencyTests
{
    [Fact]
    public async Task Stale_stamp_is_rejected_and_the_row_stays_untouched()
    {
        var store = new InMemoryAssetStore();
        var asset = CreateAsset("tenant-a", "MEM-001");
        await store.AddAsync(asset);

        var snapshot = (await store.GetAsync("tenant-a", asset.Id))!;
        var stamp = snapshot.ConcurrencyStamp;
        snapshot.UpdateDetails("First write", "r5-01", "Equipment", "bay-1", "manager-1");
        await store.UpdateAsync(snapshot, stamp);

        var stale = (await store.GetAsync("tenant-a", asset.Id))!;
        stale.UpdateDetails("Stale write", "r5-01", "Equipment", "bay-1", "manager-1");
        var attempt = () => store.UpdateAsync(stale, stamp);
        await attempt.Should().ThrowAsync<InvalidOperationException>(
            "the stamped conditional write must reject a snapshot built from an old version");

        var persisted = (await store.GetAsync("tenant-a", asset.Id))!;
        persisted.Name.Should().Be("First write");
        persisted.ConcurrencyStamp.Should().NotBe(stamp);
    }

    [Fact]
    public async Task Two_snapshots_carrying_the_same_stamp_race_and_exactly_one_write_wins()
    {
        var store = new InMemoryAssetStore();

        for (var iteration = 0; iteration < 100; iteration++)
        {
            var asset = CreateAsset("tenant-a", $"MEM-{iteration:D3}");
            await store.AddAsync(asset);
            var expectedStamp = asset.ConcurrencyStamp;

            var first = (await store.GetAsync("tenant-a", asset.Id))!;
            var second = (await store.GetAsync("tenant-a", asset.Id))!;
            first.UpdateDetails($"First {iteration}", "r5-01", "Equipment", "bay-1", "manager-1");
            second.UpdateDetails($"Second {iteration}", "r5-01", "Equipment", "bay-2", "manager-1");

            var succeeded = new ConcurrentBag<Asset>();
            using var gate = new Barrier(2);
            Task Attempt(Asset snapshot) => Task.Run(async () =>
            {
                gate.SignalAndWait();
                try
                {
                    await store.UpdateAsync(snapshot, expectedStamp);
                    succeeded.Add(snapshot);
                }
                catch (InvalidOperationException)
                {
                    // Losing the CAS is the expected outcome for one of the two racers.
                }
            });

            await Task.WhenAll(Attempt(first), Attempt(second));

            // Which snapshot wins is scheduling-dependent; the invariant is exactly-one-wins.
            succeeded.Should().ContainSingle(
                $"the atomic check-and-update must admit a single writer for iteration {iteration}");
            var persisted = (await store.GetAsync("tenant-a", asset.Id))!;
            persisted.Name.Should().Be(succeeded.Single().Name);
            persisted.ConcurrencyStamp.Should().NotBe(expectedStamp);
        }
    }

    private static Asset CreateAsset(string tenantId, string tag)
        => new(Guid.NewGuid(), tenantId, tag, "Engineering laptop", "R5-01 probe", "Equipment",
            Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"), "Shanghai", "manager-1");
}
