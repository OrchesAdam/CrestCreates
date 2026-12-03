using System.Linq;
using CrestCreates.Data.EFCore.Repositories;
using CrestCreates.Data.Abstractions;
using CrestCreates.DbContextProvider.Abstract;
using SaaSHelpdesk.Domain.Entities;

namespace SaaSHelpdesk.EntityFrameworkCore.Repositories;

public sealed class HelpdeskCategoryRepository(
    IDataBaseContext dbContext,
    CrestCreates.MultiTenancy.Abstract.ICurrentTenant currentTenant,
    UnitOfWorkChainNode? chainNode = null)
    : EfCoreRepository<Category, Guid>(dbContext, chainNode, currentTenant)
{
    protected override IQueryable<Category> ApplyDefaultQueryFilters(IQueryable<Category> query) =>
        query.Where(category => !category.IsDeleted);
}
