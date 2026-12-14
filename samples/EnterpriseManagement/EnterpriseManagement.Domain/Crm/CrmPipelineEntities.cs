using CrestCreates.Domain.Entities;
using CrestCreates.Domain.Shared.Attributes;
using EnterpriseManagement.Domain.Shared.Enums;

namespace EnterpriseManagement.Domain.Entities;

/// <summary>
/// CRM 线索：New→Qualified→Converted（或 Disqualified）。转化生成商机并把线索置为 Converted。
/// PalORM 外部映射在 EnterpriseManagement.Persistence.PalORM。
/// </summary>
[Entity]
public sealed class CrmLead : MustHaveTenantOrganizationEntity<Guid>
{
    public string Code { get; private set; } = string.Empty;
    public string Name { get; private set; } = string.Empty;
    public string Source { get; private set; } = string.Empty;
    public string ContactName { get; private set; } = string.Empty;
    public string? ContactPhone { get; private set; }
    public string? OwnerUserId { get; private set; }
    public CrmLeadStatus Status { get; private set; } = CrmLeadStatus.New;
    public Guid? OpportunityId { get; private set; }

    private CrmLead() { }

    public CrmLead(
        Guid id,
        string tenantId,
        string code,
        string name,
        string source,
        string contactName,
        string? contactPhone,
        string? ownerUserId,
        Guid? organizationId,
        string? creatorId)
    {
        Id = id;
        TenantId = Require(tenantId, nameof(tenantId), 100);
        Code = ValidateCode(code);
        Name = Require(name, nameof(name), 200);
        Source = Require(source, nameof(source), 64);
        ContactName = Require(contactName, nameof(contactName), 100);
        ContactPhone = Trimmed(contactPhone, 50);
        OwnerUserId = Trimmed(ownerUserId, 64);
        OrganizationId = organizationId;
        CreatorId = Guid.TryParse(creatorId, out var parsed) ? parsed : null;
        CreationTime = DateTime.UtcNow;
        Status = CrmLeadStatus.New;
    }

    [EntityMaterializer]
    public static CrmLead Rehydrate(
        Guid id,
        string tenantId,
        string code,
        string name,
        string source,
        string contactName,
        string? contactPhone,
        string? ownerUserId,
        CrmLeadStatus status,
        Guid? opportunityId,
        Guid? organizationId,
        string concurrencyStamp,
        DateTime creationTime,
        DateTime? lastModificationTime,
        Guid? creatorId,
        Guid? lastModifierId)
    {
        return new CrmLead
        {
            Id = id,
            TenantId = tenantId,
            Code = code,
            Name = name,
            Source = source,
            ContactName = contactName,
            ContactPhone = contactPhone,
            OwnerUserId = ownerUserId,
            Status = status,
            OpportunityId = opportunityId,
            OrganizationId = organizationId,
            ConcurrencyStamp = concurrencyStamp,
            CreationTime = creationTime,
            LastModificationTime = lastModificationTime,
            CreatorId = creatorId,
            LastModifierId = lastModifierId
        };
    }

    public void Qualify(string? modifierId)
    {
        if (Status != CrmLeadStatus.New)
            throw Invalid($"Lead '{Code}' cannot qualify from status '{Status}'.");
        Status = CrmLeadStatus.Qualified;
        Touch(modifierId);
    }

    public void Disqualify(string? modifierId)
    {
        if (Status is not (CrmLeadStatus.New or CrmLeadStatus.Qualified))
            throw Invalid($"Lead '{Code}' cannot be disqualified from status '{Status}'.");
        Status = CrmLeadStatus.Disqualified;
        Touch(modifierId);
    }

    public void MarkConverted(Guid opportunityId, string? modifierId)
    {
        if (Status != CrmLeadStatus.Qualified)
            throw Invalid($"Lead '{Code}' must be Qualified before conversion (current '{Status}').");
        if (opportunityId == Guid.Empty)
            throw new ArgumentException("OpportunityId is required.", nameof(opportunityId));
        Status = CrmLeadStatus.Converted;
        OpportunityId = opportunityId;
        Touch(modifierId);
    }

    private void Touch(string? modifierId)
    {
        LastModificationTime = DateTime.UtcNow;
        LastModifierId = Guid.TryParse(modifierId, out var parsed) ? parsed : null;
    }

    private static string ValidateCode(string value)
    {
        var code = Require(value, nameof(value), 64);
        if (code.Any(char.IsWhiteSpace))
            throw new ArgumentException("Code cannot contain whitespace.", nameof(value));
        return code;
    }

    internal static string Require(string value, string name, int max)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Trim().Length > max)
            throw new ArgumentException($"{name} is required and must be at most {max} characters.", name);
        return value.Trim();
    }

    internal static string? Trimmed(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var trimmed = value.Trim();
        if (trimmed.Length > max)
            throw new ArgumentException($"Value must be at most {max} characters.", nameof(value));
        return trimmed;
    }

    private static InvalidOperationException Invalid(string message) => new(message);
}

/// <summary>CRM 商机：Open→Won（合同生效）或 Lost；挂接 ERP 客户与（可选）来源线索。</summary>
[Entity]
public sealed class CrmOpportunity : MustHaveTenantOrganizationEntity<Guid>
{
    public string Code { get; private set; } = string.Empty;
    public string Name { get; private set; } = string.Empty;
    public Guid CustomerId { get; private set; }
    public Guid? LeadId { get; private set; }
    public decimal EstimatedAmount { get; private set; }
    public string? OwnerUserId { get; private set; }
    public CrmOpportunityStatus Status { get; private set; } = CrmOpportunityStatus.Open;

    private CrmOpportunity() { }

    public CrmOpportunity(
        Guid id,
        string tenantId,
        string code,
        string name,
        Guid customerId,
        Guid? leadId,
        decimal estimatedAmount,
        string? ownerUserId,
        Guid? organizationId,
        string? creatorId)
    {
        Id = id;
        TenantId = CrmLead.Require(tenantId, nameof(tenantId), 100);
        Code = ValidateCode(code);
        Name = CrmLead.Require(name, nameof(name), 200);
        if (customerId == Guid.Empty)
            throw new ArgumentException("CustomerId is required.", nameof(customerId));
        CustomerId = customerId;
        LeadId = leadId;
        if (estimatedAmount < 0)
            throw new ArgumentException("EstimatedAmount cannot be negative.", nameof(estimatedAmount));
        EstimatedAmount = estimatedAmount;
        OwnerUserId = CrmLead.Trimmed(ownerUserId, 64);
        OrganizationId = organizationId;
        CreatorId = Guid.TryParse(creatorId, out var parsed) ? parsed : null;
        CreationTime = DateTime.UtcNow;
        Status = CrmOpportunityStatus.Open;
    }

    [EntityMaterializer]
    public static CrmOpportunity Rehydrate(
        Guid id,
        string tenantId,
        string code,
        string name,
        Guid customerId,
        Guid? leadId,
        decimal estimatedAmount,
        string? ownerUserId,
        CrmOpportunityStatus status,
        Guid? organizationId,
        string concurrencyStamp,
        DateTime creationTime,
        DateTime? lastModificationTime,
        Guid? creatorId,
        Guid? lastModifierId)
    {
        return new CrmOpportunity
        {
            Id = id,
            TenantId = tenantId,
            Code = code,
            Name = name,
            CustomerId = customerId,
            LeadId = leadId,
            EstimatedAmount = estimatedAmount,
            OwnerUserId = ownerUserId,
            Status = status,
            OrganizationId = organizationId,
            ConcurrencyStamp = concurrencyStamp,
            CreationTime = creationTime,
            LastModificationTime = lastModificationTime,
            CreatorId = creatorId,
            LastModifierId = lastModifierId
        };
    }

    public void MarkWon(string? modifierId)
    {
        if (Status != CrmOpportunityStatus.Open)
            throw new InvalidOperationException($"Opportunity '{Code}' cannot be won from status '{Status}'.");
        Status = CrmOpportunityStatus.Won;
        Touch(modifierId);
    }

    public void MarkLost(string? modifierId)
    {
        if (Status != CrmOpportunityStatus.Open)
            throw new InvalidOperationException($"Opportunity '{Code}' cannot be lost from status '{Status}'.");
        Status = CrmOpportunityStatus.Lost;
        Touch(modifierId);
    }

    private void Touch(string? modifierId)
    {
        LastModificationTime = DateTime.UtcNow;
        LastModifierId = Guid.TryParse(modifierId, out var parsed) ? parsed : null;
    }

    private static string ValidateCode(string value)
    {
        var code = CrmLead.Require(value, nameof(value), 64);
        if (code.Any(char.IsWhiteSpace))
            throw new ArgumentException("Code cannot contain whitespace.", nameof(value));
        return code;
    }
}
