using System;

namespace CrestCreates.Domain.Shared.Entities
{
    /// <summary>
    /// 显式主键注入契约：持久化层在插入前为空 Guid 主键铸值（与 EF Core 客户端
    /// Guid 值生成同构）。与 <see cref="IEntity{TId}"/> 的 get-only Id 分离，
    /// 保持实体对外主键只读；未实现该接口的实体维持「调用方显式赋 Id」语义。
    /// </summary>
    public interface IEntityIdSetter<TId> where TId : IEquatable<TId>
    {
        void SetId(TId id);
    }
}
