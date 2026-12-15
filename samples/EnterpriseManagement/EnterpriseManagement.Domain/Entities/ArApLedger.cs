using CrestCreates.Domain.Entities.Auditing;
using CrestCreates.Domain.Shared.Attributes;
using EnterpriseManagement.Domain.Shared.Enums;

namespace EnterpriseManagement.Domain.Entities;

[Entity]
public class ArApLedger : AuditedEntity<Guid>
{
    public ArApDirection Direction { get; private set; }
    public string SourceDocType { get; private set; } = string.Empty;
    public Guid SourceDocId { get; private set; }
    public Guid PartyId { get; private set; }
    public decimal Amount { get; private set; }
    public decimal SettledAmount { get; private set; }
    public DateTimeOffset? DueDate { get; private set; }
    public ArApStatus Status { get; private set; } = ArApStatus.Open;
    public Guid TenantId { get; private set; }
    public virtual ICollection<SettlementRecord> Settlements { get; private set; } = new List<SettlementRecord>();

    protected ArApLedger() { }

    public ArApLedger(Guid id, ArApDirection direction, string sourceDocType, Guid sourceDocId,
        Guid partyId, decimal amount, Guid tenantId, DateTimeOffset? dueDate = null)
    {
        Id = id;
        Direction = direction;
        SourceDocType = sourceDocType;
        SourceDocId = sourceDocId;
        PartyId = partyId;
        Amount = decimal.Round(amount, 2, MidpointRounding.AwayFromZero);
        DueDate = dueDate;
        TenantId = tenantId;
        Status = Amount == 0 ? ArApStatus.Settled : ArApStatus.Open;
    }

    public SettlementRecord Settle(decimal amount, Guid operationId)
    {
        if (amount <= 0 || decimal.Round(amount, 2) != amount || amount > Amount - SettledAmount)
            throw new CrestCreates.Domain.Shared.Exceptions.CrestValidationException("Settlement must be positive, use at most two decimals and not exceed the outstanding balance.");
        SettledAmount += amount;
        var settlement = new SettlementRecord(Guid.NewGuid(), Id, amount, DateTimeOffset.UtcNow, TenantId, operationId);
        Settlements.Add(settlement);
        Status = SettledAmount == Amount ? ArApStatus.Settled : ArApStatus.PartiallySettled;
        return settlement;
    }
}
