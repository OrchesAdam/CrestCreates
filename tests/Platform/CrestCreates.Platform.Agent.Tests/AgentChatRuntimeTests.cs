using System.Text.Json;
using CrestCreates.Agent.Orchestration;
using CrestCreates.Authorization.Abstractions;
using CrestCreates.Platform.Agent;
using CrestCreates.Platform.Agent.Runtime;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace CrestCreates.Platform.Agent.Tests;

public sealed class AgentChatRuntimeTests
{
    private const string TenantId = "tenant-a";
    private const string OwnerId = "user-1";

    [Fact]
    public async Task Turn_with_tool_round_trip_completes_and_records_messages()
    {
        var bed = TestBed.Create(["erp.stock.read"]);
        try
        {
            bed.Model.Handler = request => HasToolMessage(request)
                ? Terminal("库存充足", "Answer")
                : ToolCall("erp.stock.read", "我先查库存");
            bed.Tools.Handler = _ => Observation("OK", succeeded: true, """{"available":7}""");
            var (session, owner) = await StartRunAsync(bed);

            await DriveAsync(bed, session, owner);

            var stored = await bed.Store.GetSessionAsync(session.Id);
            Assert.Equal(AgentChatSessionStatus.Completed, stored!.Status);
            var messages = await bed.Store.ListMessagesAsync(session.Id);
            Assert.Equal(
                [AgentChatMessageRole.User, AgentChatMessageRole.Assistant,
                 AgentChatMessageRole.Tool, AgentChatMessageRole.Assistant],
                messages.Select(message => message.Role));
            Assert.Equal("erp.stock.read", messages[2].ToolName);
            Assert.Contains("available", messages[2].Content);
            Assert.Equal(1, bed.Tools.Calls);
            var run = await ReadRunAsync(bed, session, owner);
            Assert.Equal(AgentResultKind.Returned, run.Result!.Kind);
            Assert.Equal("Answer", run.Result.Code);
        }
        finally
        {
            await bed.DisposeAsync();
        }
    }

    [Fact]
    public async Task High_risk_tool_suspends_and_resumes_after_approval()
    {
        var bed = TestBed.Create(["erp.requisition.draft"],
            policy: new RequireApprovalPolicy("erp.requisition.draft"));
        try
        {
            bed.Model.Handler = request => HasToolMessage(request)
                ? Terminal("草稿已创建", "Answer")
                : ToolCall("erp.requisition.draft", "准备起草请购单");
            bed.Tools.Handler = _ => Observation("DRAFTED", succeeded: true, """{"requisitionNumber":"PR-1"}""");
            var (session, owner) = await StartRunAsync(bed);

            await DriveAsync(bed, session, owner);

            var waiting = await bed.Store.GetSessionAsync(session.Id);
            Assert.Equal(AgentChatSessionStatus.WaitingApproval, waiting!.Status);
            var approval = Assert.Single(await bed.Store.ListPendingApprovalsAsync(TenantId));
            Assert.Equal("erp.requisition.draft", approval.ToolName);
            Assert.Equal(0, bed.Tools.Calls);
            var pausedRun = await ReadRunAsync(bed, session, owner);
            Assert.NotNull(pausedRun.Wait);
            Assert.Null(pausedRun.Result);

            await DecideAsync(bed, approval.Id, "user-2", approved: true, "同意");

            var completed = await bed.Store.GetSessionAsync(session.Id);
            Assert.Equal(AgentChatSessionStatus.Completed, completed!.Status);
            Assert.Equal(1, bed.Tools.Calls);
            var storedApproval = await bed.Store.GetApprovalAsync(approval.Id);
            Assert.Equal(AgentChatApprovalStatus.Approved, storedApproval!.Status);
            Assert.Equal("user-2", storedApproval.DecidedBy);
            var finalRun = await ReadRunAsync(bed, session, owner);
            Assert.Equal(AgentResultKind.Returned, finalRun.Result!.Kind);
            Assert.Null(finalRun.Wait);
        }
        finally
        {
            await bed.DisposeAsync();
        }
    }

    [Fact]
    public async Task Rejected_approval_skips_the_tool_and_continues_the_turn()
    {
        var bed = TestBed.Create(["erp.requisition.draft"],
            policy: new RequireApprovalPolicy("erp.requisition.draft"));
        try
        {
            bed.Model.Handler = request => HasToolMessage(request)
                ? Terminal("审批被拒绝，未创建草稿", "Answer")
                : ToolCall("erp.requisition.draft", "准备起草请购单");
            bed.Tools.Handler = _ => Observation("DRAFTED", succeeded: true, """{"requisitionNumber":"PR-1"}""");
            var (session, owner) = await StartRunAsync(bed);
            await DriveAsync(bed, session, owner);
            var approval = Assert.Single(await bed.Store.ListPendingApprovalsAsync(TenantId));

            await DecideAsync(bed, approval.Id, "user-2", approved: false, "金额不合规");

            Assert.Equal(0, bed.Tools.Calls);
            var messages = await bed.Store.ListMessagesAsync(session.Id);
            var rejection = Assert.Single(messages, message => message.Role == AgentChatMessageRole.Tool);
            using var rejectionJson = JsonDocument.Parse(rejection.Content);
            Assert.Equal("ApprovalRejected", rejectionJson.RootElement.GetProperty("code").GetString());
            Assert.Equal("金额不合规",
                rejectionJson.RootElement.GetProperty("output").GetProperty("comment").GetString());
            var run = await ReadRunAsync(bed, session, owner);
            Assert.Equal(AgentResultKind.Returned, run.Result!.Kind);
            Assert.Equal(AgentChatSessionStatus.Completed, (await bed.Store.GetSessionAsync(session.Id))!.Status);
        }
        finally
        {
            await bed.DisposeAsync();
        }
    }

    [Fact]
    public async Task Requester_cannot_decide_their_own_approval()
    {
        var bed = TestBed.Create(["erp.requisition.draft"],
            policy: new RequireApprovalPolicy("erp.requisition.draft"));
        try
        {
            bed.Model.Handler = _ => ToolCall("erp.requisition.draft", "准备起草请购单");
            var (session, owner) = await StartRunAsync(bed);
            await DriveAsync(bed, session, owner);
            var approval = Assert.Single(await bed.Store.ListPendingApprovalsAsync(TenantId));

            await Assert.ThrowsAsync<CrestPermissionException>(() =>
                DecideAsync(bed, approval.Id, OwnerId, approved: true, null));

            Assert.Equal(AgentChatApprovalStatus.Pending,
                (await bed.Store.GetApprovalAsync(approval.Id))!.Status);
            Assert.Equal(AgentChatSessionStatus.WaitingApproval,
                (await bed.Store.GetSessionAsync(session.Id))!.Status);
            Assert.Equal(0, bed.Tools.Calls);
        }
        finally
        {
            await bed.DisposeAsync();
        }
    }

    [Fact]
    public async Task Repeated_same_decision_is_idempotent_and_a_different_one_conflicts()
    {
        var bed = TestBed.Create(["erp.requisition.draft"],
            policy: new RequireApprovalPolicy("erp.requisition.draft"));
        try
        {
            bed.Model.Handler = request => HasToolMessage(request)
                ? Terminal("草稿已创建", "Answer")
                : ToolCall("erp.requisition.draft", "准备起草请购单");
            bed.Tools.Handler = _ => Observation("DRAFTED", succeeded: true, """{"requisitionNumber":"PR-1"}""");
            var (session, owner) = await StartRunAsync(bed);
            await DriveAsync(bed, session, owner);
            var approval = Assert.Single(await bed.Store.ListPendingApprovalsAsync(TenantId));

            await DecideAsync(bed, approval.Id, "user-2", approved: true, "同意");
            var repeated = await DecideAsync(bed, approval.Id, "user-2", approved: true, "同意");

            Assert.Equal(AgentChatApprovalStatus.Approved, repeated.Status);
            Assert.Equal(1, bed.Tools.Calls);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                DecideAsync(bed, approval.Id, "user-2", approved: false, "反悔"));
        }
        finally
        {
            await bed.DisposeAsync();
        }
    }

    [Fact]
    public async Task Retried_decision_resumes_a_wait_the_first_delivery_never_reached()
    {
        var bed = TestBed.Create(["erp.requisition.draft"],
            policy: new RequireApprovalPolicy("erp.requisition.draft"));
        try
        {
            bed.Model.Handler = request => HasToolMessage(request)
                ? Terminal("草稿已创建", "Answer")
                : ToolCall("erp.requisition.draft", "准备起草请购单");
            bed.Tools.Handler = _ => Observation("DRAFTED", succeeded: true, """{"requisitionNumber":"PR-1"}""");
            var (session, owner) = await StartRunAsync(bed);
            await DriveAsync(bed, session, owner);
            var approval = Assert.Single(await bed.Store.ListPendingApprovalsAsync(TenantId));

            // Simulate a crash after the decision write and before the resume delivery.
            await bed.Store.SaveApprovalAsync(approval with
            {
                Status = AgentChatApprovalStatus.Approved,
                DecidedBy = "user-2",
                Comment = "同意",
                DecidedAt = DateTimeOffset.UtcNow
            });

            var retried = await DecideAsync(bed, approval.Id, "user-2", approved: true, "同意");

            Assert.Equal(AgentChatApprovalStatus.Approved, retried.Status);
            Assert.Equal(1, bed.Tools.Calls);
            Assert.Equal(AgentChatSessionStatus.Completed,
                (await bed.Store.GetSessionAsync(session.Id))!.Status);
            Assert.Equal(AgentResultKind.Returned, (await ReadRunAsync(bed, session, owner)).Result!.Kind);
        }
        finally
        {
            await bed.DisposeAsync();
        }
    }

    [Fact]
    public async Task Retried_decision_drives_a_run_whose_resume_lost_the_drive()
    {
        var bed = TestBed.Create(["erp.requisition.draft"],
            policy: new RequireApprovalPolicy("erp.requisition.draft"));
        try
        {
            bed.Model.Handler = request => HasToolMessage(request)
                ? Terminal("草稿已创建", "Answer")
                : ToolCall("erp.requisition.draft", "准备起草请购单");
            bed.Tools.Handler = _ => Observation("DRAFTED", succeeded: true, """{"requisitionNumber":"PR-1"}""");
            var (session, owner) = await StartRunAsync(bed);
            await DriveAsync(bed, session, owner);
            var approval = Assert.Single(await bed.Store.ListPendingApprovalsAsync(TenantId));

            // Simulate a crash after the resume delivery and before the continued turn.
            var decided = approval with
            {
                Status = AgentChatApprovalStatus.Approved,
                DecidedBy = "user-2",
                Comment = "同意",
                DecidedAt = DateTimeOffset.UtcNow
            };
            await bed.Store.SaveApprovalAsync(decided);
            var snapshot = await ReadRunAsync(bed, session, owner);
            await bed.Coordinator.ResumeAsync(
                new AgentExecutionKey(TenantId, decided.RunId), decided.RunId, decided.WaitId,
                new AgentEventDelivery(
                    $"agent-approval:{decided.Id:D}:approved", TenantId, snapshot.Wait!.Selector,
                    new AgentArtifactReference(decided.Id.ToString("D"), new string('a', 64))),
                CancellationToken.None);
            Assert.Equal(0, bed.Tools.Calls);

            var retried = await DecideAsync(bed, approval.Id, "user-2", approved: true, "同意");

            Assert.Equal(AgentChatApprovalStatus.Approved, retried.Status);
            Assert.Equal(1, bed.Tools.Calls);
            Assert.Equal(AgentChatSessionStatus.Completed,
                (await bed.Store.GetSessionAsync(session.Id))!.Status);
        }
        finally
        {
            await bed.DisposeAsync();
        }
    }

    [Fact]
    public async Task Completed_run_reports_the_session_memory_once()
    {
        var memory = new ScriptedMemory();
        var bed = TestBed.Create(["erp.stock.read"], memory: memory);
        try
        {
            bed.Model.Handler = request => HasToolMessage(request)
                ? Terminal("库存充足", "Answer")
                : ToolCall("erp.stock.read", "我先查库存");
            bed.Tools.Handler = _ => Observation("OK", succeeded: true, """{"available":7}""");
            var (session, owner) = await StartRunAsync(bed);

            await DriveAsync(bed, session, owner);

            var remembered = Assert.Single(memory.Remembered);
            Assert.Equal(session.CurrentRunId!.Value, remembered.RunId);
            Assert.Equal("Answer", remembered.Result.Code);
            Assert.Contains(remembered.Messages,
                message => message.Role == AgentChatMessageRole.Tool && message.ToolName == "erp.stock.read");
        }
        finally
        {
            await bed.DisposeAsync();
        }
    }

    [Fact]
    public async Task Tool_evidence_carries_the_approval_identity()
    {
        var accountability = new ScriptedAccountability();
        var bed = TestBed.Create(["erp.requisition.draft"],
            policy: new RequireApprovalPolicy("erp.requisition.draft"), accountability: accountability);
        try
        {
            bed.Model.Handler = request => HasToolMessage(request)
                ? Terminal("草稿已创建", "Answer")
                : ToolCall("erp.requisition.draft", "准备起草请购单");
            bed.Tools.Handler = _ => Observation("DRAFTED", succeeded: true, """{"requisitionNumber":"PR-1"}""");
            var (session, owner) = await StartRunAsync(bed);
            await DriveAsync(bed, session, owner);
            var approval = Assert.Single(await bed.Store.ListPendingApprovalsAsync(TenantId));
            Assert.Empty(accountability.Recorded);

            await DecideAsync(bed, approval.Id, "user-2", approved: true, "同意");
            var evidence = Assert.Single(accountability.Recorded);
            Assert.Equal("erp.requisition.draft", evidence.Tool);
            Assert.True(evidence.Succeeded);
            Assert.Equal("DRAFTED", evidence.Code);
            Assert.Equal(approval.Id, evidence.ApprovalId);
            Assert.Equal(session.CurrentRunId!.Value, evidence.RunId);
        }
        finally
        {
            await bed.DisposeAsync();
        }
    }

    [Fact]
    public async Task Rejection_evidence_records_the_skipped_tool()
    {
        var accountability = new ScriptedAccountability();
        var bed = TestBed.Create(["erp.requisition.draft"],
            policy: new RequireApprovalPolicy("erp.requisition.draft"), accountability: accountability);
        try
        {
            bed.Model.Handler = request => HasToolMessage(request)
                ? Terminal("审批被拒绝", "Answer")
                : ToolCall("erp.requisition.draft", "准备起草请购单");
            var (session, owner) = await StartRunAsync(bed);
            await DriveAsync(bed, session, owner);
            var approval = Assert.Single(await bed.Store.ListPendingApprovalsAsync(TenantId));

            await DecideAsync(bed, approval.Id, "user-2", approved: false, "不批");

            var evidence = Assert.Single(accountability.Recorded);
            Assert.False(evidence.Succeeded);
            Assert.Equal("ApprovalRejected", evidence.Code);
            Assert.Equal(approval.Id, evidence.ApprovalId);
        }
        finally
        {
            await bed.DisposeAsync();
        }
    }

    [Fact]
    public async Task Cross_tenant_decision_is_rejected()
    {
        var bed = TestBed.Create(["erp.requisition.draft"],
            policy: new RequireApprovalPolicy("erp.requisition.draft"));
        try
        {
            bed.Model.Handler = _ => ToolCall("erp.requisition.draft", "准备起草请购单");
            var (session, owner) = await StartRunAsync(bed);
            await DriveAsync(bed, session, owner);
            var approval = Assert.Single(await bed.Store.ListPendingApprovalsAsync(TenantId));

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                DecideAsync(bed, approval.Id, "user-2", approved: true, null, tenantId: "tenant-b"));

            Assert.Equal(AgentChatApprovalStatus.Pending,
                (await bed.Store.GetApprovalAsync(approval.Id))!.Status);
        }
        finally
        {
            await bed.DisposeAsync();
        }
    }

    [Fact]
    public async Task Driving_a_waiting_run_again_is_a_no_op()
    {
        var bed = TestBed.Create(["erp.requisition.draft"],
            policy: new RequireApprovalPolicy("erp.requisition.draft"));
        try
        {
            bed.Model.Handler = _ => ToolCall("erp.requisition.draft", "准备起草请购单");
            var (session, owner) = await StartRunAsync(bed);
            await DriveAsync(bed, session, owner);

            await DriveAsync(bed, session, owner);

            Assert.Equal(AgentChatSessionStatus.WaitingApproval,
                (await bed.Store.GetSessionAsync(session.Id))!.Status);
            Assert.Equal(0, bed.Tools.Calls);
        }
        finally
        {
            await bed.DisposeAsync();
        }
    }

    [Fact]
    public async Task Model_budget_exhaustion_fails_the_run()
    {
        var bed = TestBed.Create(["erp.stock.read"], options =>
        {
            options.ModelTokenBudget = 5;
            options.MaxTokensPerRound = 5;
        });
        try
        {
            bed.Model.Handler = _ => ToolCall("erp.stock.read", "我先查库存");
            bed.Tools.Handler = _ => Observation("OK", succeeded: true, """{"available":7}""");
            var (session, owner) = await StartRunAsync(bed, modelTokens: 5);

            await DriveAsync(bed, session, owner);

            var run = await ReadRunAsync(bed, session, owner);
            Assert.Equal(AgentResultKind.Failed, run.Result!.Kind);
            Assert.Equal("ModelBudgetExhausted", run.Result.Code);
            Assert.Equal(AgentChatSessionStatus.Failed, (await bed.Store.GetSessionAsync(session.Id))!.Status);
            Assert.Equal(1, bed.Model.Calls);
        }
        finally
        {
            await bed.DisposeAsync();
        }
    }

    [Fact]
    public async Task Tool_budget_exhaustion_fails_the_run_without_invoking_the_tool()
    {
        var bed = TestBed.Create(["erp.stock.read"]);
        try
        {
            bed.Model.Handler = _ => ToolCall("erp.stock.read", "我先查库存");
            var (session, owner) = await StartRunAsync(bed, toolCalls: 0);

            await DriveAsync(bed, session, owner);

            var run = await ReadRunAsync(bed, session, owner);
            Assert.Equal(AgentResultKind.Failed, run.Result!.Kind);
            Assert.Equal("ToolBudgetExhausted", run.Result.Code);
            Assert.Equal(0, bed.Tools.Calls);
        }
        finally
        {
            await bed.DisposeAsync();
        }
    }

    [Fact]
    public async Task Tool_executor_exception_message_is_not_exposed_in_tool_message()
    {
        var bed = TestBed.Create(["erp.stock.read"]);
        try
        {
            bed.Model.Handler = request => HasToolMessage(request)
                ? Terminal("完成", "Done")
                : ToolCall("erp.stock.read", "我先查库存");
            bed.Tools.Handler = _ => throw new InvalidOperationException("sensitive-connection-string-leak");
            var (session, owner) = await StartRunAsync(bed);

            await DriveAsync(bed, session, owner);

            var messages = await bed.Store.ListMessagesAsync(session.Id);
            var toolMessage = Assert.Single(messages, message => message.Role == AgentChatMessageRole.Tool);
            Assert.Contains("TOOL_EXECUTOR_FAILURE", toolMessage.Content, StringComparison.Ordinal);
            Assert.DoesNotContain("sensitive-connection-string-leak", toolMessage.Content, StringComparison.Ordinal);
        }
        finally
        {
            await bed.DisposeAsync();
        }
    }

    private static bool HasToolMessage(AgentChatModelTurnRequest request)
        => request.Messages.Any(message => message.Role == AgentChatMessageRole.Tool);

    private static AgentChatModelTurn ToolCall(string tool, string text)
        => new(5, new AgentModelDecision(new AgentToolSelection(tool, Json("{}")), null), text);

    private static AgentChatModelTurn Terminal(string text, string code)
        => new(5, new AgentModelDecision(null, new AgentRunResult(AgentResultKind.Returned, code)), text);

    private static AgentToolObservation Observation(string code, bool succeeded, string output)
        => new(code, succeeded, Json(output));

    private static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static async Task<(AgentChatSessionRecord Session, AgentRunOwner Owner)> StartRunAsync(
        TestBed bed, long modelTokens = 100, int toolCalls = 4)
    {
        var now = DateTimeOffset.UtcNow;
        var runId = Guid.NewGuid();
        var session = new AgentChatSessionRecord(
            Guid.NewGuid(), TenantId, OwnerId, "test-agent", "测试会话",
            AgentChatSessionStatus.Running, runId, now, now);
        await bed.Store.CreateSessionAsync(session);
        await bed.Store.AppendMessageAsync(new AgentChatMessageRecord(
            Guid.NewGuid(), session.Id, TenantId, AgentChatMessageRole.User, "查询任务", runId, null, now));
        var tools = bed.Provider.GetRequiredService<IOptions<AgentChatRuntimeOptions>>().Value.Tools;
        var owner = await bed.Coordinator.StartAsync(
            new AgentExecutionKey(TenantId, runId), OwnerId, now.AddMinutes(5),
            new AgentRunAssignment(runId, "test-agent", "查询任务", new AgentBudget(modelTokens, toolCalls),
                [.. tools], []));
        return (session, owner);
    }

    private static async Task DriveAsync(TestBed bed, AgentChatSessionRecord session, AgentRunOwner owner)
    {
        await using var scope = bed.Provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IAgentChatTurnDriver>()
            .DriveAsync(session, owner, CancellationToken.None);
    }

    private static async Task<AgentChatApprovalRecord> DecideAsync(
        TestBed bed, Guid approvalId, string deciderId, bool approved, string? comment,
        string tenantId = TenantId)
    {
        await using var scope = bed.Provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IAgentChatApprovalService>()
            .DecideAsync(approvalId, tenantId, deciderId, approved, comment, CancellationToken.None);
    }

    private static async Task<AgentRunSnapshot> ReadRunAsync(
        TestBed bed, AgentChatSessionRecord session, AgentRunOwner owner)
    {
        var execution = await bed.Executions.FindAsync(
            new AgentExecutionKey(TenantId, session.CurrentRunId!.Value), CancellationToken.None);
        return execution!.Runs[session.CurrentRunId!.Value];
    }

    internal sealed class TestBed : IAsyncDisposable
    {
        private TestBed(ServiceProvider provider, ScriptedModel model, ScriptedTools tools)
        {
            Provider = provider;
            Model = model;
            Tools = tools;
        }

        public ServiceProvider Provider { get; }

        public ScriptedModel Model { get; }

        public ScriptedTools Tools { get; }

        public IAgentChatStore Store => Provider.GetRequiredService<IAgentChatStore>();

        public IAgentExecutionStore Executions => Provider.GetRequiredService<IAgentExecutionStore>();

        public AgentRunCoordinator Coordinator => Provider.GetRequiredService<AgentRunCoordinator>();

        public static TestBed Create(
            string[] tools,
            Action<AgentChatRuntimeOptions>? configure = null,
            IAgentChatApprovalPolicy? policy = null,
            ScriptedMemory? memory = null,
            ScriptedAccountability? accountability = null)
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddCrestPlatformAgentRuntime(options =>
            {
                options.AgentId = "test-agent";
                options.Tools = tools;
                options.ModelTokenBudget = 100;
                options.ToolCallBudget = 4;
                options.MaxRounds = 4;
                options.MaxTokensPerRound = 50;
                configure?.Invoke(options);
            });
            var model = new ScriptedModel();
            var toolExecutor = new ScriptedTools();
            services.AddSingleton<IAgentChatModel>(model);
            services.AddSingleton<IAgentRunToolExecutor>(toolExecutor);
            if (policy is not null)
            {
                services.AddSingleton(policy);
            }

            if (memory is not null)
            {
                services.AddSingleton<IAgentChatMemory>(memory);
            }

            if (accountability is not null)
            {
                services.AddSingleton<IAgentChatAccountability>(accountability);
            }

            return new TestBed(services.BuildServiceProvider(), model, toolExecutor);
        }

        public ValueTask DisposeAsync() => Provider.DisposeAsync();
    }

    internal sealed class ScriptedModel : IAgentChatModel
    {
        public Func<AgentChatModelTurnRequest, AgentChatModelTurn> Handler { get; set; }
            = _ => throw new InvalidOperationException("The scripted model has no handler.");

        public int Calls { get; private set; }

        public ValueTask<AgentChatModelTurn> ExecuteAsync(
            AgentChatModelTurnRequest request, CancellationToken cancellationToken)
        {
            Calls++;
            return ValueTask.FromResult(Handler(request));
        }
    }

    internal sealed class ScriptedTools : IAgentRunToolExecutor
    {
        public Func<AgentToolSelection, AgentToolObservation> Handler { get; set; }
            = _ => throw new InvalidOperationException("The scripted tools have no handler.");

        public int Calls { get; private set; }

        public ValueTask<AgentToolObservation> InvokeAsync(
            AgentRunContext context, Guid operationId, AgentToolSelection selection,
            CancellationToken cancellationToken)
        {
            Calls++;
            return ValueTask.FromResult(Handler(selection));
        }
    }

    internal sealed class RequireApprovalPolicy(string toolName) : IAgentChatApprovalPolicy
    {
        public ValueTask<AgentChatApprovalRequest?> EvaluateAsync(
            AgentChatApprovalEvaluation evaluation, CancellationToken cancellationToken)
            => ValueTask.FromResult<AgentChatApprovalRequest?>(
                evaluation.Selection.Name == toolName
                    ? new AgentChatApprovalRequest("需要审批", $"工具 {toolName} 需要人工审批")
                    : null);
    }

    internal sealed class ScriptedMemory : IAgentChatMemory
    {
        public List<(Guid RunId, AgentRunResult Result, IReadOnlyList<AgentChatMessageRecord> Messages)> Remembered
        { get; } = [];

        public IReadOnlyList<string> RecallLines { get; set; } = [];

        public ValueTask<IReadOnlyList<string>> RecallAsync(
            AgentChatSessionRecord session, string task, CancellationToken cancellationToken)
            => ValueTask.FromResult(RecallLines);

        public ValueTask RememberAsync(
            AgentChatSessionRecord session,
            Guid runId,
            AgentRunResult result,
            IReadOnlyList<AgentChatMessageRecord> messages,
            CancellationToken cancellationToken)
        {
            Remembered.Add((runId, result, messages));
            return ValueTask.CompletedTask;
        }
    }

    internal sealed class ScriptedAccountability : IAgentChatAccountability
    {
        public List<(Guid RunId, string Tool, bool Succeeded, string Code, Guid? ApprovalId)> Recorded
        { get; } = [];

        public ValueTask OnToolExecutedAsync(
            AgentChatSessionRecord session,
            Guid runId,
            int round,
            AgentToolSelection selection,
            AgentToolObservation observation,
            Guid? approvalId,
            CancellationToken cancellationToken)
        {
            Recorded.Add((runId, selection.Name, observation.Succeeded, observation.Code, approvalId));
            return ValueTask.CompletedTask;
        }
    }
}
