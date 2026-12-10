using CrestCreates.DistributedTransaction.CAP.BackgroundServices;
using CrestCreates.DistributedTransaction.CAP.Extensions;
using CrestCreates.DistributedTransaction.CAP.Options;
using CrestCreates.DistributedTransaction.Composition;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace CrestCreates.Sample.AssetManagement.PalOrmHost.Tests;

/// <summary>
/// G5-R1-01 验收：CAP × PalORM 准入基于 CAP 模块显式注册的组合标记（无反射、AOT 友好）。
/// 宿主负控使用与真实 AddCrestCapDistributedTransaction 完全一致的 DI 注册形状
/// （标记 + CapPublishReadinessValidator HostedService）；真实入口的标记注册由 CAP 侧
/// 单测 CapCompositionMarkerTests 锚定；拒绝发生在宿主启动前，不依赖具体服务解析形状。
/// </summary>
[Collection("palorm-host")]
public sealed class PalOrmCapCompositionContractTests
{
    [Fact]
    public async Task Real_CAP_registration_is_rejected_before_host_start()
    {
        await using var factory = new AssetPalOrmHostFactory(composeCap: true);

        Action act = () => factory.CreateClient();
        var exception = act.Should().Throw<Exception>().Which;

        exception.ToString().Should().Contain(
            "PalORM and CAP cannot be composed",
            "the real CAP composition entry must be rejected before the host serves");
        await factory.DropSchemasAsync();
    }

    [Fact]
    public async Task CAP_absent_allows_PalORM_host_start()
    {
        await using var factory = new AssetPalOrmHostFactory();
        await factory.PrepareBusinessSchemaAsync();
        try
        {
            using var client = factory.CreateClient();

            using var response = await client.GetAsync("/api/p5/health");

            response.StatusCode.Should().Be(System.Net.HttpStatusCode.OK,
                "a palorm host without the CAP composition marker must start normally");
        }
        finally
        {
            await factory.DisposeAsync();
            await factory.DropSchemasAsync();
        }
    }

    [Fact]
    public void Rejection_does_not_depend_on_concrete_hosted_service_resolution()
    {
        // 旧守卫 GetService(ConcreteType) 的盲点：AddHostedService<T>() 只以 IHostedService
        // 为 ServiceType 注册，具体类型不可解析——真实 CAP 注册下旧探测会漏检。
        var hostedOnly = new ServiceCollection();
        hostedOnly.AddHostedService<CapPublishReadinessValidator>();
        using var provider = hostedOnly.BuildServiceProvider();
        provider.GetService(typeof(CapPublishReadinessValidator)).Should().BeNull(
            "AddHostedService<T>() registers IHostedService, not the concrete type as a resolvable service");

        // 新守卫：真实 CAP 入口写入显式组合标记，判定与具体服务解析形状无关。
        var capServices = new ServiceCollection();
        capServices.AddCrestCapDistributedTransaction(
            new ConfigurationBuilder().Build(),
            options =>
            {
                options.StorageProvider = CapStorageProvider.PostgreSql;
                options.StorageConnectionString = "Host=127.0.0.1;Port=1;Database=unused";
                options.TransportProvider = CapTransportProvider.RabbitMQ;
                options.TransportConnectionString = "amqp://crest:crest@127.0.0.1:5672";
            });

        var marker = capServices
            .Where(descriptor => descriptor.ServiceType == typeof(DistributedTransactionCompositionMarker))
            .Should().ContainSingle("the CAP entry must register exactly one composition marker")
            .Subject
            .ImplementationInstance
            .Should().BeOfType<DistributedTransactionCompositionMarker>()
            .Subject;
        marker.ProviderName.Should().Be(DistributedTransactionCompositionMarker.CapProvider);
    }
}
