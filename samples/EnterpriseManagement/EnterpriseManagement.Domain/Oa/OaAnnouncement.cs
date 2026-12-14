using CrestCreates.Domain.Entities;
using CrestCreates.Domain.Shared.Attributes;
using EnterpriseManagement.Domain.Shared.Enums;

namespace EnterpriseManagement.Domain.Entities;

/// <summary>
/// OA 公告：Draft→Published→Withdrawn；仅草稿可编辑，发布后只能撤回，撤回后不可重新发布。
/// PalORM 外部映射在 EnterpriseManagement.Persistence.PalORM。
/// </summary>
[Entity]
public sealed class OaAnnouncement : MustHaveTenantOrganizationEntity<Guid>
{
    public string Title { get; private set; } = string.Empty;
    public string Content { get; private set; } = string.Empty;
    public string? PublisherId { get; private set; }
    public DateTime? PublishedAt { get; private set; }
    public OaAnnouncementStatus Status { get; private set; } = OaAnnouncementStatus.Draft;

    private OaAnnouncement() { }

    public OaAnnouncement(
        Guid id,
        string tenantId,
        string title,
        string content,
        Guid? organizationId,
        string? creatorId)
    {
        Id = id;
        TenantId = CrmLead.Require(tenantId, nameof(tenantId), 100);
        Title = ValidateTitle(title);
        Content = ValidateContent(content);
        OrganizationId = organizationId;
        CreatorId = Guid.TryParse(creatorId, out var parsed) ? parsed : null;
        CreationTime = DateTime.UtcNow;
        Status = OaAnnouncementStatus.Draft;
    }

    [EntityMaterializer]
    public static OaAnnouncement Rehydrate(
        Guid id,
        string tenantId,
        string title,
        string content,
        string? publisherId,
        DateTime? publishedAt,
        OaAnnouncementStatus status,
        Guid? organizationId,
        string concurrencyStamp,
        DateTime creationTime,
        DateTime? lastModificationTime,
        Guid? creatorId,
        Guid? lastModifierId)
    {
        return new OaAnnouncement
        {
            Id = id,
            TenantId = tenantId,
            Title = title,
            Content = content,
            PublisherId = publisherId,
            PublishedAt = publishedAt,
            Status = status,
            OrganizationId = organizationId,
            ConcurrencyStamp = concurrencyStamp,
            CreationTime = creationTime,
            LastModificationTime = lastModificationTime,
            CreatorId = creatorId,
            LastModifierId = lastModifierId
        };
    }

    public void Update(string title, string content, string? modifierId)
    {
        if (Status != OaAnnouncementStatus.Draft)
            throw Invalid($"Announcement '{Title}' cannot be edited from status '{Status}'.");
        Title = ValidateTitle(title);
        Content = ValidateContent(content);
        Touch(modifierId);
    }

    public void Publish(string? publisherId, string? modifierId)
    {
        if (Status != OaAnnouncementStatus.Draft)
            throw Invalid($"Announcement '{Title}' cannot publish from status '{Status}'.");
        Status = OaAnnouncementStatus.Published;
        PublisherId = CrmLead.Trimmed(publisherId, 64);
        PublishedAt = DateTime.UtcNow;
        Touch(modifierId);
    }

    public void Withdraw(string? modifierId)
    {
        if (Status != OaAnnouncementStatus.Published)
            throw Invalid($"Announcement '{Title}' cannot withdraw from status '{Status}'.");
        Status = OaAnnouncementStatus.Withdrawn;
        Touch(modifierId);
    }

    public void EnsureDeletable()
    {
        if (Status == OaAnnouncementStatus.Published)
            throw Invalid($"Announcement '{Title}' is published and must be withdrawn before deletion.");
    }

    private void Touch(string? modifierId)
    {
        LastModificationTime = DateTime.UtcNow;
        LastModifierId = Guid.TryParse(modifierId, out var parsed) ? parsed : null;
    }

    private static string ValidateTitle(string value)
    {
        var title = CrmLead.Require(value, nameof(value), 200);
        return title;
    }

    private static string ValidateContent(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 4000)
            throw new ArgumentException("Content is required and must be at most 4000 characters.", nameof(value));
        return value;
    }

    private static InvalidOperationException Invalid(string message) => new(message);
}
