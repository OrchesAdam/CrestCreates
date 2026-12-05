using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Data.Abstractions;
using CrestCreates.Data.PalORM.Extensions;
using CrestCreates.Data.PalORM.Repositories;
using CrestCreates.Data.PalORM.UnitOfWork;
using CrestCreates.Domain.DataFilter;
using CrestCreates.Domain.DomainEvents;
using CrestCreates.Domain.Shared.Enums;
using CrestCreates.Domain.UnitOfWork;
using CrestCreates.MultiTenancy.Abstract;
using CrestCreates.TestServices;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using PalORM;
using PalORM.PostgreSql;
using Xunit;

namespace CrestCreates.IntegrationTests.PalOrm;

/// <summary>
/// P3 S8 仓储契约测试基座：专属 PostgreSQL 实例（CREST_PALORM_TEST_PG_CONNECTION，cc-197-pg），
/// 每测试独立 schema（palrepo_{guid}）+ 结束 DROP CASCADE；UoW 装配沿用 P2 脚手架。
/// 原始 SQL 断言一律直连实例并带 schema 限定名，绕过仓储以观测真实持久化状态。
/// </summary>
public abstract class PalOrmRepositoryTestBase : IAsyncLifetime
{
    protected readonly string Postgres = ExternalTestServices.RequiredConnectionString(
        "CREST_PALORM_TEST_PG_CONNECTION", "PostgreSQL 16");

    protected readonly string SchemaName = $"palrepo_{Guid.NewGuid():N}";
    protected ServiceProvider Provider = null!;
    protected RecordingDomainEventPublisher PublishedEvents = new();
    protected DataFilterState DataFilter = new();
    protected FixedCurrentTenant Tenant = new();
    protected FixedCurrentUser User = FixedCurrentUser.Anonymous();

    protected string ConnectionString =>
        $"{Postgres};Search Path={SchemaName};Application Name=crest-palorm-repo-contract;Pooling=false";

    public virtual async Task InitializeAsync()
    {
        await using (var connection = new NpgsqlConnection(Postgres))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = PalOrmProbeSchema.CreateSql(SchemaName);
            await command.ExecuteNonQueryAsync();
        }

        var services = new ServiceCollection();
        services.AddSingleton<IDomainEventPublisher>(PublishedEvents);
        services.AddUnitOfWork();
        services.AddPalOrmUnitOfWork<PostgreSqlProvider>(_ => new DbOptions
        {
            ConnectionString = ConnectionString,
            ConnectionTimeout = TimeSpan.FromSeconds(5),
            CommandTimeout = TimeSpan.FromSeconds(5),
            MaxRetries = 0,
            CircuitBreakerThreshold = 0
        });

        Provider = services.BuildServiceProvider();
    }

    public virtual async Task DisposeAsync()
    {
        await Provider.DisposeAsync();
        await using var connection = new NpgsqlConnection(Postgres);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"DROP SCHEMA IF EXISTS \"{SchemaName}\" CASCADE";
        await command.ExecuteNonQueryAsync();
    }

    protected static PalOrmUnitOfWork<PostgreSqlProvider> ResolveUnitOfWork(IServiceScope scope)
        => scope.ServiceProvider.GetRequiredService<PalOrmUnitOfWork<PostgreSqlProvider>>();

    protected PalOrmRepository<PalOrmProbeDoc, Guid, PostgreSqlProvider> NewDocRepository(
        PalOrmUnitOfWork<PostgreSqlProvider> unitOfWork)
        => new(unitOfWork, Tenant, User, currentUserProvider: null, DataFilter);

    protected PalOrmRepository<PalOrmProbeNote, Guid, PostgreSqlProvider> NewNoteRepository(
        PalOrmUnitOfWork<PostgreSqlProvider> unitOfWork)
        => new(unitOfWork, Tenant, User, currentUserProvider: null, DataFilter);

    protected PalOrmRepository<PalOrmProbeTracked, Guid, PostgreSqlProvider> NewTrackedRepository(
        PalOrmUnitOfWork<PostgreSqlProvider> unitOfWork)
        => new(unitOfWork, Tenant, User, currentUserProvider: null, DataFilter);

    protected PalOrmRepository<PalOrmProbeSoftNote, Guid, PostgreSqlProvider> NewSoftNoteRepository(
        PalOrmUnitOfWork<PostgreSqlProvider> unitOfWork)
        => new(unitOfWork, Tenant, User, currentUserProvider: null, DataFilter);

    /// <summary>
    /// 创建 DI scope 与 UoW scope（不启动）。调用方必须在测试方法体内调用
    /// <see cref="IUnitOfWorkScope.StartAsync"/>——AsyncLocal 执行帧在子 async 方法内不回流，
    /// 启动/完成/释放必须处于同一调用帧（B3 帧化已知约束）。
    /// </summary>
    protected Task<UnitOfWorkTestScope> BeginWorkScopeAsync()
    {
        var scope = Provider.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
        var unitOfWorkScope = manager.BeginScope();
        return Task.FromResult(new UnitOfWorkTestScope(scope, unitOfWorkScope));
    }

    protected sealed class UnitOfWorkTestScope : IAsyncDisposable
    {
        public UnitOfWorkTestScope(IServiceScope scope, IUnitOfWorkScope unitOfWorkScope)
        {
            Scope = scope;
            UnitOfWorkScope = unitOfWorkScope;
        }

        public IServiceScope Scope { get; }

        public IUnitOfWorkScope UnitOfWorkScope { get; }

        public async ValueTask DisposeAsync()
        {
            await UnitOfWorkScope.DisposeAsync();
            Scope.Dispose();
        }
    }

    #region 原始 SQL 观测与播种（schema 限定，绕过仓储）

    protected void ExecuteRaw(string sql, params (string Name, object? Value)[] parameters)
    {
        using var connection = new NpgsqlConnection(Postgres);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        command.ExecuteNonQuery();
    }

    protected object? ScalarRaw(string sql, params (string Name, object? Value)[] parameters)
    {
        using var connection = new NpgsqlConnection(Postgres);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command.ExecuteScalar();
    }

    protected void SeedDoc(
        Guid id,
        string tenantId = "tenant-a",
        string name = "doc",
        Guid? creatorId = null,
        Guid? organizationId = null,
        bool isDeleted = false,
        string stamp = "stamp-0",
        DateTime? creationTime = null,
        DateTime? lastModificationTime = null,
        Guid? lastModifierId = null,
        DateTime? deletionTime = null,
        Guid? deleterId = null)
    {
        ExecuteRaw(
            $"""
            INSERT INTO "{SchemaName}".palorm_probe_doc
                (id, tenant_id, name, is_deleted, concurrency_stamp, creator_id, organization_id,
                 creation_time, last_modification_time, last_modifier_id, deletion_time, deleter_id)
            VALUES
                (@id, @tenant_id, @name, @is_deleted, @stamp, @creator_id, @organization_id,
                 @creation_time, @last_modification_time, @last_modifier_id, @deletion_time, @deleter_id)
            """,
            ("id", id),
            ("tenant_id", tenantId),
            ("name", name),
            ("is_deleted", isDeleted),
            ("stamp", stamp),
            ("creator_id", creatorId),
            ("organization_id", organizationId),
            ("creation_time", creationTime ?? DateTime.UtcNow),
            ("last_modification_time", lastModificationTime),
            ("last_modifier_id", lastModifierId),
            ("deletion_time", deletionTime),
            ("deleter_id", deleterId));
    }

    protected DocRow? ReadDoc(Guid id)
    {
        using var connection = new NpgsqlConnection(Postgres);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            $"""
            SELECT tenant_id, name, is_deleted, deletion_time, deleter_id, concurrency_stamp,
                   creator_id, organization_id, creation_time, last_modification_time, last_modifier_id
            FROM "{SchemaName}".palorm_probe_doc
            WHERE id = @id
            """;
        command.Parameters.AddWithValue("id", id);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
            return null;

        return new DocRow(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetBoolean(2),
            reader.IsDBNull(3) ? null : reader.GetDateTime(3),
            reader.IsDBNull(4) ? null : reader.GetGuid(4),
            reader.GetString(5),
            reader.IsDBNull(6) ? null : reader.GetGuid(6),
            reader.IsDBNull(7) ? null : reader.GetGuid(7),
            reader.GetDateTime(8),
            reader.IsDBNull(9) ? null : reader.GetDateTime(9),
            reader.IsDBNull(10) ? null : reader.GetGuid(10));
    }

    protected bool DocExists(Guid id)
        => Convert.ToInt64(ScalarRaw(
            $"""SELECT COUNT(*) FROM "{SchemaName}".palorm_probe_doc WHERE id = @id""", ("id", id))) == 1;

    protected long CountDocs(string? tenantId = null)
        => tenantId is null
            ? Convert.ToInt64(ScalarRaw($"""SELECT COUNT(*) FROM "{SchemaName}".palorm_probe_doc"""))
            : Convert.ToInt64(ScalarRaw(
                $"""SELECT COUNT(*) FROM "{SchemaName}".palorm_probe_doc WHERE tenant_id = @tenant_id""",
                ("tenant_id", tenantId)));

    protected void SeedNote(Guid id, string title, Guid? creatorId = null, Guid? organizationId = null)
    {
        ExecuteRaw(
            $"""
            INSERT INTO "{SchemaName}".palorm_probe_note (id, title, creator_id, organization_id)
            VALUES (@id, @title, @creator_id, @organization_id)
            """,
            ("id", id),
            ("title", title),
            ("creator_id", creatorId),
            ("organization_id", organizationId));
    }

    protected string? ReadNoteTitle(Guid id)
        => ScalarRaw(
            $"""SELECT title FROM "{SchemaName}".palorm_probe_note WHERE id = @id""", ("id", id)) as string;

    protected bool NoteExists(Guid id)
        => Convert.ToInt64(ScalarRaw(
            $"""SELECT COUNT(*) FROM "{SchemaName}".palorm_probe_note WHERE id = @id""", ("id", id))) == 1;

    protected void SeedSoftNote(Guid id, string title, bool isDeleted = false)
    {
        ExecuteRaw(
            $"""
            INSERT INTO "{SchemaName}".palorm_probe_soft_note (id, title, is_deleted, deletion_time, deleter_id)
            VALUES (@id, @title, @is_deleted, @deletion_time, @deleter_id)
            """,
            ("id", id),
            ("title", title),
            ("is_deleted", isDeleted),
            ("deletion_time", isDeleted ? DateTime.UtcNow : null),
            ("deleter_id", null));
    }

    protected SoftNoteRow? ReadSoftNote(Guid id)
    {
        using var connection = new NpgsqlConnection(Postgres);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            $"""
            SELECT title, is_deleted, deletion_time, deleter_id
            FROM "{SchemaName}".palorm_probe_soft_note
            WHERE id = @id
            """;
        command.Parameters.AddWithValue("id", id);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
            return null;

        return new SoftNoteRow(
            reader.GetString(0),
            reader.GetBoolean(1),
            reader.IsDBNull(2) ? null : reader.GetDateTime(2),
            reader.IsDBNull(3) ? null : reader.GetGuid(3));
    }

    protected long CountSoftNotes()
        => Convert.ToInt64(ScalarRaw($"""SELECT COUNT(*) FROM "{SchemaName}".palorm_probe_soft_note"""));

    #endregion
}

public sealed record SoftNoteRow(string Title, bool IsDeleted, DateTime? DeletionTime, Guid? DeleterId);

public sealed record DocRow(
    string TenantId,
    string Name,
    bool IsDeleted,
    DateTime? DeletionTime,
    Guid? DeleterId,
    string ConcurrencyStamp,
    Guid? CreatorId,
    Guid? OrganizationId,
    DateTime CreationTime,
    DateTime? LastModificationTime,
    Guid? LastModifierId);

/// <summary>记录型域事件发布器：验证「提交后通知」经 UoW CompleteAsync 发布。</summary>
public sealed class RecordingDomainEventPublisher : IDomainEventPublisher
{
    private readonly List<IDomainEvent> _events = new();

    public IReadOnlyList<IDomainEvent> Events
    {
        get
        {
            lock (_events)
                return _events.ToList();
        }
    }

    public Task PublishAsync(IDomainEvent domainEvent, CancellationToken cancellationToken = default)
    {
        lock (_events)
            _events.Add(domainEvent);
        return Task.CompletedTask;
    }

    public Task PublishAsync<TEvent>(TEvent domainEvent, CancellationToken cancellationToken = default)
        where TEvent : IDomainEvent
        => PublishAsync((IDomainEvent)domainEvent!, cancellationToken);
}

public sealed class FixedCurrentTenant : ICurrentTenant
{
    public string? Id { get; set; }

    public ITenantInfo? Tenant => null;

    public Task<IDisposable> ChangeAsync(string tenantId)
    {
        Id = tenantId;
        return Task.FromResult<IDisposable>(NullScope.Instance);
    }

    public IDisposable Change(ITenantInfo? tenant)
    {
        Id = tenant?.Id;
        return NullScope.Instance;
    }

    public void SetTenantId(string tenantId) => Id = tenantId;

    private sealed class NullScope : IDisposable
    {
        public static readonly NullScope Instance = new();

        public void Dispose()
        {
        }
    }
}

public sealed class FixedCurrentUser : ICurrentUser
{
    public string Id { get; init; } = string.Empty;

    public string UserName { get; init; } = string.Empty;

    public bool IsAuthenticated { get; init; }

    public string TenantId { get; init; } = string.Empty;

    public string[] Roles { get; init; } = Array.Empty<string>();

    public Guid? OrganizationId { get; init; }

    public IReadOnlyList<Guid> OrganizationIds { get; init; } = Array.Empty<Guid>();

    public int DataScopeValue { get; init; }

    public bool IsSuperAdmin => false;

    public string FindClaimValue(string claimType) => string.Empty;

    public string[] FindClaimValues(string claimType) => Array.Empty<string>();

    public bool IsInRole(string roleName) => false;

    public bool IsInOrganization(Guid orgId) => OrganizationIds.Contains(orgId);

    public static FixedCurrentUser Anonymous() => new();

    public static FixedCurrentUser TenantMember(Guid id)
        => new()
        {
            Id = id.ToString(),
            UserName = "tenant-member",
            IsAuthenticated = true,
            DataScopeValue = (int)DataScope.Tenant
        };

    public static FixedCurrentUser SelfScoped(Guid id)
        => new()
        {
            Id = id.ToString(),
            UserName = "self-scoped",
            IsAuthenticated = true,
            DataScopeValue = (int)DataScope.Self
        };

    public static FixedCurrentUser OrganizationScoped(Guid id, Guid organizationId)
        => new()
        {
            Id = id.ToString(),
            UserName = "org-scoped",
            IsAuthenticated = true,
            OrganizationId = organizationId,
            DataScopeValue = (int)DataScope.Organization
        };

    public static FixedCurrentUser OrganizationAndSubScoped(Guid id, params Guid[] organizationIds)
        => new()
        {
            Id = id.ToString(),
            UserName = "org-sub-scoped",
            IsAuthenticated = true,
            OrganizationId = organizationIds.FirstOrDefault(),
            OrganizationIds = organizationIds,
            DataScopeValue = (int)DataScope.OrganizationAndSub
        };

    public static FixedCurrentUser AllScoped(Guid id)
        => new()
        {
            Id = id.ToString(),
            UserName = "all-scoped",
            IsAuthenticated = true,
            DataScopeValue = (int)DataScope.All
        };
}
