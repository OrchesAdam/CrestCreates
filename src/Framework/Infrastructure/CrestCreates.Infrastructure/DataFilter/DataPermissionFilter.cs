using System;
using System.Linq;
using System.Linq.Expressions;
using System.Threading.Tasks;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Domain.DataFilter;
using CrestCreates.Domain.Entities.Auditing;
using CrestCreates.Domain.Shared.DataFilter;
using CrestCreates.Domain.Shared.Entities.Auditing;
using CrestCreates.Domain.Shared.Enums;

namespace CrestCreates.Infrastructure.DataFilter
{
    public class DataPermissionFilter : IDataPermissionFilter
    {
        private readonly ICurrentUser _currentUser;
        private readonly DataFilterState _dataFilterState;

        public DataPermissionFilter(ICurrentUser currentUser, DataFilterState dataFilterState)
        {
            _currentUser = currentUser;
            _dataFilterState = dataFilterState;
        }

        public async Task<IQueryable<TEntity>> ApplyFilterAsync<TEntity>(IQueryable<TEntity> query) where TEntity : class
        {
            if (!_currentUser.IsAuthenticated)
            {
                return DenyAll(query);
            }

            var dataScope = (DataScope)_currentUser.DataScopeValue;
            query = await ApplyTenantFilterAsync<TEntity>(query).ConfigureAwait(false);

            switch (dataScope)
            {
                case DataScope.Self:
                    query = ApplySelfFilter(query);
                    break;
                case DataScope.Organization:
                    query = ApplyOrganizationFilter(query);
                    break;
                case DataScope.OrganizationAndSub:
                    query = ApplyOrganizationAndSubFilter(query);
                    break;
                // No data_scope claim (0) keeps the historical tenant-scoped default.
                case 0:
                case DataScope.Tenant:
                case DataScope.All:
                    break;
                default:
                    query = DenyAll(query);
                    break;
            }

            return query;
        }

        public Task<IQueryable<TEntity>> ApplyTenantFilterAsync<TEntity>(IQueryable<TEntity> query) where TEntity : class
        {
            if (!_currentUser.IsAuthenticated)
            {
                return Task.FromResult(DenyAll(query));
            }

            if (!typeof(IMustHaveTenant).IsAssignableFrom(typeof(TEntity)))
            {
                return Task.FromResult(query);
            }

            if (string.IsNullOrWhiteSpace(_currentUser.TenantId))
            {
                return Task.FromResult(DenyAll(query));
            }

            var parameter = Expression.Parameter(typeof(TEntity), "e");
            var tenantIdProperty = Expression.Property(parameter, nameof(IMustHaveTenant.TenantId));
            var tenantIdValue = Expression.Constant(_currentUser.TenantId);
            var equality = Expression.Equal(tenantIdProperty, tenantIdValue);
            var lambda = Expression.Lambda<Func<TEntity, bool>>(equality, parameter);
            return Task.FromResult(query.Where(lambda));
        }

        public Task<IQueryable<TEntity>> ApplyOrganizationFilterAsync<TEntity>(IQueryable<TEntity> query) where TEntity : class
        {
            if (!_currentUser.IsAuthenticated
                || !_currentUser.OrganizationId.HasValue
                || !typeof(IMayHaveOrganization).IsAssignableFrom(typeof(TEntity)))
            {
                return Task.FromResult(DenyAll(query));
            }

            var parameter = Expression.Parameter(typeof(TEntity), "e");
            var orgIdProperty = Expression.Property(parameter, nameof(IMayHaveOrganization.OrganizationId));
            var orgIdValue = Expression.Constant(_currentUser.OrganizationId, typeof(Guid?));
            var equality = Expression.Equal(orgIdProperty, orgIdValue);
            var lambda = Expression.Lambda<Func<TEntity, bool>>(equality, parameter);
            return Task.FromResult(query.Where(lambda));
        }

        private IQueryable<TEntity> ApplySelfFilter<TEntity>(IQueryable<TEntity> query) where TEntity : class
        {
            if (!typeof(IHasCreator).IsAssignableFrom(typeof(TEntity))
                || !Guid.TryParse(_currentUser.Id, out var userId))
            {
                return DenyAll(query);
            }

            var parameter = Expression.Parameter(typeof(TEntity), "e");
            var creatorIdProperty = Expression.Property(parameter, nameof(IHasCreator.CreatorId));
            var creatorIdValue = Expression.Constant(userId, typeof(Guid?));
            var equality = Expression.Equal(creatorIdProperty, creatorIdValue);
            var lambda = Expression.Lambda<Func<TEntity, bool>>(equality, parameter);
            return query.Where(lambda);
        }

        private IQueryable<TEntity> ApplyOrganizationFilter<TEntity>(IQueryable<TEntity> query) where TEntity : class
        {
            if (!_currentUser.OrganizationId.HasValue
                || !typeof(IMayHaveOrganization).IsAssignableFrom(typeof(TEntity)))
            {
                return DenyAll(query);
            }

            var parameter = Expression.Parameter(typeof(TEntity), "e");
            var orgIdProperty = Expression.Property(parameter, nameof(IMayHaveOrganization.OrganizationId));
            var orgIdValue = Expression.Constant(_currentUser.OrganizationId, typeof(Guid?));
            var equality = Expression.Equal(orgIdProperty, orgIdValue);
            var lambda = Expression.Lambda<Func<TEntity, bool>>(equality, parameter);
            return query.Where(lambda);
        }

        private IQueryable<TEntity> ApplyOrganizationAndSubFilter<TEntity>(IQueryable<TEntity> query) where TEntity : class
        {
            if (_currentUser.OrganizationIds is not { Count: > 0 } orgIds
                || !typeof(IMayHaveOrganization).IsAssignableFrom(typeof(TEntity)))
            {
                return DenyAll(query);
            }

            var parameter = Expression.Parameter(typeof(TEntity), "e");
            var orgIdProperty = Expression.Property(parameter, nameof(IMayHaveOrganization.OrganizationId));
            Expression? combinedExpression = null;

            foreach (var orgId in orgIds)
            {
                var orgIdValue = Expression.Constant(orgId, typeof(Guid?));
                var equality = Expression.Equal(orgIdProperty, orgIdValue);
                combinedExpression = combinedExpression == null
                    ? equality
                    : Expression.OrElse(combinedExpression, equality);
            }

            var lambda = Expression.Lambda<Func<TEntity, bool>>(combinedExpression!, parameter);
            return query.Where(lambda);
        }

        private static IQueryable<TEntity> DenyAll<TEntity>(IQueryable<TEntity> query) where TEntity : class
        {
            var parameter = Expression.Parameter(typeof(TEntity), "e");
            var predicate = Expression.Lambda<Func<TEntity, bool>>(Expression.Constant(false), parameter);
            return query.Where(predicate);
        }
    }
}
