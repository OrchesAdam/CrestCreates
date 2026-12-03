using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using CrestCreates.Accountability.Abstractions.Contracts;
using CrestCreates.Accountability.Abstractions.Context;
using CrestCreates.Accountability.Abstractions.Recording;
using CrestCreates.Accountability.Abstractions.Retention;
using CrestCreates.Accountability.Abstractions.Semantics;
using CrestCreates.Accountability.Abstractions.Sinks;
using CrestCreates.Accountability.Abstractions.Json;
using CrestCreates.Accountability.Bootstrap;
using CrestCreates.Accountability.Retention;
using CrestCreates.Agent.Abstractions;
using CrestCreates.Agent.Orchestration;
using CrestCreates.Agent.Tools;
using CrestCreates.DescriptorDraft;
using CrestCreates.DescriptorDraft.Abstractions;
using CrestCreates.Core.Abstractions.Serialization;
using CrestCreates.HumanTask;
using CrestCreates.HumanTask.Abstractions;
using CrestCreates.EventBus.Abstractions;
using CrestCreates.Capability;
using CrestCreates.Metadata.Abstractions.DescriptorCapability;
using CrestCreates.Metadata.Abstractions;
using CrestCreates.Metadata.Abstractions.CanonicalHashing;
using CrestCreates.Metadata.CanonicalHashing;
using CrestCreates.Metadata.Abstractions.Runtime;
using CrestCreates.Metadata.Bootstrap;
using CrestCreates.Metadata.AgentTool;
using CrestCreates.Organization;
using CrestCreates.Organization.Abstractions;
using CrestCreates.Runtime.Persistence;
using CrestCreates.Runtime.Persistence.Abstractions.Keys;
using CrestCreates.Runtime.Persistence.Abstractions.State;
using CrestCreates.Runtime.Delivery;
using CrestCreates.Runtime.Delivery.Abstractions.Stores;
using CrestCreates.Runtime.Delivery.Abstractions.Handlers;
using CrestCreates.Runtime.Delivery.Abstractions.Registration;
using CrestCreates.Agent.Memory;
using CrestCreates.Agent.Memory.Abstractions;
using CrestCreates.Agent.Memory.Abstractions.Accountability;
using CrestCreates.Agent.Memory.Accountability.Bootstrap;
using CrestCreates.Agent.Memory.CanonicalHashing;
using CrestCreates.Runtime.Persistence.PostgreSql;
using CrestCreates.Schema.Abstractions;
using CrestCreates.Workflow;
using CrestCreates.Workflow.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Microsoft.Extensions.Logging;

if (args.Length is not (2 or 3 or 4))
{
    Console.Error.WriteLine("Usage: <connection-string> <schema> [predispatch-scenario] | <connection-string> <schema> retention-negative <wrong-count|hold-filter|receipt-fault> | <connection-string> <schema> orchestration-negative <control>");
    return 2;
}

var options = new PostgreSqlRuntimePersistenceOptions { ConnectionString = args[0], Schema = args[1] };

// Child mode: CrashWorker-style subprocess that performs the durable pre-dispatch
// writes for one crash window, prints the commit sentinel (with AttemptId), then
// waits to be killed while the committed state stays durable in PostgreSQL.
if (args.Length == 3 && args[2].StartsWith("orchestration-crash-", StringComparison.Ordinal))
    return await AgentOrchestrationNativeScenario.RunCrashChildAsync(options, args[2]);

if (args.Length == 3)
    return await RunPreDispatchCrashChildAsync(options, args[2]);

if (args.Length == 4 && args[2] is not ("retention-negative" or "orchestration-negative"))
{
    Console.Error.WriteLine($"Unknown mode '{args[2]}'.");
    return 2;
}

await new PostgreSqlRuntimeMigrationRunner(options).ApplyAsync(new PostgreSqlRuntimeMigrationOptions { ApplyMigrations = true });

if (args.Length == 4 && args[2] == "orchestration-negative")
    return await AgentOrchestrationNativeScenario.RunNegativeControlAsync(options, args[3]);

if (args.Length == 4)
    return await RunAuditRetentionNegativeControlAsync(options, args[3]);

await RunAgentExecutionPersistenceAsync(options);
await AgentOrchestrationNativeScenario.RunAsync(options);
await RunControlPlaneReferenceDataMainlineAsync(options);
await RunVersionedOrganizationCacheAotScenarioAsync(options);

var workflowDescriptor = new WorkflowDescriptor
{
    Id = "approval",
    Name = "Approval",
    Version = 1,
    Steps =
    [
        new WorkflowStep
        {
            Id = "review",
            Name = "Review",
            Target = new HumanTaskTarget
            {
                HumanTask = new VersionedDescriptorRef<HumanTaskDescriptor> { Id = "review", Version = 1 }
            }
        }
    ]
};
var humanTaskDescriptor = new HumanTaskDescriptor
{
    Id = "review",
    Name = "Review",
    Version = 1,
    Interaction = new VersionedDescriptorRef<IInteractionDescriptor>("review-form", 1),
    AssigneeStrategy = AssigneeStrategy.SingleUser,
    Outcomes = [new CompletionOutcome { Condition = CompletionCondition.Approve }]
};
var workflowKey = new RuntimeInstanceKey("aot", "workflow");
var humanTaskKey = new RuntimeInstanceKey("aot", "task");
var mutable = new MutableNestedAotState { Name = "native", Values = ["before", "suspend"] };

await using (var first = BuildProvider(options, workflowDescriptor, humanTaskDescriptor))
{
    using var scope = first.CreateScope();
    var services = scope.ServiceProvider;
    var outbox = services.GetRequiredService<IOutboxDispatchStore>();
    var outboxClaims = await outbox.ClaimAsync(new OutboxClaimRequest
    {
        OwnerId = "aot-outbox-sentinel",
        BatchSize = 1,
        LeaseDuration = TimeSpan.FromMinutes(1),
        SupportedContractIds = new HashSet<string>(StringComparer.Ordinal),
        SupportedRequiredConsumerIds = new HashSet<string>(StringComparer.Ordinal)
    });
    if (outboxClaims.Count != 0 || await outbox.GetProviderUtcNowAsync() == default)
        return 8;
    Console.WriteLine("PHASE9C_POSTGRES_OUTBOX_AOT_OK");
    var states = services.GetRequiredService<IRuntimeStateContractRegistry>();
    var workflowPins = services.GetRequiredService<IRuntimeDescriptorPinResolver<WorkflowDescriptor>>();
    var taskPins = services.GetRequiredService<IRuntimeDescriptorPinResolver<HumanTaskDescriptor>>();
    var workflow = new WorkflowInstance
    {
        Key = workflowKey,
        WorkflowPin = workflowPins.Capture(workflowDescriptor).Pin,
        StartedAt = DateTimeOffset.UnixEpoch,
        AuditOrigin = new AuditOrigin
        {
            CorrelationId = "aot-workflow",
            InitiatingActor = new AuditActor { Kind = "system", Id = "aot" },
            InvocationSource = "aot-fixture"
        },
        Variables = new Dictionary<string, RuntimeStateValue>(StringComparer.Ordinal)
        {
            ["mutable"] = states.Capture(mutable)
        }
    };
    var humanTask = new HumanTaskInstance
    {
        Key = humanTaskKey,
        HumanTaskPin = taskPins.Capture(humanTaskDescriptor).Pin,
        WorkflowKey = workflowKey,
        WorkflowStepId = "review",
        RequiredCompletionConsumerIds = ["crest.workflow.humantask-continuation/v1"],
        Status = HumanTaskInstanceStatus.Assigned,
        Input = states.Capture(new MutableNestedAotState { Name = "input", Values = ["typed"] }),
        CreatedAt = DateTimeOffset.UnixEpoch
    };

    var workflows = services.GetRequiredService<IWorkflowInstanceStore>();
    await workflows.AddAsync(workflow);
    var before = (await workflows.GetAsync(workflowKey))!;
    var suspended = before.Snapshot();
    suspended.Status = WorkflowInstanceStatus.Suspended;
    suspended.WaitingHumanTaskKey = humanTaskKey;

    await services.GetRequiredService<WorkflowSuspensionCommitter>()
        .CommitAsync(before, suspended, humanTask, "aot-suspend", CancellationToken.None);

    var audit = new AuditEnvelope
    {
        AuditId = "aot-audit",
        OccurredAt = DateTimeOffset.UnixEpoch,
        CorrelationId = "aot",
        Actor = new AuditActor { Kind = "system", Id = "aot" },
        Action = new AuditAction { Kind = "runtime", Name = "aot" },
        Target = new AuditTarget { Kind = "workflow", Id = workflowKey.InstanceId },
        Outcome = new AuditOutcome { Status = "succeeded" },
        Integrity = RuntimeHash("aot-audit", "AuditIntegrity")
    };
    if ((await services.GetRequiredService<IAuditSink>().WriteAsync(audit)).Status != AuditSinkWriteStatus.Accepted)
        return 3;
}

await using (var fresh = BuildProvider(options, workflowDescriptor, humanTaskDescriptor))
{
    using var scope = fresh.CreateScope();
    var services = scope.ServiceProvider;
    var workflows = services.GetRequiredService<IWorkflowInstanceStore>();
    var tasks = services.GetRequiredService<IHumanTaskInstanceStore>();
    var receipts = services.GetRequiredService<IWorkflowSuspensionReceiptStore>();
    var states = services.GetRequiredService<IRuntimeStateContractRegistry>();
    var recoveredWorkflow = await workflows.GetAsync(workflowKey);
    var recoveredTask = await tasks.GetAsync(humanTaskKey);
    if (recoveredWorkflow?.Status != WorkflowInstanceStatus.Suspended
        || recoveredWorkflow.WaitingHumanTaskKey != humanTaskKey
        || recoveredTask?.WorkflowKey != workflowKey
        || (await receipts.GetAsync(new RuntimeTenantScope("aot"), "aot-suspend")) is null)
        return 4;
    Console.WriteLine("PHASE9B_POSTGRES_SUSPENSION_OK");

    var restored = states.Restore<MutableNestedAotState>(recoveredWorkflow.Variables["mutable"]);
    if (restored.Name != mutable.Name || !restored.Values.SequenceEqual(mutable.Values, StringComparer.Ordinal))
        return 5;
    Console.WriteLine("PHASE9B_POSTGRES_STATE_OK");

    var resolvedWorkflow = services.GetRequiredService<IRuntimeDescriptorPinResolver<WorkflowDescriptor>>()
        .Resolve(recoveredWorkflow.WorkflowPin);
    var resolvedTask = services.GetRequiredService<IRuntimeDescriptorPinResolver<HumanTaskDescriptor>>()
        .Resolve(recoveredTask.HumanTaskPin);
    if (!ReferenceEquals(resolvedWorkflow.Descriptor, workflowDescriptor)
        || !ReferenceEquals(resolvedTask.Descriptor, humanTaskDescriptor))
        return 6;
    Console.WriteLine("PHASE9B_POSTGRES_PIN_RECOVERY_OK");

    var duplicate = await services.GetRequiredService<IAuditSink>().WriteAsync(new AuditEnvelope
    {
        AuditId = "aot-audit",
        OccurredAt = DateTimeOffset.UnixEpoch,
        CorrelationId = "aot",
        Actor = new AuditActor { Kind = "system", Id = "aot" },
        Action = new AuditAction { Kind = "runtime", Name = "aot" },
        Target = new AuditTarget { Kind = "workflow", Id = workflowKey.InstanceId },
        Outcome = new AuditOutcome { Status = "succeeded" },
        Integrity = RuntimeHash("aot-audit", "AuditIntegrity")
    });
    if (duplicate.Status != AuditSinkWriteStatus.Duplicate)
        return 7;
    Console.WriteLine("PHASE9B_POSTGRES_AUDIT_RETRY_OK");

    // Complete the correlated persisted HumanTask and invoke the production
    // outbox handler against a fresh provider. This is the AOT golden path for
    // generated payload deserialization, required continuation execution,
    // durable acceptance, accountability delivery and terminal ack.
    var runtime = services.GetRequiredService<IHumanTaskRuntime>();
    var completed = await runtime.CompleteAsync(new HumanTaskCompletionRequest
    {
        HumanTaskKey = humanTaskKey,
        Outcome = "Approve",
        ActorId = "aot"
    });
    var dispatchStore = services.GetRequiredService<IOutboxDispatchStore>();
    var claims = await dispatchStore.ClaimAsync(new OutboxClaimRequest
    {
        OwnerId = "aot-human-task-dispatch",
        BatchSize = 1,
        LeaseDuration = TimeSpan.FromMinutes(1),
        SupportedContractIds = new HashSet<string>([HumanTaskDeliveryConstants.CompletedContractId], StringComparer.Ordinal),
        SupportedRequiredConsumerIds = new HashSet<string>([HumanTaskDeliveryConstants.WorkflowContinuationConsumerId], StringComparer.Ordinal)
    });
    var claim = claims.Single(item => item.Message.Metadata.MessageId == completed.CompletionEventId);
    var registration = services.GetRequiredService<IEnumerable<OutboxDeliveryHandlerRegistration>>()
        .Single(item => item.ContractId == HumanTaskDeliveryConstants.CompletedContractId);
    var deliveryOutcome = await registration.Resolve(services).HandleAsync(new OutboxDeliveryContext
    {
        Message = claim.Message,
        Lease = claim.Lease,
        AttemptDeadline = DateTimeOffset.UtcNow.AddMinutes(1),
        Services = services
    });
    var acceptanceStore = services.GetRequiredService<IWorkflowContinuationAcceptanceStore>();
    var acceptance = await acceptanceStore.GetAsync(new RuntimeTenantScope("aot"), completed.CompletionEventId!);
    var humanTaskAck = await dispatchStore.AckAsync(claim.Message.Metadata.MessageId, claim.Lease);
    var resumeReplay = acceptance is null
        ? (WorkflowContinuationResumeClaimResult.AcceptanceMissing, (WorkflowContinuationResumeClaim?)null)
        : await acceptanceStore.TryClaimResumeAsync(acceptance, new WorkflowContinuationResumeLease(
            "aot-continuation-replay", claim.Lease.Fence + 1, claim.Lease.ExpiresAt));
    if (deliveryOutcome is not (OutboxDeliveryOutcome.Accepted or OutboxDeliveryOutcome.Duplicate)
        || acceptance is null
        || acceptance.RunOperationId != completed.CompletionEventId
        || resumeReplay.Item1 != WorkflowContinuationResumeClaimResult.NoResumeRequired
        || humanTaskAck is not OutboxDeliveryMutationResult.Applied)
    {
        return 9;
    }
    Console.WriteLine("PHASE9C_POSTGRES_HUMANTASK_DISPATCH_AOT_OK");
    Console.WriteLine("CRESTCREATES_WORKFLOW_CONTINUATION_RESUME_NATIVE_OK");
    Console.WriteLine("CRESTCREATES_RUNTIME_OUTBOX_OK");
    Console.WriteLine("CRESTCREATES_HUMANTASK_RELIABLE_DELIVERY_OK");

}

await RunConditionalWorkflowAotScenarioAsync(options);

// The accountability delivery proof deliberately crosses provider lifetimes.
// Provider A commits the sink fact and then disappears before Ack (the response
// loss/crash window). Provider B recovers the expired lease, observes the same
// durable fact as Duplicate, and only then acknowledges the outbox message.
var accountabilityMessageId = string.Empty;
OutboxDeliveryLease accountabilityStaleLease;
await using (var providerA = BuildProvider(options, workflowDescriptor, humanTaskDescriptor))
{
    using var scope = providerA.CreateScope();
    var services = scope.ServiceProvider;
    var dispatchStore = services.GetRequiredService<IOutboxDispatchStore>();
    var claims = await dispatchStore.ClaimAsync(new OutboxClaimRequest
    {
        OwnerId = "aot-accountability-provider-a",
        BatchSize = 32,
        // Keep the crash window short so the recovery claim is deterministic.
        LeaseDuration = TimeSpan.FromMilliseconds(250),
        SupportedContractIds = new HashSet<string>(["crest.accountability.audit-envelope/v1"], StringComparer.Ordinal),
        SupportedRequiredConsumerIds = new HashSet<string>(StringComparer.Ordinal)
    });
    var claim = claims.First();
    var registration = services.GetRequiredService<IEnumerable<OutboxDeliveryHandlerRegistration>>()
        .Single(item => item.ContractId == "crest.accountability.audit-envelope/v1");
    var outcome = await registration.Resolve(services).HandleAsync(new OutboxDeliveryContext
    {
        Message = claim.Message,
        Lease = claim.Lease,
        AttemptDeadline = DateTimeOffset.UtcNow.AddMinutes(1),
        Services = services
    });
    if (outcome != OutboxDeliveryOutcome.Accepted)
        return 10;
    accountabilityMessageId = claim.Message.Metadata.MessageId;
    accountabilityStaleLease = claim.Lease;
    Console.WriteLine("CRESTCREATES_WORKFLOW_ACCOUNTABILITY_ACCEPTED_BEFORE_RESTART_OK");
}

await Task.Delay(TimeSpan.FromMilliseconds(500));

await using (var providerB = BuildProvider(options, workflowDescriptor, humanTaskDescriptor))
{
    using var scope = providerB.CreateScope();
    var services = scope.ServiceProvider;
    var dispatchStore = services.GetRequiredService<IOutboxDispatchStore>();
    var claimRequest = new OutboxClaimRequest
    {
        OwnerId = "aot-accountability-provider-b",
        BatchSize = 32,
        LeaseDuration = TimeSpan.FromMinutes(1),
        SupportedContractIds = new HashSet<string>(["crest.accountability.audit-envelope/v1"], StringComparer.Ordinal),
        SupportedRequiredConsumerIds = new HashSet<string>(StringComparer.Ordinal)
    };
    OutboxDeliveryClaim? claim = null;
    for (var attempt = 0; attempt < 50 && claim is null; attempt++)
    {
        var recovered = await dispatchStore.ClaimAsync(claimRequest);
        claim = recovered.SingleOrDefault(item => item.Message.Metadata.MessageId == accountabilityMessageId);
        if (claim is null) await Task.Delay(TimeSpan.FromMilliseconds(100));
    }
    if (claim is null)
        return 15;
    var registration = services.GetRequiredService<IEnumerable<OutboxDeliveryHandlerRegistration>>()
        .Single(item => item.ContractId == "crest.accountability.audit-envelope/v1");
    var envelope = JsonSerializer.Deserialize(
        claim.Message.Payload,
        AccountabilityJsonSerializerContext.Default.AuditEnvelope)
        ?? throw new InvalidOperationException("Accountability outbox payload could not be restored after provider restart.");
    var sinkReplay = await services.GetRequiredService<IAuditSink>().WriteAsync(envelope);
    if (sinkReplay.Status != AuditSinkWriteStatus.Duplicate)
        return 16;
    Console.WriteLine("CRESTCREATES_POSTGRES_AUDIT_SINK_DUPLICATE_AFTER_RESTART_OK");
    var outcome = await registration.Resolve(services).HandleAsync(new OutboxDeliveryContext
    {
        Message = claim.Message,
        Lease = claim.Lease,
        AttemptDeadline = DateTimeOffset.UtcNow.AddMinutes(1),
        Services = services
    });
    if (outcome != OutboxDeliveryOutcome.Accepted)
        return 11;
    if (await dispatchStore.AckAsync(accountabilityMessageId, claim.Lease) != OutboxDeliveryMutationResult.Applied)
        return 12;
    Console.WriteLine("CRESTCREATES_WORKFLOW_ACCOUNTABILITY_RESTART_DUPLICATE_OK");

    var terminalReplay = await dispatchStore.AckAsync(accountabilityMessageId, claim.Lease);
    if (terminalReplay != OutboxDeliveryMutationResult.AlreadyApplied)
        return 13;
    Console.WriteLine("CRESTCREATES_OUTBOX_TERMINAL_ALREADY_APPLIED_OK");

    var staleReplay = await dispatchStore.AckAsync(accountabilityMessageId, accountabilityStaleLease);
    if (staleReplay != OutboxDeliveryMutationResult.StaleFence)
        return 14;
    Console.WriteLine("CRESTCREATES_OUTBOX_TERMINAL_STALE_FENCE_OK");
    Console.WriteLine("CRESTCREATES_WORKFLOW_ACCOUNTABILITY_DELIVERY_OK");
}

// Phase 9b+ Durable Agent Tool Pre-Dispatch Reconciliation crash scenarios:
// real CrashWorker-style subprocess commit → kill → fresh-process recovery for
// CW04/CW05/CW07/CW08/CW09, converging without any dispatcher call.
await RunPreDispatchCrashScenariosAsync(options);

// Phase 9b+ Durable Agent Memory mainline: sanitized Conversation/Task,
// Context/Block projection, formal curation through the real service, restart
// read, Recall/Source Expansion, and #56 Accountability.
await RunDurableAgentMemoryMainlineAsync(options);

// #132 formal audit retention: real PostgreSQL store + shared typed kernel in
// the native binary (no reflection/scanner fallback).
await RunAuditRetentionNativeScenarioAsync(options);
return 0;


static async Task RunPreDispatchCrashScenariosAsync(PostgreSqlRuntimePersistenceOptions options)
{
    // scenario, sentinel prefix, gate state expected after fresh-provider recovery
    (string Scenario, string Sentinel, AgentToolInvocationPreDispatchState GateState)[] scenarios =
    [
        ("predispatch-cw04-budget-committed", "PREDISPATCH_CW04_BUDGET_COMMITTED", AgentToolInvocationPreDispatchState.Abandoned),
        ("predispatch-cw05-reservation-returned", "PREDISPATCH_CW05_RESERVATION_RETURNED", AgentToolInvocationPreDispatchState.Abandoned),
        ("predispatch-cw07-record-ambiguous", "PREDISPATCH_CW07_RECORD_AMBIGUOUS", AgentToolInvocationPreDispatchState.Abandoned),
        ("predispatch-cw08-checkpoint-committed", "PREDISPATCH_CW08_CHECKPOINT_COMMITTED", AgentToolInvocationPreDispatchState.Released),
        ("predispatch-cw09-receipt-obtained", "PREDISPATCH_CW09_RECEIPT_OBTAINED", AgentToolInvocationPreDispatchState.Released)
    ];

    foreach (var scenario in scenarios)
    {
        // Spawn this same (native) executable as the crash worker for the window.
        var applicationName = "aot-predispatch-" + Guid.NewGuid().ToString("N");
        var connectionBuilder = new NpgsqlConnectionStringBuilder(options.ConnectionString)
        {
            ApplicationName = applicationName
        };
        var processPath = Environment.ProcessPath ?? throw new InvalidOperationException("ProcessPath unavailable");
        var hostPrefix = string.Equals(Path.GetFileName(processPath), "dotnet", StringComparison.OrdinalIgnoreCase)
            ? $"\"{Environment.GetCommandLineArgs()[0]}\" "
            : string.Empty;
        using var child = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = processPath,
                Arguments = $"{hostPrefix}\"{connectionBuilder.ConnectionString}\" {options.Schema} {scenario.Scenario}",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            }
        };
        child.Start();
        string? attemptId = null;
        try
        {
            using var readyTimeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
            var stderrTask = child.StandardError.ReadToEndAsync(readyTimeout.Token);
            while (await child.StandardOutput.ReadLineAsync(readyTimeout.Token) is { } line)
            {
                if (line.StartsWith(scenario.Sentinel, StringComparison.Ordinal))
                {
                    var parts = line.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
                    attemptId = parts.Length == 2 ? parts[1] : null;
                    break;
                }
            }
            if (attemptId is null)
            {
                var stderr = child.HasExited ? await stderrTask : "Crash worker is still running.";
                throw new InvalidOperationException(
                    $"[{scenario.Scenario}] Crash worker produced no sentinel. Stderr: {stderr}");
            }

            child.Kill(entireProcessTree: true);
            await child.WaitForExitAsync();
        }
        finally
        {
            if (!child.HasExited)
            {
                child.Kill(entireProcessTree: true);
                await child.WaitForExitAsync();
            }
        }

        await WaitForBackendExitAsync(options.ConnectionString, applicationName);

        var key = new AgentToolLogicalInvocationKey("tenant", "user", "agent", "exec", scenario.Scenario);
        var identity = new AgentToolPreDispatchIdentity(key, attemptId);

        // Fresh process recovers by identity and converges the crash window.
        await using (var fresh = BuildPreDispatchProvider(options))
        {
            using var scope = fresh.CreateScope();
            var services = scope.ServiceProvider;
            var gate = services.GetRequiredService<IAgentToolInvocationGate>();
            var budget = services.GetRequiredService<IAgentToolBudgetGate>();
            var reconciler = services.GetRequiredService<IAgentToolPreDispatchReconciler>();

            var result1 = await reconciler.ReconcileAsync(
                identity,
                cancellationToken: default,
                context: new AgentToolPreDispatchReconciliationContext
                {
                    OwnershipLost = true,
                    OwnershipEvidence = "process-tree-killed"
                });
            if (result1.Status != AgentToolPreDispatchReconciliationStatus.Released)
                throw new InvalidOperationException(
                    $"[{scenario.Scenario}] First reconcile failed: {result1.Status}");

            var postReconcileBudget = await budget.GetReservationStateAsync(identity);
            if (postReconcileBudget.Status != AgentToolBudgetReadStatus.Released)
                throw new InvalidOperationException(
                    $"[{scenario.Scenario}] Budget not released after reconcile: {postReconcileBudget.Status}");

            var postReconcileGate = await gate.GetPreDispatchStateAsync(identity);
            if (postReconcileGate.State != scenario.GateState)
                throw new InvalidOperationException(
                    $"[{scenario.Scenario}] Gate not {scenario.GateState} after reconcile: {postReconcileGate.State}");

            var result2 = await reconciler.ReconcileAsync(
                identity,
                cancellationToken: default,
                context: new AgentToolPreDispatchReconciliationContext
                {
                    OwnershipLost = true,
                    OwnershipEvidence = "process-tree-killed"
                });
            if (result2.Status != AgentToolPreDispatchReconciliationStatus.AlreadyReleased)
                throw new InvalidOperationException(
                    $"[{scenario.Scenario}] Second reconcile failed: {result2.Status}");
        }

        var crashWindow = scenario.Sentinel["PREDISPATCH_".Length..].Split('_')[0];
        Console.WriteLine($"CRESTCREATES_AGENTTOOL_PREDISPATCH_{crashWindow}_OK");
    }

    Console.WriteLine("CRESTCREATES_DURABLE_AGENT_TOOL_PREDISPATCH_OK");
}

/// <summary>
/// Performs the durable pre-dispatch writes for one crash window, prints the
/// commit sentinel (with the AttemptId the recovering process needs), and then
/// waits so the parent process can kill this subprocess mid-window.
/// </summary>
static async Task<int> RunPreDispatchCrashChildAsync(
    PostgreSqlRuntimePersistenceOptions options,
    string scenario)
{
    var key = new AgentToolLogicalInvocationKey("tenant", "user", "agent", "exec", scenario);
    var fp = "fp-aot";

    var governance = new AgentToolEffectiveGovernance(
        AgentToolSelectionPolicy.ExplicitOnly,
        AgentToolSideEffectKind.ReadOnly,
        CapabilityRiskLevel.Low,
        AgentToolApprovalMode.None,
        new AgentToolBudgetRequirement { Category = "default", CostUnits = 1, MaxCallsPerExecution = 10 },
        AgentToolAuditMode.Required);

    var executionContext = new AgentExecutionContext
    {
        ExecutionId = key.ExecutionId,
        InvocationId = key.InvocationId,
        AgentId = key.AgentId,
        AgentRoles = new HashSet<string> { "role-1" },
        CallOrigin = AgentToolCallOrigin.ExplicitRequest
    };

    await using (var provider = BuildPreDispatchProvider(options))
    {
        using var scope = provider.CreateScope();
        var services = scope.ServiceProvider;
        var gate = services.GetRequiredService<IAgentToolInvocationGate>();
        var budget = services.GetRequiredService<IAgentToolBudgetGate>();
        var auditor = services.GetRequiredService<IAgentToolGovernanceAuditor>();

        var acquired = await gate.AcquireAsync(new AgentToolInvocationAcquireRequest(key, fp));
        if (acquired.Status != AgentToolInvocationAcquireStatus.Acquired || acquired.Lease is null)
            throw new InvalidOperationException($"Acquire failed: {acquired.Status}");
        var lease = acquired.Lease;

        var auditContext = new AgentToolGovernanceAuditContext
        {
            LogicalInvocationKey = key,
            AttemptId = lease.AttemptId,
            InvocationFingerprint = fp,
            ArgumentsHash = "args-aot",
            ArgumentsEvaluated = true,
            CallOrigin = AgentToolCallOrigin.ExplicitRequest,
            AgentRolesHash = "roles-aot",
            ToolContract = new AgentToolContractIdentity("tool-aot", 1, "tool-hash"),
            CapabilityContract = new AgentToolContractIdentity("cap-aot", 1, "cap-hash"),
            Governance = governance
        };

        var budgetContext = new AgentToolGovernanceContext
        {
            LogicalInvocationKey = key,
            AttemptId = lease.AttemptId,
            InvocationFingerprint = fp,
            ArgumentsHash = "args-aot",
            ArgumentsEvaluated = true,
            ExecutionContext = executionContext,
            ToolContract = new AgentToolContractIdentity("tool-aot", 1, "tool-hash"),
            CapabilityContract = new AgentToolContractIdentity("cap-aot", 1, "cap-hash"),
            Governance = governance
        };

        var approval = new AgentToolApprovalResult
        {
            Decision = AgentToolApprovalDecision.NotRequired,
            ClaimState = AgentToolApprovalEvidenceClaimState.NotApplicable,
            EvidenceId = null,
            ApproverReference = "approver-aot",
            ReasonCode = "reason-aot"
        };

        await gate.PreparePreDispatchIntentAsync(lease, new AgentToolInvocationPreparePreDispatchIntentRequest
        {
            Intent = new AgentToolInvocationPreDispatchIntentSnapshot
            {
                FrozenLease = lease,
                InvocationFingerprint = fp,
                Context = auditContext,
                Approval = approval
            }
        });

        var reserveResult = await budget.ReserveAsync(new AgentToolBudgetReserveRequest { Context = budgetContext });
        if (reserveResult.Status != AgentToolBudgetReserveStatus.Reserved || reserveResult.Reservation is null)
            throw new InvalidOperationException($"Budget reserve failed: {reserveResult.Status}");

        // CW04/CW05: Reserve committed (Pending + Reserved budget), response lost
        // before the invoker saw it — the gate never bound the reservation.
        if (scenario is "predispatch-cw04-budget-committed" or "predispatch-cw05-reservation-returned")
        {
            await EmitAndWaitAsync(
                scenario == "predispatch-cw04-budget-committed"
                    ? "PREDISPATCH_CW04_BUDGET_COMMITTED"
                    : "PREDISPATCH_CW05_RESERVATION_RETURNED",
                lease.AttemptId);
            return 0;
        }

        await gate.BindPreDispatchReservationAsync(lease, new AgentToolInvocationBindReservationRequest
        {
            ReservationId = reserveResult.Reservation.ReservationId,
            Reservation = reserveResult.Reservation
        });

        // CW07: reservation bound (Ready), crash before Record — the checkpoint is
        // authoritatively Missing on recovery.
        if (scenario == "predispatch-cw07-record-ambiguous")
        {
            await EmitAndWaitAsync("PREDISPATCH_CW07_RECORD_AMBIGUOUS", lease.AttemptId);
            return 0;
        }

        var record = new AgentToolGovernancePreDispatchRecord
        {
            Context = auditContext,
            Lease = lease,
            Approval = approval,
            BudgetReservation = reserveResult.Reservation
        };
        var writeResult = await auditor.RecordPreDispatchAsync(record);
        if (writeResult.Status != AgentToolGovernancePreDispatchWriteStatus.Accepted || writeResult.Receipt is null)
            throw new InvalidOperationException($"RecordPreDispatch failed: {writeResult.Status}");

        // CW08/CW09: checkpoint committed (Ready + Accepted), receipt obtained but
        // the gate was never bound to Accepted.
        await EmitAndWaitAsync(
            scenario == "predispatch-cw08-checkpoint-committed"
                ? "PREDISPATCH_CW08_CHECKPOINT_COMMITTED"
                : "PREDISPATCH_CW09_RECEIPT_OBTAINED",
            lease.AttemptId);
        return 0;
    }
}

static async Task EmitAndWaitAsync(string sentinel, string attemptId)
{
    Console.WriteLine($"{sentinel} {attemptId}");
    Console.Out.Flush();
    // Simulate the crash window: the parent process reads the sentinel and kills
    // this subprocess tree while the durable state remains committed.
    await Task.Delay(TimeSpan.FromMinutes(5));
}

static async Task WaitForBackendExitAsync(string connectionString, string applicationName)
{
    var deadline = DateTimeOffset.UtcNow.AddSeconds(15);
    while (DateTimeOffset.UtcNow < deadline)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "select count(*) from pg_stat_activity where application_name=@application;", connection);
        command.Parameters.AddWithValue("application", applicationName);
        if ((long)(await command.ExecuteScalarAsync())! == 0)
            return;
        await Task.Delay(TimeSpan.FromMilliseconds(100));
    }

    throw new TimeoutException("The crash worker PostgreSQL backend did not exit.");
}

static ServiceProvider BuildPreDispatchProvider(PostgreSqlRuntimePersistenceOptions options)
{
    var services = new ServiceCollection();
    services.AddAccountability();
    services.AddCrestAgentTools();
    services.AddCrestCreatesPostgreSqlRuntimePersistence(options);
    services.AddRuntimeDelivery();
    var provider = services.BuildServiceProvider();
    return provider;
}

static ServiceProvider BuildProvider(
    PostgreSqlRuntimePersistenceOptions options,
    WorkflowDescriptor workflow,
    params HumanTaskDescriptor[] humanTasks)
{
    var services = new ServiceCollection();
    services.AddLogging();
    services.AddRuntimePersistence();
    services.AddDescriptorStableHash();
    services.AddAccountability();
    services.AddCapabilityRuntime();
    services.AddWorkflowEngine();
    services.AddHumanTaskRuntime();
    services.AddScoped<ILocalEventBus, AotNoopLocalEventBus>();
    services.AddRuntimeDelivery();
    services.AddSingleton<IRuntimeStateContractContributor, AotRuntimeStateContractContributor>();
    services.AddCrestCreatesPostgreSqlRuntimePersistence(options);
    services.AddCrestCreatesPostgreSqlControlPlaneAndReferenceDataPersistence();
    services.AddOrganizationKernel();
    var provider = services.BuildServiceProvider();
    provider.GetRequiredService<IWorkflowRegistry>().Build([new SingleDescriptorProvider<WorkflowDescriptor>(workflow)]);
    provider.GetRequiredService<IHumanTaskRegistry>().Build([new SingleDescriptorProvider<HumanTaskDescriptor>(humanTasks)]);
    return provider;
}

static async Task RunConditionalWorkflowAotScenarioAsync(PostgreSqlRuntimePersistenceOptions options)
{
    var initial = new HumanTaskDescriptor
    {
        Id = "condition-initial",
        Name = "Condition Initial",
        Version = 1,
        Outcomes =
        [
            new CompletionOutcome { Condition = CompletionCondition.Approve },
            new CompletionOutcome { Condition = CompletionCondition.Reject }
        ]
    };
    var final = new HumanTaskDescriptor
    {
        Id = "condition-final",
        Name = "Condition Final",
        Version = 1,
        Outcomes = [new CompletionOutcome { Condition = CompletionCondition.Approve }]
    };
    var workflow = new WorkflowDescriptor
    {
        Id = "condition-routing",
        Name = "Condition Routing",
        Version = 1,
        Steps =
        [
            new WorkflowStep
            {
                Id = "initial",
                Name = "Initial",
                Target = new HumanTaskTarget
                {
                    HumanTask = new VersionedDescriptorRef<HumanTaskDescriptor>(initial.Id, 1)
                }
            },
            new WorkflowStep
            {
                Id = "final",
                Name = "Final",
                Condition = WorkflowConditionTokens.PreviousHumanTaskApproved,
                Target = new HumanTaskTarget
                {
                    HumanTask = new VersionedDescriptorRef<HumanTaskDescriptor>(final.Id, 1)
                }
            }
        ]
    };

    RuntimeInstanceKey rejectedKey;
    HumanTaskInstance rejectedCompletion;
    await using (var first = BuildProvider(options, workflow, initial, final))
    {
        using var scope = first.CreateScope();
        var services = scope.ServiceProvider;
        var engine = services.GetRequiredService<IWorkflowEngine>();
        var humanTasks = services.GetRequiredService<IHumanTaskRuntime>();
        var taskStore = services.GetRequiredService<IHumanTaskInstanceStore>();
        var rejected = await engine.ExecuteAsync(new WorkflowExecutionRequest
        {
            WorkflowId = workflow.Id,
            TenantId = "aot-condition-reject"
        });
        rejectedKey = rejected.Key;
        var rejectedInitial = (await taskStore.GetPendingByWorkflowAsync(rejected.Key)).Single();
        rejectedCompletion = await humanTasks.CompleteAsync(new HumanTaskCompletionRequest
        {
            HumanTaskKey = rejectedInitial.Key,
            Outcome = CompletionCondition.Reject.ToString(),
            ActorId = "aot"
        });
    }
    await using (var recovered = BuildProvider(options, workflow, initial, final))
    {
        using var scope = recovered.CreateScope();
        var services = scope.ServiceProvider;
        await DispatchConditionalCompletionAsync(services, rejectedCompletion);
        var rejectedFinal = await services.GetRequiredService<IWorkflowInstanceStore>().GetAsync(rejectedKey);
        if (rejectedFinal?.Status != WorkflowInstanceStatus.Completed
            || rejectedFinal.StepResults.SingleOrDefault(result => result.StepId == "final")?.Status != StepExecutionStatus.Skipped
            || (await services.GetRequiredService<IHumanTaskInstanceStore>().GetPendingByWorkflowAsync(rejectedKey)).Count != 0)
        {
            throw new InvalidOperationException("NativeAOT reject routing did not persist a skipped final step.");
        }
    }

    RuntimeInstanceKey approvedKey;
    HumanTaskInstance approvedCompletion;
    await using (var first = BuildProvider(options, workflow, initial, final))
    {
        using var scope = first.CreateScope();
        var services = scope.ServiceProvider;
        var engine = services.GetRequiredService<IWorkflowEngine>();
        var humanTasks = services.GetRequiredService<IHumanTaskRuntime>();
        var taskStore = services.GetRequiredService<IHumanTaskInstanceStore>();
        var approved = await engine.ExecuteAsync(new WorkflowExecutionRequest
        {
            WorkflowId = workflow.Id,
            TenantId = "aot-condition-approve"
        });
        approvedKey = approved.Key;
        var approvedInitial = (await taskStore.GetPendingByWorkflowAsync(approved.Key)).Single();
        approvedCompletion = await humanTasks.CompleteAsync(new HumanTaskCompletionRequest
        {
            HumanTaskKey = approvedInitial.Key,
            Outcome = CompletionCondition.Approve.ToString(),
            ActorId = "aot"
        });
    }
    await using (var recovered = BuildProvider(options, workflow, initial, final))
    {
        using var scope = recovered.CreateScope();
        var services = scope.ServiceProvider;
        await DispatchConditionalCompletionAsync(services, approvedCompletion);
        var taskStore = services.GetRequiredService<IHumanTaskInstanceStore>();
        var finalTasks = (await taskStore.GetPendingByWorkflowAsync(approvedKey))
            .Where(task => task.WorkflowStepId == "final")
            .ToArray();
        if (finalTasks.Length != 1)
            throw new InvalidOperationException($"NativeAOT approve routing created {finalTasks.Length} final tasks, expected one.");

        var finalCompletion = await services.GetRequiredService<IHumanTaskRuntime>().CompleteAsync(new HumanTaskCompletionRequest
        {
            HumanTaskKey = finalTasks[0].Key,
            Outcome = CompletionCondition.Approve.ToString(),
            ActorId = "aot"
        });
        await DispatchConditionalCompletionAsync(services, finalCompletion);
        var approvedFinal = await services.GetRequiredService<IWorkflowInstanceStore>().GetAsync(approvedKey);
        if (approvedFinal?.Status != WorkflowInstanceStatus.Completed
            || (await taskStore.GetPendingByWorkflowAsync(approvedKey)).Count != 0)
        {
            throw new InvalidOperationException("NativeAOT approve routing did not complete the final task path.");
        }
    }

    Console.WriteLine("CRESTCREATES_WORKFLOW_CONDITION_AOT_OK");
}

static async Task DispatchConditionalCompletionAsync(IServiceProvider services, HumanTaskInstance completed)
{
    var dispatchStore = services.GetRequiredService<IOutboxDispatchStore>();
    var claims = await dispatchStore.ClaimAsync(new OutboxClaimRequest
    {
        OwnerId = "aot-condition-dispatch-" + completed.Id,
        BatchSize = 16,
        LeaseDuration = TimeSpan.FromMinutes(1),
        SupportedContractIds = new HashSet<string>(
        [HumanTaskDeliveryConstants.CompletedContractId, "crest.accountability.audit-envelope/v1"], StringComparer.Ordinal),
        SupportedRequiredConsumerIds = new HashSet<string>([HumanTaskDeliveryConstants.WorkflowContinuationConsumerId], StringComparer.Ordinal)
    });
    var registrations = services.GetRequiredService<IEnumerable<OutboxDeliveryHandlerRegistration>>();
    foreach (var claim in claims.Where(item => item.Message.Metadata.MessageId != completed.CompletionEventId))
    {
        var ancillaryRegistration = registrations.Single(item => item.ContractId == claim.Message.Metadata.ContractId);
        var ancillaryOutcome = await ancillaryRegistration.Resolve(services).HandleAsync(new OutboxDeliveryContext
        {
            Message = claim.Message,
            Lease = claim.Lease,
            AttemptDeadline = DateTimeOffset.UtcNow.AddMinutes(1),
            Services = services
        });
        if (ancillaryOutcome is not (OutboxDeliveryOutcome.Accepted or OutboxDeliveryOutcome.Duplicate)
            || await dispatchStore.AckAsync(claim.Message.Metadata.MessageId, claim.Lease) != OutboxDeliveryMutationResult.Applied)
        {
            throw new InvalidOperationException("NativeAOT ancillary completion dispatch was not accepted.");
        }
    }

    var target = claims.Single(item => item.Message.Metadata.MessageId == completed.CompletionEventId);
    var targetRegistration = registrations.Single(item => item.ContractId == HumanTaskDeliveryConstants.CompletedContractId);
    var targetOutcome = await targetRegistration.Resolve(services).HandleAsync(new OutboxDeliveryContext
    {
        Message = target.Message,
        Lease = target.Lease,
        AttemptDeadline = DateTimeOffset.UtcNow.AddMinutes(1),
        Services = services
    });
    if (targetOutcome is not (OutboxDeliveryOutcome.Accepted or OutboxDeliveryOutcome.Duplicate)
        || await dispatchStore.AckAsync(target.Message.Metadata.MessageId, target.Lease) != OutboxDeliveryMutationResult.Applied)
    {
        throw new InvalidOperationException("NativeAOT conditional completion dispatch was not accepted.");
    }
}

static async Task RunAgentExecutionPersistenceAsync(PostgreSqlRuntimePersistenceOptions options)
{
    var key = new AgentExecutionKey("native-agent", Guid.NewGuid());
    var owner = new AgentRunOwner(key.RootRunId, "coordinator", 1);
    var wait = new AgentEventWait(Guid.NewGuid(), new("workflow", "completed", "native"));
    var artifact = new AgentArtifactReference("native-result", "sha256:123");
    var delivery = new AgentEventDelivery("native-event", key.TenantId, wait.Selector, artifact);
    var nextOwner = owner with { AgentId = "recipient", Epoch = 2 };
    var reservationId = Guid.NewGuid();
    using var json = JsonDocument.Parse("""{"value":42}""");
    var reservation = new AgentBudgetReservation(new(10, 1), new(8, 1))
    {
        ModelDecision = new(new("lookup", json.RootElement), null),
        ToolObservation = new("ok", true, json.RootElement)
    };
    var run = new AgentRunSnapshot(nextOwner, "native-task", new(90, 1), ["lookup"], [artifact], null,
        [new(new(Guid.NewGuid(), nextOwner.AgentId, ["lookup"], [artifact]), owner, nextOwner)],
        wait, [new(wait, delivery, owner.Epoch)],
        ImmutableDictionary<Guid, AgentBudgetReservation>.Empty.Add(reservationId, reservation), null);
    var initial = new AgentExecutionSnapshot(key, 0, "native-actor", DateTimeOffset.UnixEpoch.AddDays(1),
        ImmutableDictionary<Guid, AgentRunSnapshot>.Empty.Add(key.RootRunId, run));

    await using (var first = new ServiceCollection().AddCrestCreatesPostgreSqlRuntimePersistence(options).BuildServiceProvider())
    {
        var store = first.GetRequiredService<IAgentExecutionStore>();
        if (!await store.TryCreateAsync(initial, default) || await store.TryCreateAsync(initial, default) ||
            !await store.TryReplaceAsync(initial with { Revision = 1 }, 0, default) ||
            await store.TryReplaceAsync(initial with { Revision = 1 }, 0, default) ||
            await store.TryReplaceAsync(initial with { Revision = 3 }, 1, default))
            throw new InvalidOperationException("Native Agent execution CAS regression.");
    }

    await using var second = new ServiceCollection().AddCrestCreatesPostgreSqlRuntimePersistence(options).BuildServiceProvider();
    var reloadedStore = second.GetRequiredService<IAgentExecutionStore>();
    var read = await reloadedStore.FindAsync(key, default);
    if (read is null || read.Revision != 1 || read.ActorId != initial.ActorId || read.Deadline != initial.Deadline)
        throw new InvalidOperationException("Native Agent execution recovery regression.");
    var reloaded = read.Runs[key.RootRunId];
    var usage = reloaded.Reservations[reservationId];
    if (reloaded.Owner != nextOwner || reloaded.Wait != wait || reloaded.Resumptions[0].Delivery != delivery ||
        reloaded.Handoffs[0].AcceptedOwner != nextOwner || usage.Used != reservation.Used ||
        usage.ModelDecision?.Tool?.Arguments?.GetProperty("value").GetInt32() != 42 ||
        usage.ToolObservation?.StructuredOutput?.GetProperty("value").GetInt32() != 42 ||
        await reloadedStore.FindAsync(key with { TenantId = null }, default) is not null ||
        await reloadedStore.FindAsync(key with { TenantId = "Native-agent" }, default) is not null)
        throw new InvalidOperationException("Native Agent execution typed state or scope regression.");
    Console.WriteLine("CRESTCREATES_AGENT_EXECUTION_PERSISTENCE_NATIVE_OK");
}

static async Task RunControlPlaneReferenceDataMainlineAsync(PostgreSqlRuntimePersistenceOptions options)
{
    await using var provider = BuildProvider(options, new WorkflowDescriptor(), new HumanTaskDescriptor());
    using var scope = provider.CreateScope();
    var services = scope.ServiceProvider;

    var draft = new DescriptorDraft
    {
        TenantId = "aot",
        DraftId = "reference-data-draft",
        DescriptorKind = DescriptorKind.Schema,
        DescriptorId = "reference-data-schema",
        Operation = DescriptorDraftOperation.Create,
        AuthorKind = DescriptorDraftAuthorKind.System,
        AuthorId = "aot",
        CreatedAt = DateTimeOffset.UnixEpoch,
        Payload = new SchemaDescriptorDraftPayload(new SchemaDescriptor
        {
            Id = "reference-data-schema",
            Name = "Reference Data Schema",
            Fields = new[] { new SchemaFieldDescriptor { Name = "Name", FieldType = "string" } }
        })
    };
    var drafts = services.GetRequiredService<IDescriptorDraftStore>();
    await drafts.SaveAsync(draft);
    if ((await drafts.GetAsync(draft.TenantId, draft.DraftId))?.DescriptorId != draft.DescriptorId)
        throw new InvalidOperationException("Reference Data Draft AOT round-trip failed.");

    var capability = new CrestCreates.Metadata.CapabilityDescriptor
    {
        Id = "reference-data-capability",
        Name = "Reference Data Capability",
        Version = 1,
        ContextRequirement = CapabilityContextRequirement.Tenant,
        IdentityRequirement = CapabilityIdentityRequirement.Authenticated,
        ProjectionKind = CapabilityProjectionKind.AppServiceCompatibility
    };
    var capabilityDraft = draft with
    {
        DraftId = "reference-data-capability-draft",
        DescriptorKind = DescriptorKind.Capability,
        DescriptorId = capability.Id,
        Payload = new CapabilityDescriptorDraftPayload(capability)
    };
    await drafts.SaveAsync(capabilityDraft);
    var restoredDraft = await drafts.GetAsync(capabilityDraft.TenantId, capabilityDraft.DraftId);
    var hashComputer = new DefaultCanonicalHashComputer();
    if (restoredDraft?.Payload is not CapabilityDescriptorDraftPayload restoredCapability
        || restoredCapability.Descriptor.ContextRequirement != CapabilityContextRequirement.Tenant
        || restoredCapability.Descriptor.IdentityRequirement != CapabilityIdentityRequirement.Authenticated
        || hashComputer.ComputeContractHash(restoredCapability.Descriptor, CanonicalHashScope.InternalFull)
            != hashComputer.ComputeContractHash(capability, CanonicalHashScope.InternalFull)
        || hashComputer.ComputeDefinitionHash(restoredCapability.Descriptor, CanonicalHashScope.InternalFull)
            != hashComputer.ComputeDefinitionHash(capability, CanonicalHashScope.InternalFull))
    {
        throw new InvalidOperationException("Reference Data Capability admission contract changed on round-trip.");
    }
    Console.WriteLine("CRESTCREATES_DURABLE_CONTROL_PLANE_CAPABILITY_CONTEXT_OK");

    var workflowTargets = new (string Name, InteractionTarget Target)[]
    {
        ("capability", new CapabilityTarget
        {
            Capability = new VersionedDescriptorRef<IVersionedDescriptor> { Id = "reference-data-capability", Version = 1 }
        }),
        ("human-task", new HumanTaskTarget
        {
            HumanTask = new VersionedDescriptorRef<HumanTaskDescriptor> { Id = "reference-data-task", Version = 1 }
        }),
        ("sub-workflow", new SubWorkflowTarget
        {
            SubWorkflow = new VersionedDescriptorRef<WorkflowDescriptor> { Id = "reference-data-child-workflow", Version = 1 }
        })
    };
    foreach (var (name, target) in workflowTargets)
    {
        var workflowDraft = new DescriptorDraft
        {
            TenantId = "aot",
            DraftId = $"reference-data-workflow-{name}",
            DescriptorKind = DescriptorKind.Workflow,
            DescriptorId = $"reference-data-workflow-{name}",
            Operation = DescriptorDraftOperation.Create,
            AuthorKind = DescriptorDraftAuthorKind.System,
            AuthorId = "aot",
            CreatedAt = DateTimeOffset.UnixEpoch,
            Payload = new WorkflowDescriptorDraftPayload(new WorkflowDescriptor
            {
                Id = $"reference-data-workflow-{name}",
                Name = "Reference Data Workflow",
                Steps = new[] { new WorkflowStep { Id = "step", Name = name, Target = target } }
            })
        };
        await drafts.SaveAsync(workflowDraft);
        if ((await drafts.GetAsync(workflowDraft.TenantId, workflowDraft.DraftId))?.Payload is not WorkflowDescriptorDraftPayload)
            throw new InvalidOperationException($"Reference Data Workflow {name} AOT round-trip failed.");
        Console.WriteLine(name switch
        {
            "capability" => "CRESTCREATES_DURABLE_CONTROL_PLANE_WORKFLOW_CAPABILITY_OK",
            "human-task" => "CRESTCREATES_DURABLE_CONTROL_PLANE_WORKFLOW_HUMAN_TASK_OK",
            "sub-workflow" => "CRESTCREATES_DURABLE_CONTROL_PLANE_WORKFLOW_SUBWORKFLOW_OK",
            _ => throw new InvalidOperationException($"Unknown workflow target marker '{name}'.")
        });
    }

    var unit = new OrganizationUnit
    {
        Id = "reference-data-unit",
        TenantId = "aot",
        Name = "Reference Data Unit",
        CreatedAt = DateTimeOffset.UnixEpoch
    };
    var organizations = services.GetRequiredService<IOrganizationStore>();
    await organizations.SaveOrganizationUnitAsync(unit);
    if ((await organizations.GetOrganizationUnitByIdAsync(unit.Id, unit.TenantId))?.Name != unit.Name)
        throw new InvalidOperationException("Reference Data Organization AOT round-trip failed.");

    var child = new OrganizationUnit
    {
        Id = "reference-data-child-unit",
        TenantId = "aot",
        Name = "Reference Data Child Unit",
        ParentId = unit.Id,
        CreatedAt = DateTimeOffset.UnixEpoch.AddTicks(1)
    };
    var position = new Position
    {
        Id = "reference-data-position",
        TenantId = "aot",
        Name = "Reference Data Position",
        CreatedAt = DateTimeOffset.UnixEpoch
    };
    var membership = new UserOrganizationMembership
    {
        Id = "reference-data-membership",
        TenantId = "aot",
        UserId = "reference-data-user",
        OrganizationUnitId = child.Id,
        PositionId = position.Id,
        IsPrimary = true,
        CreatedAt = DateTimeOffset.UnixEpoch
    };
    var role = new UserOrganizationRoleAssignment
    {
        Id = "reference-data-role-assignment",
        TenantId = "aot",
        UserId = membership.UserId,
        RoleId = "reference-data-role",
        OrganizationUnitId = child.Id,
        CreatedAt = DateTimeOffset.UnixEpoch
    };
    await organizations.SaveOrganizationUnitAsync(child);
    await organizations.SavePositionAsync(position);
    await organizations.SaveMembershipAsync(membership);
    await organizations.SaveRoleAssignmentAsync(role);
    if ((await organizations.GetPositionByIdAsync(position.Id, position.TenantId))?.Id != position.Id
        || !(await organizations.GetMembershipsByUserAsync(membership.UserId, membership.TenantId)).Any()
        || !(await organizations.GetRoleAssignmentsByUserAsync(role.UserId, role.TenantId)).Any())
        throw new InvalidOperationException("Reference Data Organization entity AOT round-trip failed.");

    // Use the cached hierarchy service from DI (production composition)
    var hierarchy = services.GetRequiredService<IOrganizationHierarchyService>();
    if (!(await hierarchy.GetDescendantsAsync(unit.Id, unit.TenantId)).Any(value => value.Id == child.Id))
        throw new InvalidOperationException("Reference Data Organization hierarchy AOT projection failed.");
    var identity = await new DefaultOrganizationIdentityService(organizations)
        .GetContextAsync(membership.UserId, membership.TenantId);
    if (identity.PrimaryOrganizationUnitId != child.Id
        || !identity.PositionIds.Contains(position.Id, StringComparer.Ordinal)
        || !identity.RoleIds.Contains(role.RoleId, StringComparer.Ordinal))
        throw new InvalidOperationException("Reference Data Organization identity AOT projection failed.");
    Console.WriteLine("CRESTCREATES_DURABLE_REFERENCE_ORGANIZATION_OK");

    var rules = services.GetRequiredService<IDataPermissionScopeRuleStore>();
    await rules.SaveRuleAsync(new DataPermissionScopeRule
    {
        Resource = "reference-data",
        Action = "read",
        Permission = "view",
        TenantId = "aot",
        ScopeKind = DataPermissionScopeKind.Self
    });
    if (await rules.GetScopeKindAsync("reference-data", "read", "view", "aot") != DataPermissionScopeKind.Self)
        throw new InvalidOperationException("Reference Data Rule AOT round-trip failed.");

    await rules.SaveRuleAsync(new DataPermissionScopeRule
    {
        Resource = "reference-data-fallback",
        Action = "read",
        Permission = "view",
        ScopeKind = DataPermissionScopeKind.All
    });
    if (await rules.GetScopeKindAsync("reference-data-fallback", "read", "view", "aot") != DataPermissionScopeKind.All)
        throw new InvalidOperationException("Reference Data Rule global fallback AOT projection failed.");
    Console.WriteLine("CRESTCREATES_DURABLE_REFERENCE_DATA_PERMISSION_OK");

    await using var freshProvider = BuildProvider(
        options,
        new WorkflowDescriptor { Id = "reference-data-restart-workflow", Name = "Restart", Version = 1 },
        new HumanTaskDescriptor { Id = "reference-data-restart-task", Name = "Restart", Version = 1 });
    using var freshScope = freshProvider.CreateScope();
    var freshServices = freshScope.ServiceProvider;
    if ((await freshServices.GetRequiredService<IDescriptorDraftStore>()
            .GetAsync(draft.TenantId, draft.DraftId))?.DescriptorId != draft.DescriptorId
        || (await freshServices.GetRequiredService<IOrganizationStore>()
            .GetOrganizationUnitByIdAsync(unit.Id, unit.TenantId))?.Name != unit.Name
        || await freshServices.GetRequiredService<IDataPermissionScopeRuleStore>()
            .GetScopeKindAsync("reference-data-fallback", "read", "view", "aot") != DataPermissionScopeKind.All)
        throw new InvalidOperationException("Reference Data provider reconstruction failed.");

    Console.WriteLine("CRESTCREATES_DURABLE_CONTROL_PLANE_REFERENCE_DATA_OK");
}

/// <summary>
/// Phase 9d AOT versioned-cache scenario: two independent local hierarchy
/// cache owners over the same PostgreSQL Store. Save V1/G1, warm both
/// providers, save V2/G2 through provider A only (no event, no shared
/// local cache), prove both reject V1 and return detached V2.
/// </summary>
static async Task RunVersionedOrganizationCacheAotScenarioAsync(
    PostgreSqlRuntimePersistenceOptions options)
{
    // Build a shared store provider (PostgreSQL) without cache owner
    var storeProvider = new ServiceCollection();
    storeProvider.AddCrestCreatesPostgreSqlRuntimePersistence(options);
    storeProvider.AddCrestCreatesPostgreSqlControlPlaneAndReferenceDataPersistence();
    var storeServices = storeProvider.BuildServiceProvider();
    var sharedStore = storeServices.GetRequiredService<IOrganizationStore>();

    // Provider A: independent cache owner A over the shared store
    var providerA = BuildVersionedCacheProvider(options);
    // Provider B: independent cache owner B over the shared store
    var providerB = BuildVersionedCacheProvider(options);

    const string tenantId = "aot-versioned-cache";

    // Save V1 / G1
    await sharedStore.SaveOrganizationUnitAsync(new OrganizationUnit
    {
        Id = "vc-root",
        TenantId = tenantId,
        Name = "VC Root",
        CreatedAt = DateTimeOffset.UnixEpoch
    });
    await sharedStore.SaveOrganizationUnitAsync(new OrganizationUnit
    {
        Id = "vc-child-v1",
        TenantId = tenantId,
        Name = "VC Child V1",
        ParentId = "vc-root",
        CreatedAt = DateTimeOffset.UnixEpoch
    });

    // Warm V1 through both providers
    using (var scopeA = providerA.CreateScope())
    {
        var hierarchyA = scopeA.ServiceProvider.GetRequiredService<IOrganizationHierarchyService>();
        var descA = await hierarchyA.GetDescendantsAsync("vc-root", tenantId);
        if (descA.Count != 1 || descA[0].Id != "vc-child-v1")
            throw new InvalidOperationException("AOT versioned cache: provider A V1 warm failed.");
    }
    using (var scopeB = providerB.CreateScope())
    {
        var hierarchyB = scopeB.ServiceProvider.GetRequiredService<IOrganizationHierarchyService>();
        var descB = await hierarchyB.GetDescendantsAsync("vc-root", tenantId);
        if (descB.Count != 1 || descB[0].Id != "vc-child-v1")
            throw new InvalidOperationException("AOT versioned cache: provider B V1 warm failed.");
    }

    // Save V2 / G2 through shared store only (no event, no shared cache)
    await sharedStore.SaveOrganizationUnitAsync(new OrganizationUnit
    {
        Id = "vc-child-v2",
        TenantId = tenantId,
        Name = "VC Child V2",
        ParentId = "vc-root",
        CreatedAt = DateTimeOffset.UnixEpoch.AddTicks(1)
    });

    // Both providers should reject V1 and return detached V2
    using (var scopeA = providerA.CreateScope())
    {
        var hierarchyA = scopeA.ServiceProvider.GetRequiredService<IOrganizationHierarchyService>();
        var descA = await hierarchyA.GetDescendantsAsync("vc-root", tenantId);
        var idsA = descA.Select(d => d.Id).ToList();
        if (!idsA.Contains("vc-child-v1") || !idsA.Contains("vc-child-v2"))
            throw new InvalidOperationException("AOT versioned cache: provider A V2 reload failed.");
        // Detached results
        var descA2 = await hierarchyA.GetDescendantsAsync("vc-root", tenantId);
        if (ReferenceEquals(descA[0], descA2[0]))
            throw new InvalidOperationException("AOT versioned cache: provider A results not detached.");
    }
    using (var scopeB = providerB.CreateScope())
    {
        var hierarchyB = scopeB.ServiceProvider.GetRequiredService<IOrganizationHierarchyService>();
        var descB = await hierarchyB.GetDescendantsAsync("vc-root", tenantId);
        var idsB = descB.Select(d => d.Id).ToList();
        if (!idsB.Contains("vc-child-v1") || !idsB.Contains("vc-child-v2"))
            throw new InvalidOperationException("AOT versioned cache: provider B V2 reload failed.");
    }

    // Null tenant bypass executes against current unfiltered authority
    // without retaining a snapshot between requests.
    await sharedStore.SaveOrganizationUnitAsync(new OrganizationUnit
    {
        Id = "vc-global-root",
        TenantId = null,
        Name = "VC Global Root",
        CreatedAt = DateTimeOffset.UnixEpoch
    });
    await sharedStore.SaveOrganizationUnitAsync(new OrganizationUnit
    {
        Id = "vc-global-child-v1",
        TenantId = null,
        Name = "VC Global Child V1",
        ParentId = "vc-global-root",
        CreatedAt = DateTimeOffset.UnixEpoch
    });

    using (var scopeA = providerA.CreateScope())
    {
        var hierarchyA = scopeA.ServiceProvider.GetRequiredService<IOrganizationHierarchyService>();
        var firstNull = await hierarchyA.GetDescendantsAsync("vc-global-root", null);
        if (firstNull.Count != 1 || firstNull[0].Id != "vc-global-child-v1")
            throw new InvalidOperationException("AOT versioned cache: null tenant first authority read failed.");
    }

    await sharedStore.SaveOrganizationUnitAsync(new OrganizationUnit
    {
        Id = "vc-global-child-v2",
        TenantId = null,
        Name = "VC Global Child V2",
        ParentId = "vc-global-root",
        CreatedAt = DateTimeOffset.UnixEpoch.AddTicks(1)
    });

    using (var scopeA = providerA.CreateScope())
    {
        var hierarchyA = scopeA.ServiceProvider.GetRequiredService<IOrganizationHierarchyService>();
        var secondNull = await hierarchyA.GetDescendantsAsync("vc-global-root", null);
        var nullIds = secondNull.Select(value => value.Id).ToList();
        if (!nullIds.Contains("vc-global-child-v1") || !nullIds.Contains("vc-global-child-v2"))
            throw new InvalidOperationException("AOT versioned cache: null tenant bypass retained a stale snapshot.");
    }

    Console.WriteLine("CRESTCREATES_VERSIONED_ORGANIZATION_CACHE_OK");
}

static ServiceProvider BuildVersionedCacheProvider(PostgreSqlRuntimePersistenceOptions options)
{
    var services = new ServiceCollection();
    services.AddOrganizationKernel();
    services.AddCrestCreatesPostgreSqlRuntimePersistence(options);
    services.AddCrestCreatesPostgreSqlControlPlaneAndReferenceDataPersistence();
    return services.BuildServiceProvider();
}

static CanonicalHash RuntimeHash(string value, string purpose) => new()
{
    Value = value,
    Algorithm = "SHA-256",
    AlgorithmVersion = "sha256-canonical-json-v1",
    ArtifactKind = "Runtime",
    Scope = "InternalFull",
    Purpose = purpose,
    ContractVersion = "canonical-hash-v1",
    CanonicalShapeVersion = "phase9b-aot-v1"
};

static async Task RunDurableAgentMemoryMainlineAsync(PostgreSqlRuntimePersistenceOptions options)
{
    // First provider: full durable mainline.
    await using (var provider = BuildAgentMemoryProvider(options))
    {
        using var scope = provider.CreateScope();
        var services = scope.ServiceProvider;
        var conversations = services.GetRequiredService<IAgentConversationStore>();
        var tasks = services.GetRequiredService<IAgentTaskHistoryStore>();
        var contexts = services.GetRequiredService<IAgentCompressedContextStore>();
        var memoryStore = services.GetRequiredService<IAgentMemoryStore>();
        var promotion = services.GetRequiredService<IAgentMemoryPromotionService>();
        var hashes = services.GetRequiredService<AgentMemoryCanonicalHashProjector>();

        // 1. Conversation with accepted and rejected raw content.
        var conversation = new AgentConversationRecord
        {
            TenantId = "aot",
            ConversationId = "conversation-aot",
            Turns =
            [
                new AgentConversationTurn
                {
                    TurnId = "turn-1",
                    TenantId = "aot",
                    Role = AgentConversationRole.User,
                    Content = "accepted durable content",
                    CreatedAt = DateTimeOffset.UnixEpoch
                },
                new AgentConversationTurn
                {
                    TurnId = "turn-2",
                    TenantId = "aot",
                    Role = AgentConversationRole.Assistant,
                    Content = "   ",
                    CreatedAt = DateTimeOffset.UnixEpoch.AddSeconds(1)
                }
            ]
        };
        await conversations.SaveConversationAsync(conversation);

        // 2. Task + appended Event.
        var task = new AgentTaskRecord
        {
            TenantId = "aot",
            TaskId = "task-aot",
            Title = "aot task"
        };
        await tasks.SaveTaskAsync(task);
        await tasks.AppendEventAsync("aot", "task-aot", new AgentTaskEvent
        {
            EventId = "event-1",
            TenantId = "aot",
            TaskId = "task-aot",
            EventKind = "progress",
            Content = "appended event",
            CreatedAt = DateTimeOffset.UnixEpoch
        });

        // 3. Context with Blocks + direct Block projection.
        var context = new AgentCompressedContext
        {
            TenantId = "aot",
            ContextId = "context-aot",
            Blocks =
            [
                new AgentCompressedContextBlock
                {
                    BlockId = "block-1",
                    TenantId = "aot",
                    Content = "block content",
                    CanonicalContentHash = hashes.ComputeContentHash("aot", AgentSourceKind.ConversationTurn, "source-1", 0, 0, "block content"),
                    SourceRefs =
                    [
                        new AgentContextSourceRef
                        {
                            SourceKind = AgentSourceKind.ConversationTurn,
                            TenantId = "aot",
                            SourceId = "conversation-aot",
                            RangeStart = 0,
                            RangeEnd = 0
                        }
                    ]
                }
            ]
        };
        await contexts.CreateCompressedContextAsync(context);

        // 4. Candidate → formal Promote through the real service.
        var candidate = new AgentMemoryCandidate
        {
            TenantId = "aot",
            CandidateId = "candidate-aot",
            Kind = AgentMemoryKind.Decision,
            Content = "durable memory content",
            CanonicalContentHash = hashes.ComputeContentHash("aot", AgentSourceKind.ConversationTurn, "source-1", 0, 0, "durable memory content"),
            Confidence = AgentMemoryConfidence.High
        };
        await memoryStore.CreateCandidateAsync(candidate);
        var operation = new AgentMemoryOperationRequest
        {
            TenantId = "aot",
            InvocationContext = new AgentMemoryInvocationContext
            {
                TenantId = "aot",
                ActorId = "aot-host",
                ActorKind = "system",
                CorrelationId = "aot-correlation",
                InvocationSource = "system"
            },
            Reason = "aot mainline",
            Identity = new AgentMemoryOperationIdentity
            {
                OperationId = "op-aot-promote",
                OccurredAt = DateTimeOffset.UnixEpoch
            },
            Explanation = "aot mainline explanation"
        };
        var promoted = await promotion.PromoteAsync("aot", "candidate-aot", "memory-aot", operation);

        // 5. Replacement Candidate → formal Supersede through the real service.
        var replacement = new AgentMemoryCandidate
        {
            TenantId = "aot",
            CandidateId = "candidate-aot-replacement",
            Kind = AgentMemoryKind.Decision,
            Content = "replacement memory content",
            CanonicalContentHash = hashes.ComputeContentHash("aot", AgentSourceKind.ConversationTurn, "source-1", 0, 0, "replacement memory content"),
            Confidence = AgentMemoryConfidence.High
        };
        await memoryStore.CreateCandidateAsync(replacement);
        await promotion.SupersedeAsync(
            "aot", "memory-aot", "candidate-aot-replacement", "memory-aot-replacement", operation);

        // 6. Verify the reciprocal graph.
        var oldMemory = await memoryStore.GetMemoryAsync("aot", "memory-aot");
        var newMemory = await memoryStore.GetMemoryAsync("aot", "memory-aot-replacement");
        if (oldMemory?.Status != AgentMemoryStatus.Superseded
            || oldMemory.SupersededByMemoryId != "memory-aot-replacement"
            || newMemory?.SupersedesMemoryId != "memory-aot"
            || newMemory?.Status != AgentMemoryStatus.Active)
        {
            throw new InvalidOperationException("AOT durable Memory graph is not reciprocal.");
        }
    }

    // Fresh provider over the same schema: restart durability.
    await using (var fresh = BuildAgentMemoryProvider(options))
    {
        using var scope = fresh.CreateScope();
        var services = scope.ServiceProvider;
        var conversations = services.GetRequiredService<IAgentConversationStore>();
        var tasks = services.GetRequiredService<IAgentTaskHistoryStore>();
        var contexts = services.GetRequiredService<IAgentCompressedContextStore>();
        var memoryStore = services.GetRequiredService<IAgentMemoryStore>();
        var retriever = services.GetRequiredService<IAgentMemoryRetriever>();
        var expander = services.GetRequiredService<IAgentContextSourceExpander>();

        // 7. Restart reads.
        var conversation = await conversations.GetConversationAsync("aot", "conversation-aot");
        if (conversation?.Turns.Count != 1 || conversation.Turns[0].Content != "accepted durable content")
            throw new InvalidOperationException("AOT Conversation restart read failed.");
        var task = await tasks.GetTaskAsync("aot", "task-aot");
        if (task?.Events.Count != 1 || task.Events[0].Content != "appended event")
            throw new InvalidOperationException("AOT Task restart read failed.");
        var context = await contexts.GetCompressedContextAsync("aot", "context-aot");
        var block = await contexts.GetCompressedContextBlockAsync("aot", "block-1");
        if (context?.Blocks.Count != 1 || block?.Content != "block content")
            throw new InvalidOperationException("AOT Context/Block restart read failed.");

        // 8. Recall through the real Retriever.
        var pack = await retriever.RecallAsync(new AgentMemoryQuery { TenantId = "aot" });
        if (!pack.Memories.Any(m => m.MemoryId == "memory-aot-replacement"))
            throw new InvalidOperationException("AOT Recall lost the active Memory.");

        // 9. Source Expansion through the real Expander.
        var expanded = await expander.ExpandAsync(new AgentContextSourceRef
        {
            SourceKind = AgentSourceKind.ConversationTurn,
            TenantId = "aot",
            SourceId = "conversation-aot",
            RangeStart = 0,
            RangeEnd = 0
        });
        if (expanded.Status != AgentMemorySourceExpansionStatus.Expanded
            || !expanded.SanitizedContent!.Contains("accepted durable content", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("AOT Source Expansion failed after restart.");
        }

        // 10. Curation capabilities + #56 Accountability composition validator.
        var capabilities = memoryStore as IAgentMemoryStoreCapabilities;
        if (capabilities is null
            || capabilities.CurationOutcomeGuarantee != AgentMemoryCurationOutcomeGuarantee.ConfirmedAtomic
            || memoryStore is not IAgentMemoryConditionalCurationStore)
        {
            throw new InvalidOperationException("AOT durable Memory capabilities are not ConfirmedAtomic.");
        }
        if (services.GetService<IAgentMemoryFormalCurationMarker>() is null)
            throw new InvalidOperationException("AOT formal curation marker is missing.");

        // #56: the committed Promote must have produced a durable curation
        // Accountability fact in the Runtime audit table.
        var factCount = await CountAuditFactsAsync(options, "agent-memory.promote");
        if (factCount != 1)
            throw new InvalidOperationException($"AOT durable Accountability fact count is {factCount}, expected 1.");
    }

    Console.WriteLine("CRESTCREATES_DURABLE_AGENT_MEMORY_OK");
}

static async Task<long> CountAuditFactsAsync(PostgreSqlRuntimePersistenceOptions options, string actionKind)
{
    await using var connection = new NpgsqlConnection(options.ConnectionString);
    await connection.OpenAsync();
    await using var command = new NpgsqlCommand(
        $"select count(*) from \"{options.Schema}\".runtime_audit_envelopes where sink_id = @sink and envelope_json -> 'action' ->> 'kind' = @kind;",
        connection);
    command.Parameters.AddWithValue("sink", "postgresql-runtime-audit");
    command.Parameters.AddWithValue("kind", actionKind);
    return (long)(await command.ExecuteScalarAsync())!;
}

static ServiceProvider BuildAgentMemoryProvider(PostgreSqlRuntimePersistenceOptions options)
    => new ServiceCollection()
        .AddSingleton<ICanonicalHashComputer>(new AotHashComputer())
        .AddAgentMemoryRuntime()
        .AddCrestCreatesPostgreSqlRuntimePersistence(options)
        .AddCrestCreatesPostgreSqlAgentMemoryPersistence()
        .AddAccountability()
        .AddAgentMemoryAccountability()
        .BuildServiceProvider();


static ServiceProvider BuildRetentionProvider(PostgreSqlRuntimePersistenceOptions options)
{
    var services = new ServiceCollection();
    services.AddLogging();
    services.AddAccountability();
    services.AddAuditRetention();
    services.AddCrestCreatesPostgreSqlRuntimePersistence(options);
    services.AddPostgreSqlAuditRetention();
    return services.BuildServiceProvider();
}

static async Task<int> RunAuditRetentionNegativeControlAsync(PostgreSqlRuntimePersistenceOptions options, string control)
{
    if (control is not ("wrong-count" or "hold-filter" or "receipt-fault"))
    {
        Console.Error.WriteLine($"Unknown retention negative control '{control}'.");
        return 2;
    }

    try
    {
        await RunAuditRetentionNativeScenarioAsync(options, control);
    }
    catch (Exception exception)
    {
        Console.WriteLine($"CRESTCREATES_AUDIT_RETENTION_NEGATIVE_CONTROL_CAUGHT {control}: {exception.Message}");
        return 21;
    }

    Console.WriteLine($"CRESTCREATES_AUDIT_RETENTION_NEGATIVE_CONTROL_NOT_DETECTED {control}");
    return 22;
}

static async Task RunAuditRetentionNativeScenarioAsync(PostgreSqlRuntimePersistenceOptions options, string? mutation = null)
{
    var now = DateTimeOffset.UtcNow;
    var wholeSecond = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, now.Minute, now.Second, TimeSpan.Zero);
    var old = wholeSecond.AddDays(-90);
    var policy = new AuditRetentionPolicy
    {
        RetentionDays = 30,
        BatchSize = 10,
        MaxBatchesPerRun = 2,
        MaxRunSeconds = 60
    };
    const string tenantA = "aot-retention-a";
    const string tenantB = "aot-retention-b";
    var scopeA = AuditRetentionScope.ForTenant(tenantA);
    var scopeB = AuditRetentionScope.ForTenant(tenantB);
    var actor = new AuditActor { Kind = "system", Id = "aot-retention" };
    const string storeId = PostgreSqlAuditRetentionStore.StoreIdValue;
    const string sinkId = PostgreSqlAuditRetentionStore.SinkIdValue;

    await using var provider = BuildRetentionProvider(options);
    using var providerScope = provider.CreateScope();
    var services = providerScope.ServiceProvider;
    var sink = services.GetRequiredService<IAuditSink>();
    var recorder = services.GetRequiredService<IAuditRecorder>();
    var retention = mutation is null
        ? services.GetRequiredService<IAuditRetentionService>()
        : new AuditRetentionExecutor(
            [new RetentionMutationStore(services.GetRequiredService<IAuditRetentionStore>(), mutation)],
            recorder);

    AuditRetentionRunRequest Request(string requestId, AuditRetentionScope runScope, AuditRetentionPolicy runPolicy)
        => new()
        {
            StoreId = storeId,
            SinkId = sinkId,
            Scope = runScope,
            RequestId = requestId,
            ReasonCode = "retention.native",
            Policy = runPolicy,
            SnapshotAt = now,
            Cutoff = runPolicy.ComputeCutoff(now),
            Actor = actor,
            CorrelationId = "aot-retention-" + requestId
        };

    AuditRetentionPreviewRequest PreviewRequest(AuditRetentionScope previewScope, AuditRetentionPolicy previewPolicy)
        => new()
        {
            StoreId = storeId,
            SinkId = sinkId,
            Scope = previewScope,
            Policy = previewPolicy,
            SnapshotAt = now,
            Cutoff = previewPolicy.ComputeCutoff(now)
        };

    async Task SeedAsync(string auditId, string? tenantId, DateTimeOffset occurredAt, string targetKind = "runtime")
    {
        var accepted = await sink.WriteAsync(
            RetentionSeedEnvelope(auditId, tenantId, occurredAt, targetKind, "integrity-" + auditId));
        RetentionAssert(accepted.Status == AuditSinkWriteStatus.Accepted, $"seed '{auditId}' was {accepted.Status}");
    }

    await SeedAsync("aot-ret-old-a", tenantA, old);
    await SeedAsync("aot-ret-old-a2", tenantA, old);
    await SeedAsync("aot-ret-fresh-a", tenantA, now.AddDays(-1));
    await SeedAsync("aot-ret-old-b", tenantB, old);
    await SeedAsync("aot-ret-old-host", null, old);
    await SeedAsync("aot-ret-governance", tenantA, old, AuditRetentionSemanticNames.RunTargetKind);
    await ShiftRetentionCandidateAsync(
        options,
        ["aot-ret-old-a", "aot-ret-old-a2", "aot-ret-old-b", "aot-ret-old-host", "aot-ret-governance"],
        old);
    await SeedQuarantineRetentionRowAsync(options, "aot-ret-quarantine", old);

    var holdId = string.Empty;
    if (mutation != "hold-filter")
    {
        var hold = await retention.PlaceHoldAsync(new AuditHoldPlacement
        {
            StoreId = storeId,
            SinkId = sinkId,
            Scope = scopeA,
            AuditId = "aot-ret-old-a",
            ReasonCode = "litigation",
            Actor = actor,
            CorrelationId = "aot-retention-hold"
        });
        holdId = hold.Hold.HoldId;
        RetentionAssert(hold.Hold.Version == 1 && hold.Hold.ReleasedAt is null, "active hold was not placed at version 1");
        RetentionAssert(
            hold.MirrorOutcome == AuditRetentionMirrorOutcome.Succeeded,
            $"hold mirror failed: {hold.MirrorOutcome?.Code}");
    }

    var previewA = await retention.PreviewAsync(PreviewRequest(scopeA, policy));
    RetentionAssert(
        previewA.Sample.Count == 3
        && previewA.EligibleInSample == 1
        && previewA.HeldInSample == 1
        && previewA.ProtectedInSample == 1
        && previewA.QuarantinedInSample == 0
        && !previewA.HasMore,
        $"tenant preview mismatch: eligible={previewA.EligibleInSample}, held={previewA.HeldInSample}, protected={previewA.ProtectedInSample}, quarantined={previewA.QuarantinedInSample}, sample={previewA.Sample.Count}");

    var runA = await retention.ExecuteAsync(Request("aot-retention-run-a", scopeA, policy));
    RetentionAssert(
        runA.State == AuditRetentionRunState.Completed
        && runA.CommitKnowledge == AuditRetentionCommitKnowledge.Committed
        && runA.CommittedDeletedCount == 1
        && runA.CommittedBatchCount == 1
        && !runA.RemainingMayExist,
        $"tenant A run mismatch: state={runA.State}, knowledge={runA.CommitKnowledge}, deleted={runA.CommittedDeletedCount}, batches={runA.CommittedBatchCount}");
    RetentionAssert(
        runA.MirrorOutcome == AuditRetentionMirrorOutcome.Succeeded,
        $"batch mirror failed: {runA.MirrorOutcome?.Code}");
    RetentionAssert(
        await ReadRetentionLedgerStateAsync(options, "aot-ret-old-a2") == "Purged",
        "expired unheld tenant row was not purged");
    RetentionAssert(
        await ReadRetentionLedgerStateAsync(options, "aot-ret-fresh-a") == "BodyPresent",
        "fresh row was purged above the cutoff");
    RetentionAssert(
        await ReadRetentionLedgerStateAsync(options, "aot-ret-old-b") == "BodyPresent",
        "tenant A run purged tenant B data");
    RetentionAssert(
        await ReadRetentionLedgerStateAsync(options, "aot-ret-old-host") == "BodyPresent",
        "tenant A run purged host data");
    Console.WriteLine("CRESTCREATES_AUDIT_RETENTION_NATIVE_TIME_OK");

    var previewHost = await retention.PreviewAsync(PreviewRequest(AuditRetentionScope.Host, policy));
    RetentionAssert(
        previewHost.EligibleInSample == 1 && previewHost.QuarantinedInSample == 1,
        $"host preview mismatch: eligible={previewHost.EligibleInSample}, quarantined={previewHost.QuarantinedInSample}");

    var runB = await retention.ExecuteAsync(Request("aot-retention-run-b", scopeB, policy));
    RetentionAssert(
        runB.State == AuditRetentionRunState.Completed && runB.CommittedDeletedCount == 1,
        $"tenant B run mismatch: state={runB.State}, deleted={runB.CommittedDeletedCount}");
    RetentionAssert(
        await ReadRetentionLedgerStateAsync(options, "aot-ret-old-b") == "Purged",
        "tenant B expired row was not purged");

    var runHost = await retention.ExecuteAsync(Request("aot-retention-run-host", AuditRetentionScope.Host, policy));
    RetentionAssert(
        runHost.State == AuditRetentionRunState.Completed && runHost.CommittedDeletedCount == 1,
        $"host run mismatch: state={runHost.State}, deleted={runHost.CommittedDeletedCount}");
    RetentionAssert(
        await ReadRetentionLedgerStateAsync(options, "aot-ret-old-host") == "Purged",
        "host expired row was not purged");
    RetentionAssert(
        await ReadRetentionLedgerStateAsync(options, "aot-ret-quarantine") == "Quarantined",
        "quarantined record must never be purged");
    RetentionAssert(
        await ReadRetentionLedgerStateAsync(options, "aot-ret-governance") == "BodyPresent",
        "governance-protected body was purged");
    Console.WriteLine("CRESTCREATES_AUDIT_RETENTION_NATIVE_SCOPE_OK");

    var runAGet = await retention.GetRunAsync(Request("aot-retention-run-a", scopeA, policy).Key);
    RetentionAssert(
        runAGet is { State: AuditRetentionRunState.Completed, CommittedDeletedCount: 1 },
        "persisted run receipt does not reflect the committed batch");
    Console.WriteLine("CRESTCREATES_AUDIT_RETENTION_NATIVE_PROTECTION_OK");

    var purgedHold = await CaptureRetentionErrorAsync(
        () => retention.PlaceHoldAsync(new AuditHoldPlacement
        {
            StoreId = storeId,
            SinkId = sinkId,
            Scope = scopeA,
            AuditId = "aot-ret-old-a2",
            ReasonCode = "late-hold",
            Actor = actor,
            CorrelationId = "aot-retention-late-hold"
        }).AsTask());
    RetentionAssert(
        purgedHold?.Code == AuditRetentionErrorCodes.HoldAlreadyPurged,
        $"hold on purged row returned {purgedHold?.Code ?? "success"}");

    var versionConflict = await CaptureRetentionErrorAsync(
        () => retention.ReleaseHoldAsync(new AuditHoldRelease
        {
            StoreId = storeId,
            SinkId = sinkId,
            Scope = scopeA,
            HoldId = holdId,
            ExpectedVersion = 99,
            ReasonCode = "litigation.closed",
            Actor = actor,
            CorrelationId = "aot-retention-release-conflict"
        }).AsTask());
    RetentionAssert(
        versionConflict?.Code == AuditRetentionErrorCodes.HoldVersionConflict,
        $"stale hold release returned {versionConflict?.Code ?? "success"}");

    var released = await retention.ReleaseHoldAsync(new AuditHoldRelease
    {
        StoreId = storeId,
        SinkId = sinkId,
        Scope = scopeA,
        HoldId = holdId,
        ExpectedVersion = 1,
        ReasonCode = "litigation.closed",
        Actor = actor,
        CorrelationId = "aot-retention-release"
    });
    RetentionAssert(
        released.Hold.Version == 2 && released.Hold.ReleasedAt is not null,
        $"hold release did not advance the version: {released.Hold.Version}");
    RetentionAssert(
        released.MirrorOutcome == AuditRetentionMirrorOutcome.Succeeded,
        $"hold release mirror failed: {released.MirrorOutcome?.Code}");

    var runA2 = await retention.ExecuteAsync(Request("aot-retention-run-a2", scopeA, policy));
    RetentionAssert(
        runA2.State == AuditRetentionRunState.Completed && runA2.CommittedDeletedCount == 1,
        $"released row was not purged: state={runA2.State}, deleted={runA2.CommittedDeletedCount}");
    RetentionAssert(
        await ReadRetentionLedgerStateAsync(options, "aot-ret-old-a") == "Purged",
        "released hold row was not purged");
    Console.WriteLine("CRESTCREATES_AUDIT_RETENTION_NATIVE_HOLD_OK");

    await SeedAsync("aot-ret-budget-1", tenantA, old);
    await SeedAsync("aot-ret-budget-2", tenantA, old);
    await ShiftRetentionCandidateAsync(options, ["aot-ret-budget-1", "aot-ret-budget-2"], old);
    var budgetPolicy = new AuditRetentionPolicy
    {
        RetentionDays = 30,
        BatchSize = 1,
        MaxBatchesPerRun = 1,
        MaxRunSeconds = 60
    };
    var budgetRequest = Request("aot-retention-budget-a", scopeA, budgetPolicy);
    var budget = await retention.ExecuteAsync(budgetRequest);
    RetentionAssert(
        budget.State == AuditRetentionRunState.BudgetReached
        && budget.CommittedDeletedCount == 1
        && budget.CommittedBatchCount == 1
        && budget.RemainingMayExist,
        $"budget run mismatch: state={budget.State}, deleted={budget.CommittedDeletedCount}, batches={budget.CommittedBatchCount}");
    var budgetReplay = await retention.ExecuteAsync(budgetRequest);
    RetentionAssert(
        budgetReplay.State == AuditRetentionRunState.BudgetReached
        && budgetReplay.CommittedDeletedCount == 1
        && budgetReplay.MirrorOutcome is null,
        $"budget replay re-executed: state={budgetReplay.State}, deleted={budgetReplay.CommittedDeletedCount}");
    RetentionAssert(
        await ReadRetentionLedgerStateAsync(options, "aot-ret-budget-2") == "BodyPresent",
        "budget replay consumed an additional batch");
    var budgetContinuation = await retention.ExecuteAsync(Request("aot-retention-budget-b", scopeA, policy));
    RetentionAssert(
        budgetContinuation.State == AuditRetentionRunState.Completed
        && budgetContinuation.CommittedDeletedCount == 1,
        $"budget continuation mismatch: state={budgetContinuation.State}, deleted={budgetContinuation.CommittedDeletedCount}");
    Console.WriteLine("CRESTCREATES_AUDIT_RETENTION_NATIVE_BATCH_OK");

    var duplicate = await sink.WriteAsync(
        RetentionSeedEnvelope("aot-ret-old-a2", tenantA, old, "runtime", "integrity-aot-ret-old-a2"));
    RetentionAssert(duplicate.Status == AuditSinkWriteStatus.Duplicate, $"post-purge duplicate was {duplicate.Status}");
    RetentionAssert(duplicate.FirstAcceptedAt == old, "first accepted time changed after purge");
    RetentionAssert(
        await ReadRetentionLedgerStateAsync(options, "aot-ret-old-a2") == "Purged",
        "duplicate write resurrected a purged body");
    var conflicting = await sink.WriteAsync(
        RetentionSeedEnvelope("aot-ret-old-a2", tenantA, old, "runtime", "integrity-conflict"));
    RetentionAssert(conflicting.Status == AuditSinkWriteStatus.Conflict, $"post-purge conflict was {conflicting.Status}");
    RetentionAssert(
        conflicting.ExistingIntegrity?.Value == RuntimeHash("integrity-aot-ret-old-a2", "AuditIntegrity").Value,
        "conflict did not report the accepted integrity");
    Console.WriteLine("CRESTCREATES_AUDIT_RETENTION_NATIVE_SINK_OK");

    var exportKey = Request("aot-retention-run-a", scopeA, policy).Key;
    var batchFactAuditId = AuditRetentionSemanticNames.BatchFactAuditId(
        AuditRetentionSemanticNames.RunReceiptId(exportKey),
        1);
    var exported = await retention.ExportBatchAsync(exportKey, 1);
    RetentionAssert(
        exported == AuditRetentionMirrorOutcome.Succeeded,
        $"receipt export failed: {exported.Code}");
    var exportedAgain = await retention.ExportBatchAsync(exportKey, 1);
    RetentionAssert(
        exportedAgain == AuditRetentionMirrorOutcome.Succeeded,
        $"idempotent receipt export failed: {exportedAgain.Code}");
    RetentionAssert(
        await CountRetentionEnvelopesAsync(options, batchFactAuditId) == 1,
        "receipt export produced a second mirror body");
    Console.WriteLine("CRESTCREATES_AUDIT_RETENTION_NATIVE_EXPORT_OK");

    var replayRequest = Request("aot-retention-run-a", scopeA, policy);
    await using (var replayProvider = BuildRetentionProvider(options))
    {
        using var replayScope = replayProvider.CreateScope();
        var replayRetention = replayScope.ServiceProvider.GetRequiredService<IAuditRetentionService>();
        var replay = await replayRetention.ExecuteAsync(replayRequest);
        RetentionAssert(
            replay.State == AuditRetentionRunState.Completed
            && replay.CommittedDeletedCount == 1
            && replay.CommittedBatchCount == 1
            && replay.MirrorOutcome is null,
            $"same-key recovery mismatch: state={replay.State}, deleted={replay.CommittedDeletedCount}");
    }
    Console.WriteLine("CRESTCREATES_AUDIT_RETENTION_NATIVE_RECOVERY_OK");

    var capabilityExecutor = new AuditRetentionExecutor(
        [new RetentionMutationStore(services.GetRequiredService<IAuditRetentionStore>(), "capability-missing")],
        recorder);
    AuditRetentionException? capabilityError = null;
    try
    {
        capabilityExecutor.GetStoreIdentity(storeId);
    }
    catch (AuditRetentionException exception)
    {
        capabilityError = exception;
    }

    RetentionAssert(
        capabilityError?.Code == AuditRetentionErrorCodes.CapabilityMissing,
        $"incomplete capability returned {capabilityError?.Code ?? "success"}");
    RetentionAssert(
        services.GetRequiredService<IAuditRetentionService>().GetStoreIdentity(storeId).Capabilities.IsComplete,
        "the PostgreSQL store must declare the full retention capability set");
    Console.WriteLine("CRESTCREATES_AUDIT_RETENTION_NATIVE_CAPABILITY_OK");
    Console.WriteLine("CRESTCREATES_AUDIT_RETENTION_NATIVE_OK");
}

static AuditEnvelope RetentionSeedEnvelope(
    string auditId,
    string? tenantId,
    DateTimeOffset occurredAt,
    string targetKind,
    string integritySeed)
    => new()
    {
        AuditId = auditId,
        OccurredAt = occurredAt,
        TenantId = tenantId,
        CorrelationId = "aot-retention-seed",
        Actor = new AuditActor { Kind = "system", Id = "aot-retention" },
        Action = new AuditAction { Kind = "runtime", Name = "retention-seed" },
        Target = new AuditTarget { Kind = targetKind, Id = auditId },
        Outcome = new AuditOutcome { Status = AuditOutcomeStatuses.Succeeded },
        Integrity = RuntimeHash(integritySeed, "AuditIntegrity")
    };

static async Task ShiftRetentionCandidateAsync(
    PostgreSqlRuntimePersistenceOptions options,
    string[] auditIds,
    DateTimeOffset occurredAt)
{
    var ledger = RetentionTable(options, "runtime_audit_retention_ledger");
    await using var connection = new NpgsqlConnection(options.ConnectionString);
    await connection.OpenAsync();
    foreach (var auditId in auditIds)
    {
        await using var command = new NpgsqlCommand(
            $"update {ledger} set first_accepted_at=@occurred, occurred_at=@occurred where sink_id=@sink and audit_id=@audit;",
            connection);
        command.Parameters.AddWithValue("occurred", occurredAt);
        command.Parameters.AddWithValue("sink", PostgreSqlAuditRetentionStore.SinkIdValue);
        command.Parameters.AddWithValue("audit", auditId);
        await command.ExecuteNonQueryAsync();
    }
}

static async Task SeedQuarantineRetentionRowAsync(
    PostgreSqlRuntimePersistenceOptions options,
    string auditId,
    DateTimeOffset occurredAt)
{
    var ledger = RetentionTable(options, "runtime_audit_retention_ledger");
    var envelopes = RetentionTable(options, "runtime_audit_envelopes");
    await using var connection = new NpgsqlConnection(options.ConnectionString);
    await connection.OpenAsync();
    await using var command = new NpgsqlCommand(
        $"""
         insert into {ledger}
             (sink_id, audit_id, integrity_json, first_accepted_at, scope_kind, tenant_id, occurred_at, body_state, protection, quarantine_reason)
         values (@sink, @audit, 'null'::jsonb, @occurred, 'quarantine', '', @occurred, 'Quarantined', 'none', 'invalid_envelope');
         insert into {envelopes} (sink_id, audit_id, integrity_json, envelope_json, body_state)
         values (@sink, @audit, 'null'::jsonb, 'null'::jsonb, 'Quarantined');
         """,
        connection);
    command.Parameters.AddWithValue("sink", PostgreSqlAuditRetentionStore.SinkIdValue);
    command.Parameters.AddWithValue("audit", auditId);
    command.Parameters.AddWithValue("occurred", occurredAt);
    await command.ExecuteNonQueryAsync();
}

static async Task<int> CountRetentionEnvelopesAsync(
    PostgreSqlRuntimePersistenceOptions options,
    string auditId)
{
    var envelopes = RetentionTable(options, "runtime_audit_envelopes");
    await using var connection = new NpgsqlConnection(options.ConnectionString);
    await connection.OpenAsync();
    await using var command = new NpgsqlCommand(
        $"select count(*) from {envelopes} where sink_id=@sink and audit_id=@audit;",
        connection);
    command.Parameters.AddWithValue("sink", PostgreSqlAuditRetentionStore.SinkIdValue);
    command.Parameters.AddWithValue("audit", auditId);
    return Convert.ToInt32(await command.ExecuteScalarAsync());
}

static async Task<string?> ReadRetentionLedgerStateAsync(
    PostgreSqlRuntimePersistenceOptions options,
    string auditId)
{
    var ledger = RetentionTable(options, "runtime_audit_retention_ledger");
    await using var connection = new NpgsqlConnection(options.ConnectionString);
    await connection.OpenAsync();
    await using var command = new NpgsqlCommand(
        $"select body_state from {ledger} where sink_id=@sink and audit_id=@audit;",
        connection);
    command.Parameters.AddWithValue("sink", PostgreSqlAuditRetentionStore.SinkIdValue);
    command.Parameters.AddWithValue("audit", auditId);
    await using var reader = await command.ExecuteReaderAsync();
    return await reader.ReadAsync() ? reader.GetString(0) : null;
}

static string RetentionTable(PostgreSqlRuntimePersistenceOptions options, string table)
    => $"\"{options.Schema.Replace("\"", "\"\"")}\".\"{table}\"";

static async Task<AuditRetentionException?> CaptureRetentionErrorAsync(Func<Task> action)
{
    try
    {
        await action();
        return null;
    }
    catch (AuditRetentionException exception)
    {
        return exception;
    }
}

static void RetentionAssert(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException("AUDIT_RETENTION_NATIVE_ASSERTION_FAILED: " + message);
}

internal sealed class SingleDescriptorProvider<TDescriptor>(params TDescriptor[] descriptors) : IDescriptorProvider<TDescriptor>
    where TDescriptor : IDescriptor
{
    public IReadOnlyList<TDescriptor> GetDescriptors() => descriptors;
}

public sealed class MutableNestedAotState
{
    public string Name { get; init; } = string.Empty;
    public List<string> Values { get; init; } = new();
}

public sealed class AotRuntimeStateContractContributor : IRuntimeStateContractContributor
{
    public void Contribute(IRuntimeStateContractBuilder builder)
        => builder.Add(
            "aot/runtime/mutable-state/v1",
            AotRuntimeStateJsonSerializerContext.Default.MutableNestedAotState,
            AotRuntimeStateJsonSerializerContext.AotRuntimeStateJsonSerializerContextRootManifest.AllDirectRootTypes);
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonContractSurface(typeof(IAotRuntimeStateJsonSurface))]
[JsonContractExplicitRoot(typeof(MutableNestedAotState))]
public sealed partial class AotRuntimeStateJsonSerializerContext : JsonSerializerContext
{
}

internal interface IAotRuntimeStateJsonSurface
{
    MutableNestedAotState State(MutableNestedAotState value);
}

sealed class AotHashComputer : ICanonicalHashComputer
{
    public CanonicalHash ComputeContractHash(IDescriptor descriptor, CanonicalHashScope scope)
        => Hash(descriptor.GetType().Name + "-contract");

    public CanonicalHash ComputeDefinitionHash(IDescriptor descriptor, CanonicalHashScope scope)
        => Hash(descriptor.GetType().Name + "-definition");

    public CanonicalHash ComputeFromProjection(CanonicalHashProjectionResult projection)
    {
        using var stream = new MemoryStream();
        using (var writer = new System.Text.Json.Utf8JsonWriter(stream))
            projection.WriteCanonicalJson(writer);
        return Hash(Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(stream.ToArray())).ToLowerInvariant());
    }

    private static CanonicalHash Hash(string value)
        => new()
        {
            Value = value,
            Algorithm = "SHA-256",
            AlgorithmVersion = "sha256-canonical-json-v1",
            ArtifactKind = "AgentMemoryAot",
            Scope = "InternalFull",
            Purpose = "Aot",
            ContractVersion = "memory-hash-v1",
            CanonicalShapeVersion = "aot-v1"
        };
}

internal sealed class AotNoopLocalEventBus : ILocalEventBus
{
    public Task PublishAsync(ILocalEvent @event, CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    public Task PublishAsync<TEvent>(TEvent @event, CancellationToken cancellationToken = default)
        where TEvent : ILocalEvent
        => Task.CompletedTask;
}

/// <summary>
/// Fixture-only fault injection for the #132 negative controls. Production code has no
/// failure switches; these mutants prove the native gate fails when the store lies about
/// counts, loses hold filtering, or cannot persist a batch receipt.
/// </summary>
internal sealed class RetentionMutationStore(IAuditRetentionStore inner, string mutation) : IAuditRetentionStore
{
    public AuditRetentionStoreIdentity Identity => mutation == "capability-missing"
        ? inner.Identity with
        {
            Capabilities = inner.Identity.Capabilities with { SupportsHolds = false }
        }
        : inner.Identity;

    public ValueTask<AuditRetentionRunRecord> CreateOrReadRunAsync(
        AuditRetentionRunRequest request,
        CancellationToken cancellationToken = default)
        => inner.CreateOrReadRunAsync(request, cancellationToken);

    public ValueTask<AuditRetentionPreview> PreviewAsync(
        AuditRetentionPreviewRequest request,
        CancellationToken cancellationToken = default)
        => inner.PreviewAsync(request, cancellationToken);

    public async ValueTask<AuditRetentionBatchOutcome> ExecuteBatchAsync(
        AuditRetentionBatchRequest request,
        CancellationToken cancellationToken = default)
    {
        if (mutation == "receipt-fault")
            throw new InvalidOperationException("Negative control: batch receipt persistence fault.");

        var outcome = await inner.ExecuteBatchAsync(request, cancellationToken).ConfigureAwait(false);
        return mutation == "wrong-count"
            ? outcome with
            {
                DeletedCount = outcome.DeletedCount + 1,
                CommittedDeletedCount = outcome.CommittedDeletedCount + 1
            }
            : outcome;
    }

    public ValueTask<AuditRetentionRunRecord?> ReadRunAsync(
        AuditRetentionRunKey key,
        CancellationToken cancellationToken = default)
        => inner.ReadRunAsync(key, cancellationToken);

    public ValueTask<AuditRetentionBatchReceipt?> ReadBatchAsync(
        AuditRetentionRunKey key,
        long batchOrdinal,
        CancellationToken cancellationToken = default)
        => inner.ReadBatchAsync(key, batchOrdinal, cancellationToken);

    public ValueTask<AuditRetentionRunRecord> FinalizeRunAsync(
        AuditRetentionRunFinalization finalization,
        CancellationToken cancellationToken = default)
        => inner.FinalizeRunAsync(finalization, cancellationToken);

    public ValueTask<AuditHold> PlaceHoldAsync(
        AuditHoldPlacement placement,
        CancellationToken cancellationToken = default)
        => inner.PlaceHoldAsync(placement, cancellationToken);

    public ValueTask<AuditHold> ReleaseHoldAsync(
        AuditHoldRelease release,
        CancellationToken cancellationToken = default)
        => inner.ReleaseHoldAsync(release, cancellationToken);
}
