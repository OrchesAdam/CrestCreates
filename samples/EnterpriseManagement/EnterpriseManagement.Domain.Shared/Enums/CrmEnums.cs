using System.Text.Json.Serialization;

namespace EnterpriseManagement.Domain.Shared.Enums;

[JsonConverter(typeof(JsonStringEnumConverter<CrmLeadStatus>))]
public enum CrmLeadStatus { New = 1, Qualified = 2, Converted = 3, Disqualified = 4 }

[JsonConverter(typeof(JsonStringEnumConverter<CrmOpportunityStatus>))]
public enum CrmOpportunityStatus { Open = 1, Won = 2, Lost = 3 }

[JsonConverter(typeof(JsonStringEnumConverter<CrmQuoteStatus>))]
public enum CrmQuoteStatus { Draft = 1, Submitted = 2, Accepted = 3, Rejected = 4 }

[JsonConverter(typeof(JsonStringEnumConverter<CrmContractStatus>))]
public enum CrmContractStatus { Draft = 1, Active = 2, Terminated = 3 }
