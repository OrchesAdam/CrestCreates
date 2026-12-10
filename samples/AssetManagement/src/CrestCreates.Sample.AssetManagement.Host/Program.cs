using CrestCreates.AspNetCore.Authorization;
using CrestCreates.AuditLogging.Middlewares;
using CrestCreates.DynamicApi;
using CrestCreates.OpenApi;
using CrestCreates.Sample.AssetManagement.Host;
using CrestCreates.Sample.AssetManagement.Host.ProductionRelease;

var goldenScenario = args.Contains("--golden-scenario", StringComparer.Ordinal);
var candidateProfile = args.Contains("--golden-scenario-profile=asset-v2-candidate", StringComparer.Ordinal);
if (candidateProfile && !goldenScenario)
    throw new InvalidOperationException("The Asset v2 candidate profile is only valid with --golden-scenario.");
var candidateGoldenScenario = goldenScenario && candidateProfile;
var evolutionScenario = args.Contains("--evolve-asset", StringComparer.Ordinal);
if (evolutionScenario && goldenScenario)
    throw new InvalidOperationException("The production evolution operator cannot be combined with a golden scenario.");
var builder = WebApplication.CreateBuilder(args);
if (goldenScenario)
    builder.WebHost.UseUrls("http://127.0.0.1:0");

// P5 D3/D4: palorm 模式同时接受命令行 profile 与宿主配置（测试宿主经配置开启）。
var palormArgProfile = args.Contains("--golden-scenario-profile=palorm", StringComparer.Ordinal);
if (palormArgProfile && !goldenScenario)
    throw new InvalidOperationException("The palorm profile is only valid with --golden-scenario.");
var palormProfile = palormArgProfile
    || string.Equals(builder.Configuration["AssetManagement:GoldenScenarioProfile"], "palorm", StringComparison.OrdinalIgnoreCase);

// The host module owns composition; this entry point keeps arguments, activation and the pipeline.
var host = new AssetHostModule(builder.Configuration, goldenScenario, candidateGoldenScenario, evolutionScenario, palormProfile);
host.OnConfigureServices(builder.Services);

var app = builder.Build();
await host.OnApplicationInitializationAsync(app);

if (evolutionScenario)
{
    var tenantId = Option("--tenant") ?? throw new InvalidOperationException("--tenant is required for production evolution.");
    var intent = Option("--intent") ?? throw new InvalidOperationException("--intent is required for production evolution.");
    var approverId = Option("--approver") ?? throw new InvalidOperationException("--approver is required for production evolution.");
    var receiptPath = Option("--receipt-out") ?? throw new InvalidOperationException("--receipt-out is required for production evolution.");
    await app.StartAsync();
    try
    {
        var proposal = await AssetProductionEvolutionOperator.ProposeAsync(app.Services, tenantId, intent);
        Console.WriteLine($"Pending activation request: {proposal.RequestId}");
        Console.WriteLine($"Human review task: {proposal.ReviewTaskId}");
        Console.Write($"Type 'APPROVE {approverId}' to approve as {approverId}: ");
        if (!string.Equals(Console.ReadLine(), $"APPROVE {approverId}", StringComparison.Ordinal))
        {
            Console.Error.WriteLine("Approval was not provided; no activation or receipt was produced.");
            return 2;
        }

        var receipt = await AssetProductionEvolutionOperator.ApproveAsync(
            app.Services, tenantId, proposal.RequestId, proposal.ReviewTaskId, approverId);
        await File.WriteAllTextAsync(receiptPath, receipt);
        Console.WriteLine($"Asset production evolution receipt: {Path.GetFullPath(receiptPath)}");
    }
    finally
    {
        await app.StopAsync();
    }

    return 0;
}

app.UseAccountabilityHttpTerminalObserver();
app.UseAuthentication();
app.UseExecutionFrame();
app.UseAuthorization();
app.UseAccountabilityHttpOperationScope();
app.MapCrestCapabilityEndpoints();
app.MapCrestOpenApi();

if (palormProfile)
{
    // P5 金链探针：健康检查随 palorm 模式注册；写入探针仅在显式测试宿主模式注册
    // （专用开关，独立于 palorm profile），普通 palorm 宿主不暴露任何测试写入入口。
    var p5TestHost = string.Equals(
            Environment.GetEnvironmentVariable("ASSET_MANAGEMENT_P5_TEST_HOST"), "1", StringComparison.Ordinal)
        || string.Equals(builder.Configuration["AssetManagement:P5TestHost"], "1", StringComparison.Ordinal);
    app.MapGet("/api/p5/health", () => Results.Text("ok"));
    if (p5TestHost)
    {
        // 同请求业务行 + Outbox；崩溃 seam 头由测试宿主启用，且在任何业务写入前完成准入。
        app.MapPost("/api/p5/asset-record-change", async (string code, string name, HttpContext context) =>
        {
            var recorder = context.RequestServices.GetRequiredService<AssetRecordChangeRecorder>();
            var seam = context.Request.Headers["X-P5-Crash-Seam"].ToString();
            var outcome = await recorder.RecordAsync(
                code, name, string.IsNullOrWhiteSpace(seam) ? null : seam, context.RequestAborted);
            return Results.Text($"{outcome.EntryId:N} {outcome.MessageId}");
        });
    }
}

if (goldenScenario)
{
    await app.StartAsync();
    try { return palormProfile
        ? await AssetPalormGoldenScenario.RunAsync(app)
        : candidateGoldenScenario
            ? await AssetGoldenScenario.RunCandidateV2Async(app)
            : await AssetGoldenScenario.RunAsync(app); }
    finally { await app.StopAsync(); }
}

await app.RunAsync();
return 0;

string? Option(string name)
{
    var prefix = name + "=";
    var value = args.FirstOrDefault(argument => argument.StartsWith(prefix, StringComparison.Ordinal))?[prefix.Length..];
    if (!string.IsNullOrWhiteSpace(value))
        return value;
    var index = Array.IndexOf(args, name);
    return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
}

public partial class Program;
