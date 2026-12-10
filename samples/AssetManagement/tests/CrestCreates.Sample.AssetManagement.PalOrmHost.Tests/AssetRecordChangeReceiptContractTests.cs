using CrestCreates.Sample.AssetManagement.Host;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CrestCreates.Sample.AssetManagement.PalOrmHost.Tests;

/// <summary>
/// G5-R1-05 验收：消费效果回执的比较范围与文档声明一致——效果身份 =
/// (message_id, tenant_id, asset_id)；同一身份重复投递为 Duplicate，身份差异为 Conflict，
/// recorded_at 不参与身份（重放不因时间戳漂移改变判定）。
/// </summary>
[Collection("palorm-host")]
public sealed class AssetRecordChangeReceiptContractTests
{
    private const string TenantA = "tenant-a";

    [Fact]
    public async Task Receipt_duplicate_and_conflict_follow_the_documented_effect_identity()
    {
        await using var factory = new AssetPalOrmHostFactory();
        await factory.PrepareBusinessSchemaAsync();
        try
        {
            using var scope = factory.Services.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<AssetRecordChangeEffectStore>();
            var messageId = $"asset.record-changed:{Guid.NewGuid():N}";
            var assetId = Guid.NewGuid();
            var firstSeenAt = DateTimeOffset.UtcNow;

            (await store.RecordAsync(messageId, TenantA, assetId, firstSeenAt))
                .Should().Be(AssetRecordChangeEffectResult.Inserted);

            (await store.RecordAsync(messageId, TenantA, assetId, firstSeenAt.AddMinutes(5)))
                .Should().Be(AssetRecordChangeEffectResult.Duplicate,
                    "redelivery of the same effect identity (message, tenant, asset) is a duplicate; the timestamp is not identity");

            (await store.RecordAsync(messageId, "tenant-b", assetId, firstSeenAt))
                .Should().Be(AssetRecordChangeEffectResult.Conflict,
                    "a different tenant under the same message id is a conflicting effect identity");

            (await store.RecordAsync(messageId, TenantA, Guid.NewGuid(), firstSeenAt))
                .Should().Be(AssetRecordChangeEffectResult.Conflict,
                    "a different asset under the same message id is a conflicting effect identity");
        }
        finally
        {
            await factory.DisposeAsync();
            await factory.DropSchemasAsync();
        }
    }
}
