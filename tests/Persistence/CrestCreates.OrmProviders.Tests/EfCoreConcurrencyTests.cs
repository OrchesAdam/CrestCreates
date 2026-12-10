using System;
using System.Linq;
using System.Threading.Tasks;
using CrestCreates.Domain.Entities.Auditing;
using CrestCreates.Domain.Exceptions;
using CrestCreates.Domain.Shared.Entities.Auditing;
using CrestCreates.Data.EFCore.DbContexts;
using CrestCreates.Data.EFCore.Extensions;
using CrestCreates.Data.EFCore.Repositories;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CrestCreates.OrmProviders.Tests;

public class EfCoreConcurrencyTests : IDisposable
{
    private readonly TestConcurrencyDbContext _dbContext;
    private readonly EfCoreRepository<TestConcurrentEntity, Guid> _repository;

    public EfCoreConcurrencyTests()
    {
        var options = new DbContextOptionsBuilder<TestConcurrencyDbContext>()
            .UseInMemoryDatabase($"conc-{Guid.NewGuid():N}")
            .Options;
        _dbContext = new TestConcurrencyDbContext(options);
        _repository = new EfCoreRepository<TestConcurrentEntity, Guid>(new EfCoreDbContextAdapter(_dbContext));
    }

    public void Dispose() => _dbContext.Dispose();

    [Fact]
    public async Task UpdateAsync_WithCorrectStamp_ShouldSucceed()
    {
        var entity = new TestConcurrentEntity(Guid.NewGuid()) { Name = "Original" };
        _dbContext.TestEntities.Add(entity);
        await _dbContext.SaveChangesAsync();
        _dbContext.Entry(entity).State = EntityState.Detached;

        var oldStamp = entity.ConcurrencyStamp;
        entity.Name = "Updated";

        var result = await _repository.UpdateAsync(entity);
        Assert.NotNull(result);
        Assert.NotEqual(oldStamp, result.ConcurrencyStamp);
        Assert.Equal("Updated", result.Name);
    }

    [Fact]
    public async Task UpdateAsync_WithStaleStamp_ShouldThrowConcurrencyException()
    {
        var entity = new TestConcurrentEntity(Guid.NewGuid()) { Name = "Original" };
        _dbContext.TestEntities.Add(entity);
        await _dbContext.SaveChangesAsync();
        _dbContext.Entry(entity).State = EntityState.Detached;

        entity.ConcurrencyStamp = Guid.NewGuid().ToString();
        entity.Name = "Updated";

        await Assert.ThrowsAsync<CrestConcurrencyException>(() => _repository.UpdateAsync(entity));
    }

    [Fact]
    public async Task UpdateAsync_AfterFailure_TheSameEntityKeepsFailingAndOnlyARereadRecovers()
    {
        // R5-02: a failed conditional write rotates the in-memory stamp before SaveChanges, so the
        // entity becomes untrusted — retrying it can never win, only a re-read restores a valid snapshot.
        var id = Guid.NewGuid();
        var entity = new TestConcurrentEntity(id) { Name = "Original" };
        _dbContext.TestEntities.Add(entity);
        await _dbContext.SaveChangesAsync();
        _dbContext.Entry(entity).State = EntityState.Detached;

        var rival = await _dbContext.TestEntities.SingleAsync(e => e.Id == id);
        rival.Name = "rival";
        rival.ConcurrencyStamp = "stamp-rival";
        await _dbContext.SaveChangesAsync();
        _dbContext.Entry(rival).State = EntityState.Detached;

        var stampBeforeFailure = entity.ConcurrencyStamp;
        entity.Name = "mine";
        await Assert.ThrowsAsync<CrestConcurrencyException>(() => _repository.UpdateAsync(entity));
        Assert.NotEqual(stampBeforeFailure, entity.ConcurrencyStamp);

        await Assert.ThrowsAsync<CrestConcurrencyException>(
            () => _repository.UpdateAsync(entity));

        var persistedBeforeReread = await _dbContext.TestEntities.AsNoTracking()
            .SingleAsync(e => e.Id == id);
        Assert.Equal("rival", persistedBeforeReread.Name);
        Assert.Equal("stamp-rival", persistedBeforeReread.ConcurrencyStamp);

        _dbContext.Entry(entity).State = EntityState.Detached;
        var fresh = await _repository.GetAsync(id);
        Assert.NotNull(fresh);
        Assert.Equal("stamp-rival", fresh!.ConcurrencyStamp);

        fresh.Name = "recovered";
        var updated = await _repository.UpdateAsync(fresh);
        Assert.NotEqual("stamp-rival", updated.ConcurrencyStamp);

        var persisted = await _dbContext.TestEntities.AsNoTracking().SingleAsync(e => e.Id == id);
        Assert.Equal("recovered", persisted.Name);
        Assert.Equal(updated.ConcurrencyStamp, persisted.ConcurrencyStamp);
    }

    [Fact]
    public async Task UpdateRangeAsync_WithConcurrentEntity_ShouldThrowNotSupported()
    {
        var entities = new[] {
            new TestConcurrentEntity(Guid.NewGuid()) { Name = "A" },
            new TestConcurrentEntity(Guid.NewGuid()) { Name = "B" }
        };
        await Assert.ThrowsAsync<NotSupportedException>(() => _repository.UpdateRangeAsync(entities));
    }
}

public class TestConcurrentEntity : AuditedEntity<Guid>
{
    public TestConcurrentEntity() { }
    public TestConcurrentEntity(Guid id) { Id = id; }
    public string Name { get; set; } = "";
}

public class TestConcurrencyDbContext : DbContext
{
    public DbSet<TestConcurrentEntity> TestEntities => Set<TestConcurrentEntity>();

    public TestConcurrencyDbContext(DbContextOptions<TestConcurrencyDbContext> options) : base(options) { }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<TestConcurrentEntity>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
        });
        modelBuilder.ConfigureConcurrencyStamp();
    }
}
