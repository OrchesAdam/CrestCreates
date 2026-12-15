using CrestCreates.Runtime.Persistence.Abstractions.State;
using EnterpriseManagement.Application.Contracts.Events;
using EnterpriseManagement.Application.Contracts.Json;
using EnterpriseManagement.Domain.Shared.Constants;

namespace EnterpriseManagement.Web.Approval;

public sealed class ErpRuntimeStateContractContributor : IRuntimeStateContractContributor
{
    public void Contribute(IRuntimeStateContractBuilder builder)
    {
        builder.Add(
            ErpContractIds.RequisitionDecisionTypeId,
            ErpEventJsonContext.Default.ErpRequisitionDecisionFact,
            new HashSet<Type> { typeof(ErpRequisitionDecisionFact) });
        builder.Add(ErpContractIds.SalesDecisionTypeId, ErpEventJsonContext.Default.ErpSalesDecisionFact,
            new HashSet<Type> { typeof(ErpSalesDecisionFact) });
        builder.Add(ErpContractIds.OaDecisionTypeId, ErpEventJsonContext.Default.OaApprovalDecisionFact,
            new HashSet<Type> { typeof(OaApprovalDecisionFact) });
        builder.Add(ErpContractIds.AgentDecisionTypeId, ErpEventJsonContext.Default.ErpAgentApprovalFact,
            new HashSet<Type> { typeof(ErpAgentApprovalFact) });
    }
}