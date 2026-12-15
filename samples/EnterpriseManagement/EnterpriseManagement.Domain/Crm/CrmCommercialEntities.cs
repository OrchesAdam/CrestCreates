using CrestCreates.Domain.Entities;
using CrestCreates.Domain.Shared.Attributes;
using EnterpriseManagement.Domain.Shared.Enums;

namespace EnterpriseManagement.Domain.Entities;

/// <summary>CRM 报价：Draft→Submitted→Accepted|Rejected；金额与有效期随单据冻结。</summary>
[Entity]
public sealed class CrmQuote : MustHaveTenantOrganizationEntity<Guid>
{
    public string QuoteNumber { get; private set; } = string.Empty;
    public Guid OpportunityId { get; private set; }
    public decimal Amount { get; private set; }
    public DateTime ValidUntil { get; private set; }
    public CrmQuoteStatus Status { get; private set; } = CrmQuoteStatus.Draft;

    private CrmQuote() { }

    public CrmQuote(
        Guid id,
        string tenantId,
        string quoteNumber,
        Guid opportunityId,
        decimal amount,
        DateTime validUntil,
        Guid? organizationId,
        string? creatorId)
    {
        Id = id;
        TenantId = CrmLead.Require(tenantId, nameof(tenantId), 100);
        QuoteNumber = ValidateNumber(quoteNumber);
        if (opportunityId == Guid.Empty)
            throw new ArgumentException("OpportunityId is required.", nameof(opportunityId));
        OpportunityId = opportunityId;
        if (amount < 0)
            throw new ArgumentException("Amount cannot be negative.", nameof(amount));
        Amount = amount;
        ValidUntil = validUntil.Kind == DateTimeKind.Utc ? validUntil : validUntil.ToUniversalTime();
        OrganizationId = organizationId;
        CreatorId = Guid.TryParse(creatorId, out var parsed) ? parsed : null;
        CreationTime = DateTime.UtcNow;
        Status = CrmQuoteStatus.Draft;
    }

    [EntityMaterializer]
    public static CrmQuote Rehydrate(
        Guid id,
        string tenantId,
        string quoteNumber,
        Guid opportunityId,
        decimal amount,
        DateTime validUntil,
        CrmQuoteStatus status,
        Guid? organizationId,
        string concurrencyStamp,
        DateTime creationTime,
        DateTime? lastModificationTime,
        Guid? creatorId,
        Guid? lastModifierId)
    {
        return new CrmQuote
        {
            Id = id,
            TenantId = tenantId,
            QuoteNumber = quoteNumber,
            OpportunityId = opportunityId,
            Amount = amount,
            ValidUntil = validUntil,
            Status = status,
            OrganizationId = organizationId,
            ConcurrencyStamp = concurrencyStamp,
            CreationTime = creationTime,
            LastModificationTime = lastModificationTime,
            CreatorId = creatorId,
            LastModifierId = lastModifierId
        };
    }

    public void Submit(string? modifierId)
    {
        if (Status != CrmQuoteStatus.Draft)
            throw Invalid($"Quote '{QuoteNumber}' cannot be submitted from status '{Status}'.");
        Status = CrmQuoteStatus.Submitted;
        Touch(modifierId);
    }

    public void Accept(string? modifierId)
    {
        if (Status != CrmQuoteStatus.Submitted)
            throw Invalid($"Quote '{QuoteNumber}' cannot be accepted from status '{Status}'.");
        Status = CrmQuoteStatus.Accepted;
        Touch(modifierId);
    }

    public void Reject(string? modifierId)
    {
        if (Status != CrmQuoteStatus.Submitted)
            throw Invalid($"Quote '{QuoteNumber}' cannot be rejected from status '{Status}'.");
        Status = CrmQuoteStatus.Rejected;
        Touch(modifierId);
    }

    private void Touch(string? modifierId)
    {
        LastModificationTime = DateTime.UtcNow;
        LastModifierId = Guid.TryParse(modifierId, out var parsed) ? parsed : null;
    }

    private static string ValidateNumber(string value)
    {
        var number = CrmLead.Require(value, nameof(value), 64);
        if (number.Any(char.IsWhiteSpace))
            throw new ArgumentException("QuoteNumber cannot contain whitespace.", nameof(value));
        return number;
    }

    private static InvalidOperationException Invalid(string message) => new(message);
}

/// <summary>CRM 合同：由已接受报价生成，Draft→Active（签署生效并赢单）→Terminated。</summary>
[Entity]
public sealed class CrmContract : MustHaveTenantOrganizationEntity<Guid>
{
    public string ContractNumber { get; private set; } = string.Empty;
    public Guid OpportunityId { get; private set; }
    public Guid QuoteId { get; private set; }
    public decimal Amount { get; private set; }
    public DateTime? SignedAt { get; private set; }
    public CrmContractStatus Status { get; private set; } = CrmContractStatus.Draft;

    private CrmContract() { }

    public CrmContract(
        Guid id,
        string tenantId,
        string contractNumber,
        Guid opportunityId,
        Guid quoteId,
        decimal amount,
        Guid? organizationId,
        string? creatorId)
    {
        Id = id;
        TenantId = CrmLead.Require(tenantId, nameof(tenantId), 100);
        ContractNumber = ValidateNumber(contractNumber);
        if (opportunityId == Guid.Empty)
            throw new ArgumentException("OpportunityId is required.", nameof(opportunityId));
        if (quoteId == Guid.Empty)
            throw new ArgumentException("QuoteId is required.", nameof(quoteId));
        OpportunityId = opportunityId;
        QuoteId = quoteId;
        if (amount < 0)
            throw new ArgumentException("Amount cannot be negative.", nameof(amount));
        Amount = amount;
        OrganizationId = organizationId;
        CreatorId = Guid.TryParse(creatorId, out var parsed) ? parsed : null;
        CreationTime = DateTime.UtcNow;
        Status = CrmContractStatus.Draft;
    }

    [EntityMaterializer]
    public static CrmContract Rehydrate(
        Guid id,
        string tenantId,
        string contractNumber,
        Guid opportunityId,
        Guid quoteId,
        decimal amount,
        DateTime? signedAt,
        CrmContractStatus status,
        Guid? organizationId,
        string concurrencyStamp,
        DateTime creationTime,
        DateTime? lastModificationTime,
        Guid? creatorId,
        Guid? lastModifierId)
    {
        return new CrmContract
        {
            Id = id,
            TenantId = tenantId,
            ContractNumber = contractNumber,
            OpportunityId = opportunityId,
            QuoteId = quoteId,
            Amount = amount,
            SignedAt = signedAt,
            Status = status,
            OrganizationId = organizationId,
            ConcurrencyStamp = concurrencyStamp,
            CreationTime = creationTime,
            LastModificationTime = lastModificationTime,
            CreatorId = creatorId,
            LastModifierId = lastModifierId
        };
    }

    public void Activate(string? modifierId)
    {
        if (Status != CrmContractStatus.Draft)
            throw Invalid($"Contract '{ContractNumber}' cannot activate from status '{Status}'.");
        Status = CrmContractStatus.Active;
        SignedAt = DateTime.UtcNow;
        Touch(modifierId);
    }

    public void Terminate(string? modifierId)
    {
        if (Status != CrmContractStatus.Active)
            throw Invalid($"Contract '{ContractNumber}' cannot terminate from status '{Status}'.");
        Status = CrmContractStatus.Terminated;
        Touch(modifierId);
    }

    private void Touch(string? modifierId)
    {
        LastModificationTime = DateTime.UtcNow;
        LastModifierId = Guid.TryParse(modifierId, out var parsed) ? parsed : null;
    }

    private static string ValidateNumber(string value)
    {
        var number = CrmLead.Require(value, nameof(value), 64);
        if (number.Any(char.IsWhiteSpace))
            throw new ArgumentException("ContractNumber cannot contain whitespace.", nameof(value));
        return number;
    }

    private static InvalidOperationException Invalid(string message) => new(message);
}
