using Xunit;

// R4-02 measures process-wide allocations (GC.GetTotalAllocatedBytes), so no other test in this
// assembly may run concurrently and pollute the measurement window.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
