using System;
using PalORM;

namespace CrestCreates.OrmProviders.Tests.PalOrm;

/// <summary>
/// P3 有界查询面单测实体：只经 <c>[Table]/[Key]/[Column]</c> 声明列映射，
/// 由 crest.3 的 SourceGen 编译期注册（与生产实体同一注册主链）。
/// </summary>
[Table("pal_query_probe")]
public class PalQueryProbe
{
    [Key(AutoIncrement = false)]
    [Column("id")]
    public Guid Id { get; set; }

    [Column("name")]
    public string Name { get; set; } = string.Empty;

    [Column("score")]
    public int Score { get; set; }

    [Column("owner_id")]
    public Guid? OwnerId { get; set; }

    [Column("is_active")]
    public bool IsActive { get; set; }

    [Column("creation_time")]
    public DateTime CreationTime { get; set; }
}
