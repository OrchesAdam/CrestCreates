using System.Text.Json.Serialization;
using EnterpriseManagement.Application.Contracts.Events;

namespace EnterpriseManagement.Application.Contracts.Json;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ErpRequisitionDecisionFact))]
[JsonSerializable(typeof(ErpSalesDecisionFact))]
[JsonSerializable(typeof(OaApprovalDecisionFact))]
[JsonSerializable(typeof(ErpAgentApprovalFact))]
[JsonSerializable(typeof(StockPostedEvent))]
[JsonSerializable(typeof(StockChanged))]
public partial class ErpEventJsonContext : JsonSerializerContext
{
}