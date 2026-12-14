namespace EnterpriseManagement.Application.Contracts.DTOs;

public sealed class CreateCrmLeadRequest
{
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
    public string ContactName { get; set; } = string.Empty;
    public string? ContactPhone { get; set; }
    public string? OwnerUserId { get; set; }
}

/// <summary>线索转化：客户必须是宿主目录中的既有客户。</summary>
public sealed class ConvertCrmLeadRequest
{
    public Guid CustomerId { get; set; }
    public decimal EstimatedAmount { get; set; }
}

public sealed class CreateCrmQuoteRequest
{
    public string QuoteNumber { get; set; } = string.Empty;
    public Guid OpportunityId { get; set; }
    public decimal Amount { get; set; }
    public DateTime ValidUntil { get; set; }
}

/// <summary>合同由已接受报价生成：金额与商机从报价继承。</summary>
public sealed class CreateCrmContractRequest
{
    public string ContractNumber { get; set; } = string.Empty;
    public Guid QuoteId { get; set; }
}

/// <summary>客户 360 读模型：客户档案（EF 宿主目录）+ CRM 机会/报价/合同（PalORM）。</summary>
public sealed class CrmCustomer360Dto
{
    public Guid CustomerId { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? ContactName { get; set; }
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public decimal CreditLimit { get; set; }
    public string? OwnerUserId { get; set; }
    public List<CrmOpportunityDto> Opportunities { get; set; } = [];
    public List<CrmQuoteDto> Quotes { get; set; } = [];
    public List<CrmContractDto> Contracts { get; set; } = [];
}
