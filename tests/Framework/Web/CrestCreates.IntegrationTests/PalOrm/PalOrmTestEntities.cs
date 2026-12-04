using System;
using System.Collections.Generic;
using CrestCreates.Domain.DomainEvents;
using CrestCreates.Domain.Shared.Entities;
using CrestCreates.Domain.Shared.Entities.Auditing;
using PalORM;

namespace CrestCreates.IntegrationTests.PalOrm;

/// <summary>
/// P3 仓储契约探针实体：完整 Crest 写形状（租户 + 软删 + 字符串并发戳 + 创建人归属 + 组织归属 + 审计），
/// 列形状与 EF 映射逐列一致（bool is_deleted / text concurrency_stamp），不使用 PalORM 的
/// [SoftDelete]/[TenantAware]/[ConcurrencyCheck] 注解（其存储模型与 Crest 不兼容，见 P3 计划 D2）。
/// </summary>
[Table("palorm_probe_doc")]
public class PalOrmProbeDoc :
    IEntity<Guid>, IMustHaveTenant, ISoftDelete, IAuditedEntity, IMayHaveOrganization
{
    [Key(AutoIncrement = false)]
    [Column("id")]
    public Guid Id { get; set; }

    [Column("tenant_id")]
    public string TenantId { get; set; } = string.Empty;

    [Column("name")]
    public string Name { get; set; } = string.Empty;

    [Column("is_deleted")]
    public bool IsDeleted { get; set; }

    [Column("deletion_time")]
    public DateTime? DeletionTime { get; set; }

    [Column("deleter_id")]
    public Guid? DeleterId { get; set; }

    [Column("concurrency_stamp")]
    public string ConcurrencyStamp { get; set; } = string.Empty;

    [Column("creator_id")]
    public Guid? CreatorId { get; set; }

    [Column("organization_id")]
    public Guid? OrganizationId { get; set; }

    [Column("creation_time")]
    public DateTime CreationTime { get; set; }

    [Column("last_modification_time")]
    public DateTime? LastModificationTime { get; set; }

    [Column("last_modifier_id")]
    public Guid? LastModifierId { get; set; }
}

/// <summary>
/// 无租户/软删/戳的普通实体：用于范围写（Bulk）与物理删除路径。
/// </summary>
[Table("palorm_probe_note")]
public class PalOrmProbeNote : IEntity<Guid>
{
    [Key(AutoIncrement = false)]
    [Column("id")]
    public Guid Id { get; set; }

    [Column("title")]
    public string Title { get; set; } = string.Empty;

    [Column("creator_id")]
    public Guid? CreatorId { get; set; }

    [Column("organization_id")]
    public Guid? OrganizationId { get; set; }
}

/// <summary>
/// 携带域事件的集合根探针：<see cref="IHasDomainEvents.DomainEvents"/> 采用显式接口实现并标记
/// <c>[NotMapped]</c>——PalORM 源生成器对无公有 setter 的属性会判定实体不可映射；
/// [NotMapped] 使其在映射枚举阶段被跳过，事件存储不进入列面。
/// </summary>
[Table("palorm_probe_tracked")]
public class PalOrmProbeTracked : IEntity<Guid>, IHasDomainEvents
{
    private readonly List<IDomainEvent> _domainEvents = new();

    [NotMapped]
    IReadOnlyCollection<IDomainEvent> IHasDomainEvents.DomainEvents => _domainEvents;

    public void ClearDomainEvents() => _domainEvents.Clear();

    public void AddDomainEvent(IDomainEvent domainEvent) => _domainEvents.Add(domainEvent);

    [Key(AutoIncrement = false)]
    [Column("id")]
    public Guid Id { get; set; }

    [Column("title")]
    public string Title { get; set; } = string.Empty;
}

/// <summary>
/// 软删但无租户/戳的实体：用于范围软删（predicate 条件 UPDATE / entities 形态）正路径，
/// 避免 doc 实体的 tenant/stamp 批护卫（EF 对 tenanted/stamped 实体同样拒绝范围删）。
/// </summary>
[Table("palorm_probe_soft_note")]
public class PalOrmProbeSoftNote : IEntity<Guid>, ISoftDelete
{
    [Key(AutoIncrement = false)]
    [Column("id")]
    public Guid Id { get; set; }

    [Column("title")]
    public string Title { get; set; } = string.Empty;

    [Column("is_deleted")]
    public bool IsDeleted { get; set; }

    [Column("deletion_time")]
    public DateTime? DeletionTime { get; set; }

    [Column("deleter_id")]
    public Guid? DeleterId { get; set; }
}

public sealed record PalOrmProbeEvent(string Description, DateTime OccurredOn) : IDomainEvent;

public static class PalOrmProbeSchema
{
    public static string CreateSql(string schema) =>
        $"""
        CREATE SCHEMA IF NOT EXISTS "{schema}";
        CREATE TABLE IF NOT EXISTS "{schema}".palorm_probe_doc (
            id uuid PRIMARY KEY,
            tenant_id text NOT NULL,
            name text NOT NULL,
            is_deleted boolean NOT NULL,
            deletion_time timestamptz NULL,
            deleter_id uuid NULL,
            concurrency_stamp text NOT NULL,
            creator_id uuid NULL,
            organization_id uuid NULL,
            creation_time timestamptz NOT NULL,
            last_modification_time timestamptz NULL,
            last_modifier_id uuid NULL
        );
        CREATE TABLE IF NOT EXISTS "{schema}".palorm_probe_note (
            id uuid PRIMARY KEY,
            title text NOT NULL,
            creator_id uuid NULL,
            organization_id uuid NULL
        );
        CREATE TABLE IF NOT EXISTS "{schema}".palorm_probe_tracked (
            id uuid PRIMARY KEY,
            title text NOT NULL
        );
        CREATE TABLE IF NOT EXISTS "{schema}".palorm_probe_soft_note (
            id uuid PRIMARY KEY,
            title text NOT NULL,
            is_deleted boolean NOT NULL,
            deletion_time timestamptz NULL,
            deleter_id uuid NULL
        );
        """;
}
