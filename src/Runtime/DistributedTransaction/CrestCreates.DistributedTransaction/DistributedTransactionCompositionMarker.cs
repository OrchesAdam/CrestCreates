namespace CrestCreates.DistributedTransaction.Composition;

/// <summary>
/// 分布式事务提供程序的显式组合标记：由提供程序在注册期写入服务集合，宿主以已解析服务
/// （编译期类型、无反射、AOT 友好）探测组合在场情况。具体实现类型不参与该契约。
/// </summary>
public sealed class DistributedTransactionCompositionMarker
{
    /// <summary>CAP 提供程序的标记名。</summary>
    public const string CapProvider = "CAP";

    /// <summary>提供程序名（如 <see cref="CapProvider"/>）。</summary>
    public required string ProviderName { get; init; }
}
