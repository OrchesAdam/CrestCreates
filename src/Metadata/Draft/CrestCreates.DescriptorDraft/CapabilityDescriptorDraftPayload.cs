using CrestCreates.DescriptorDraft.Abstractions;
using CrestCreates.Metadata;
using CrestCreates.Metadata.Abstractions;

namespace CrestCreates.DescriptorDraft;

/// <summary>
/// Carries a proposed Capability descriptor.
/// </summary>
public sealed record CapabilityDescriptorDraftPayload(
    CapabilityDescriptor Descriptor
) : DescriptorDraftPayload
{
    public override DescriptorKind DescriptorKind => DescriptorKind.Capability;
    public override IDescriptor GetDescriptor() => Descriptor;
    public override DescriptorDraftPayload Snapshot() => this with
    {
        Descriptor = DescriptorDraftSnapshotHelper.SnapshotCapability(Descriptor)
    };
}
