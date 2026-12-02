using System.Linq.Expressions;
using CrestCreates.Domain.Repositories;
using CrestCreates.Domain.Shared.DTOs;
using SaaSHelpdesk.Domain.Entities;

namespace CrestCreates.TicketHttpProjection.AotFixture;

/// <summary>
/// Fixture-local customer persistence leaf. The native Ticket fixture binds exactly one tenant
/// and exercises the HTTP projection, so it materialises exactly one active customer in that
/// tenant for the create scenarios; every other member is unsupported rather than silently
/// permissive.
/// </summary>
public sealed class MemoryCustomerRepository : ICrestRepositoryBase<Customer, Guid>
{
    public static readonly Guid SeedCustomerId = new("b7e23ec2-9a4f-4c01-8d5e-2f6a9c0b1d34");

    private static readonly Customer SeedCustomer = new(
        SeedCustomerId, "Fixture Customer", "fixture.customer@helpdesk.test",
        Guid.Parse(FixtureCurrentTenant.TenantIdValue));

    public IQueryable<Customer> GetQueryable()
        => throw new NotSupportedException("The native customer fixture does not execute queryable composition.");

    public Task<List<Customer>> GetListAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(new List<Customer> { SeedCustomer });

    public Task<List<Customer>> GetListAsync(Expression<Func<Customer, bool>> predicate, CancellationToken cancellationToken = default)
        => throw new NotSupportedException("The native customer fixture does not execute predicate queries.");

    public Task<List<Customer>> GetListAsync(
        Expression<Func<Customer, bool>> predicate,
        Expression<Func<Customer, object>> orderBy,
        bool ascending = true,
        CancellationToken cancellationToken = default)
        => throw new NotSupportedException("The native customer fixture does not execute ordered queries.");

    public Task<Customer?> GetAsync(Guid id, CancellationToken cancellationToken = default)
        => Task.FromResult(id == SeedCustomerId ? SeedCustomer : null);

    public Task<Customer?> GetAsync(Expression<Func<Customer, bool>> predicate, CancellationToken cancellationToken = default)
        => throw new NotSupportedException("The native customer fixture does not execute predicate queries.");

    public Task<Customer> InsertAsync(Customer entity, CancellationToken cancellationToken = default)
        => throw new NotSupportedException("The native customer fixture is read-only.");

    public Task<IEnumerable<Customer>> InsertRangeAsync(IEnumerable<Customer> entities, CancellationToken cancellationToken = default)
        => throw new NotSupportedException("The native customer fixture is read-only.");

    public Task<Customer> UpdateAsync(Customer entity, CancellationToken cancellationToken = default)
        => throw new NotSupportedException("The native customer fixture is read-only.");

    public Task<IEnumerable<Customer>> UpdateRangeAsync(IEnumerable<Customer> entities, CancellationToken cancellationToken = default)
        => throw new NotSupportedException("The native customer fixture is read-only.");

    public Task DeleteAsync(Customer entity, CancellationToken cancellationToken = default)
        => throw new NotSupportedException("The native customer fixture is read-only.");

    public Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
        => throw new NotSupportedException("The native customer fixture is read-only.");

    public Task DeleteAsync(Guid id, string expectedStamp, CancellationToken cancellationToken = default)
        => throw new NotSupportedException("The native customer fixture is read-only.");

    public Task DeleteRangeAsync(IEnumerable<Customer> entities, CancellationToken cancellationToken = default)
        => throw new NotSupportedException("The native customer fixture is read-only.");

    public Task DeleteRangeAsync(Expression<Func<Customer, bool>> predicate, CancellationToken cancellationToken = default)
        => throw new NotSupportedException("The native customer fixture is read-only.");

    public Task<PagedResult<Customer>> GetPagedAsync(int pageIndex, int pageSize, CancellationToken cancellationToken = default)
        => throw new NotSupportedException("The native customer fixture does not execute paged queries.");

    public Task<PagedResult<Customer>> GetPagedAsync(int pageIndex, int pageSize, Expression<Func<Customer, bool>> predicate, CancellationToken cancellationToken = default)
        => throw new NotSupportedException("The native customer fixture does not execute paged queries.");

    public Task<PagedResult<Customer>> GetPagedAsync(int pageIndex, int pageSize, Expression<Func<Customer, bool>> predicate, Expression<Func<Customer, object>> orderBy, bool ascending = true, CancellationToken cancellationToken = default)
        => throw new NotSupportedException("The native customer fixture does not execute paged queries.");

    public Task<PagedResult<Customer>> GetPagedAsync(int pageIndex, int pageSize, Expression<Func<Customer, object>> orderBy, bool ascending = true, CancellationToken cancellationToken = default)
        => throw new NotSupportedException("The native customer fixture does not execute paged queries.");

    public Task<long> GetCountAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(1L);

    public Task<long> GetCountAsync(Expression<Func<Customer, bool>> predicate, CancellationToken cancellationToken = default)
        => throw new NotSupportedException("The native customer fixture does not execute predicate queries.");

    public Task<bool> AnyAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(true);

    public Task<bool> AnyAsync(Expression<Func<Customer, bool>> predicate, CancellationToken cancellationToken = default)
        => throw new NotSupportedException("The native customer fixture does not execute predicate queries.");

    public Task<bool> ExistsAsync(Guid id, CancellationToken cancellationToken = default)
        => Task.FromResult(id == SeedCustomerId);
}