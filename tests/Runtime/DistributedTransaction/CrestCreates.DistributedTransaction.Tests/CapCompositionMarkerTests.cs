using System.Linq;
using CrestCreates.DistributedTransaction.CAP.Extensions;
using CrestCreates.DistributedTransaction.CAP.Options;
using CrestCreates.DistributedTransaction.Composition;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CrestCreates.DistributedTransaction.Tests;

/// <summary>
/// G5-R1-01：CAP 唯一正式装配入口必须在注册期写入显式组合标记——宿主（PalORM 准入守卫）
/// 以此判定 CAP 在场，不依赖具体 hosted service 的 DI 注册形状或反射查找。
/// </summary>
public sealed class CapCompositionMarkerTests
{
    [Fact]
    public void The_CAP_entry_registers_the_explicit_composition_marker()
    {
        var services = new ServiceCollection();

        services.AddCrestCapDistributedTransaction(
            new ConfigurationBuilder().Build(),
            options =>
            {
                options.StorageProvider = CapStorageProvider.PostgreSql;
                options.StorageConnectionString = "Host=127.0.0.1;Port=1;Database=unused";
                options.TransportProvider = CapTransportProvider.RabbitMQ;
                options.TransportConnectionString = "amqp://crest:crest@127.0.0.1:5672";
            });

        var marker = Assert.Single(
            services.Where(descriptor => descriptor.ServiceType == typeof(DistributedTransactionCompositionMarker)));
        var instance = Assert.IsType<DistributedTransactionCompositionMarker>(marker.ImplementationInstance);
        Assert.Equal(DistributedTransactionCompositionMarker.CapProvider, instance.ProviderName);
    }
}
