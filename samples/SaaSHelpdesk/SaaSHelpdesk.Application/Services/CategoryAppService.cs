using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrestCreates.Aop.Interceptors;
using CrestCreates.Application.Services;
using CrestCreates.Authorization;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Domain.Repositories;
using CrestCreates.Domain.Shared.Attributes;
using CrestCreates.Domain.Shared.DataFilter;
using SaaSHelpdesk.Application.Contracts.DTOs;
using SaaSHelpdesk.Application.Contracts.Interfaces;
using SaaSHelpdesk.Domain.Entities;
using SaaSHelpdesk.Domain.Shared.Permissions;

namespace SaaSHelpdesk.Application.Services;

[CrestService]
[CapabilityCompatibilityProjection(
    ContractType = typeof(ICategoryAppService),
    RegistrationMode = HttpProjectionRegistrationMode.ExplicitHost,
    RoutePrefix = "api/category",
    CapabilityIdPrefix = "compat.appservice.category")]
public class CategoryAppService : CrestAppServiceBase<Category, Guid, CategoryDto, CreateCategoryDto, UpdateCategoryDto>, ICategoryAppService
{
    public CategoryAppService(
        ICrestRepositoryBase<Category, Guid> repository,
        IServiceProvider serviceProvider,
        ICurrentUser currentUser,
        IDataPermissionFilter dataPermissionFilter,
        IPermissionChecker permissionChecker)
        : base(repository, serviceProvider, currentUser, dataPermissionFilter, permissionChecker)
    {
    }

    [UnitOfWorkMo]
    public override async Task<CategoryDto> CreateAsync(CreateCategoryDto input, CancellationToken cancellationToken = default)
    {
        await CheckPermissionAsync(CreatePermissionName, cancellationToken);
        await ValidateAncestryAsync(input.ParentId, movedCategoryId: null, cancellationToken);
        return await base.CreateAsync(input, cancellationToken);
    }

    protected override Category MapToEntity(CreateCategoryDto dto)
    {
        var category = new Category(Guid.NewGuid(), dto.Name, dto.SortOrder, dto.ParentId);
        category.SetDescription(dto.Description);
        return category;
    }

    protected override CategoryDto MapToDto(Category entity)
    {
        return new CategoryDto
        {
            Id = entity.Id,
            Name = entity.Name,
            Description = entity.Description,
            ParentId = entity.ParentId,
            SortOrder = entity.SortOrder,
            IsActive = entity.IsActive,
        };
    }

    protected override void MapToEntity(UpdateCategoryDto dto, Category entity)
    {
        entity.SetName(dto.Name);
        entity.SetDescription(dto.Description);
        entity.Reorder(dto.SortOrder);
    }

    public async Task<List<CategoryDto>> GetTreeAsync(CancellationToken cancellationToken = default)
    {
        await CheckPermissionAsync(HelpdeskPermissions.Categories.Search, cancellationToken);
        var categories = await Repository.GetListAsync(cancellationToken);
        var dict = categories.ToDictionary(c => c.Id);
        var roots = categories.Where(c => c.ParentId == null).OrderBy(c => c.SortOrder).ToList();
        return roots.Select(r => BuildTree(r, dict)).ToList();
    }

    public async Task<List<CategoryDto>> GetRootsAsync(CancellationToken cancellationToken = default)
    {
        await CheckPermissionAsync(HelpdeskPermissions.Categories.Search, cancellationToken);
        var categories = await Repository.GetListAsync(cancellationToken);
        return categories.Where(c => c.ParentId == null).OrderBy(c => c.SortOrder).Select(MapToDto).ToList();
    }

    public async Task<List<CategoryDto>> GetChildrenAsync(Guid parentId, CancellationToken cancellationToken = default)
    {
        await CheckPermissionAsync(HelpdeskPermissions.Categories.Search, cancellationToken);
        var categories = await Repository.GetListAsync(cancellationToken);
        return categories.Where(c => c.ParentId == parentId).OrderBy(c => c.SortOrder).Select(MapToDto).ToList();
    }

    [UnitOfWorkMo]
    public async Task<CategoryDto> MoveAsync(Guid id, Guid? newParentId, CancellationToken cancellationToken = default)
    {
        await CheckPermissionAsync(HelpdeskPermissions.Categories.Update, cancellationToken);
        var category = await Repository.GetAsync(id, cancellationToken);
        if (category == null)
            throw new KeyNotFoundException($"Category {id} not found");

        await ValidateAncestryAsync(newParentId, id, cancellationToken);

        category.MoveTo(newParentId);
        await Repository.UpdateAsync(category, cancellationToken);
        return MapToDto(category);
    }

    [UnitOfWorkMo]
    public async Task ReorderAsync(Guid id, int sortOrder, CancellationToken cancellationToken = default)
    {
        await CheckPermissionAsync(HelpdeskPermissions.Categories.Update, cancellationToken);
        var category = await Repository.GetAsync(id, cancellationToken);
        if (category == null)
            throw new KeyNotFoundException($"Category {id} not found");
        category.Reorder(sortOrder);
        await Repository.UpdateAsync(category, cancellationToken);
    }

    private async Task ValidateAncestryAsync(Guid? parentId, Guid? movedCategoryId, CancellationToken cancellationToken)
    {
        if (!parentId.HasValue)
            return;

        var allCategories = await Repository.GetListAsync(cancellationToken);
        var currentId = parentId;
        var visited = new HashSet<Guid>();
        while (currentId.HasValue && currentId.Value != Guid.Empty)
        {
            if (currentId == movedCategoryId || !visited.Add(currentId.Value))
                throw new InvalidOperationException("Cannot move a category to one of its descendants (circular reference).");
            var ancestor = allCategories.FirstOrDefault(category => category.Id == currentId.Value);
            if (ancestor == null)
                throw new KeyNotFoundException($"Category {currentId.Value} not found");
            currentId = ancestor.ParentId;
        }
    }

    private CategoryDto BuildTree(Category node, Dictionary<Guid, Category> allCategories)
    {
        var dto = MapToDto(node);

        var childEntities = allCategories.Values
            .Where(c => c.ParentId == node.Id)
            .OrderBy(c => c.SortOrder)
            .ToList();

        // Recursively build child DTOs and assign to the partial Children property
        dto.Children = childEntities.Select(child => BuildTree(child, allCategories)).ToList();

        return dto;
    }
}
