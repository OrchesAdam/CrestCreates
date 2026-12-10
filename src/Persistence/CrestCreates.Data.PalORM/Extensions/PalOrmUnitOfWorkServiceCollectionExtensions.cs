using System;
using CrestCreates.Data.Abstractions;
using CrestCreates.Data.PalORM.UnitOfWork;
using CrestCreates.Domain.DomainEvents;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PalORM;

namespace CrestCreates.Data.PalORM.Extensions
{
    /// <summary>
    /// PalORM 工作单元注册扩展：声明具体工作单元与 Provider 强类型绑定的唯一位置。
    /// </summary>
    public static class PalOrmUnitOfWorkServiceCollectionExtensions
    {
        /// <summary>
        /// 默认能力声明：终结/丢弃能力由 <see cref="PalOrmUnitOfWork{TProvider}"/> 兑现；
        /// 显式隔离级别未声明（空 = 未声明任何级别），需要时由调用方按实际 Provider/驱动显式声明。
        /// </summary>
        public static UnitOfWorkProviderCapabilities CreateDefaultCapabilities() => new()
        {
            PromptTerminationOnAbandon = true,
            DiscardUncommittedOnAbandon = true
        };

        /// <summary>
        /// 注册 PalORM 工作单元（scoped）及其工作单元绑定。
        /// </summary>
        /// <typeparam name="TProvider">PalORM 数据库 Provider（如 PostgreSqlProvider）。</typeparam>
        /// <param name="services">服务集合</param>
        /// <param name="optionsFactory">按作用域解析 PalORM 连接选项。</param>
        /// <param name="capabilities">能力声明；null 使用 <see cref="CreateDefaultCapabilities"/>。</param>
        /// <returns>服务集合</returns>
        /// <remarks>
        /// 配合 <see cref="UnitOfWorkServiceCollectionExtensions.AddUnitOfWork"/> 使用。
        /// PalORM 绑定不支持 requiresNew 隔离（会话无 ambient 上下文路由：业务自
        /// <see cref="PalOrmUnitOfWork{TProvider}.Session"/> 读取当前会话），
        /// 显式请求 requiresNew 由内核在开始事务前确定性拒绝。
        /// </remarks>
        public static IServiceCollection AddPalOrmUnitOfWork<TProvider>(
            this IServiceCollection services,
            Func<IServiceProvider, DbOptions> optionsFactory,
            UnitOfWorkProviderCapabilities? capabilities = null)
            where TProvider : IDbProvider
        {
            ArgumentNullException.ThrowIfNull(services);
            ArgumentNullException.ThrowIfNull(optionsFactory);

            services.AddScoped(sp => new PalOrmUnitOfWork<TProvider>(
                optionsFactory(sp),
                sp.GetRequiredService<IDomainEventPublisher>()));
            services.AddUnitOfWorkProvider(
                OrmProvider.PalORM,
                static sp => sp.GetRequiredService<PalOrmUnitOfWork<TProvider>>(),
                supportsRequiresNew: false,
                capabilities: capabilities ?? CreateDefaultCapabilities());
            // P5 D5：lease 签发者即工作单元本体的受限视图（与 EF Provider 的注册形态一致）。
            services.TryAddScoped<IUnitOfWorkTransactionLeaseProvider>(
                static sp => sp.GetRequiredService<PalOrmUnitOfWork<TProvider>>());
            // P5 D5：原生事务借用边界（appender/Outbox 组合经 lease + borrower 参与同一受管事务）。
            services.TryAddScoped<IPalOrmTransactionBorrower, PalOrmTransactionBorrower<TProvider>>();
            return services;
        }
    }
}
