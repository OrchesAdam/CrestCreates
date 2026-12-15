using System.Linq;
using CrestCreates.Accountability.Abstractions.Sinks;
using CrestCreates.EventBus.Local;
using CrestCreates.Form;
using CrestCreates.Form.Abstractions;
using CrestCreates.HumanTask;
using CrestCreates.HumanTask.Abstractions;
using CrestCreates.Metadata;
using CrestCreates.Metadata.Abstractions;
using CrestCreates.Metadata.Bootstrap;
using CrestCreates.Metadata.Registry;
using CrestCreates.Runtime.Delivery;
using CrestCreates.Runtime.Delivery.Abstractions.Handlers;
using CrestCreates.Runtime.Persistence;
using CrestCreates.Runtime.Persistence.Abstractions.State;
using CrestCreates.Runtime.Persistence.PostgreSql;
using CrestCreates.Schema;
using CrestCreates.Schema.Abstractions;
using CrestCreates.Workflow;
using CrestCreates.Workflow.Abstractions;
using EnterpriseManagement.Application.Approval;
using EnterpriseManagement.Application.Contracts.Events;
using EnterpriseManagement.Domain.Shared.Constants;
using EnterpriseManagement.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace EnterpriseManagement.Web.Approval;

/// <summary>
/// Wires the formal Workflow + HumanTask + Outbox runtime (PG, same database / dedicated schema)
/// for the ERP approval chain. Called from the host Program where the configuration is available.
/// </summary>
public static class ErpRuntimeRegistration
{
    public static IServiceCollection AddErpApprovalRuntime(this IServiceCollection services, IConfiguration configuration)
    {
        var schemaRegistry = new SchemaRegistry(new RegistryValidationEngine<SchemaDescriptor>([]));
        schemaRegistry.Build([new ErpDescriptorProvider<SchemaDescriptor>(ErpDescriptorCatalog.Schemas)]);
        var humanTaskRegistry = new HumanTaskRegistry(new RegistryValidationEngine<HumanTaskDescriptor>([]));
        humanTaskRegistry.Build([new ErpDescriptorProvider<HumanTaskDescriptor>(
            [
                ErpDescriptorCatalog.ApprovalHumanTask, ErpDescriptorCatalog.SalesApprovalHumanTask,
                ErpDescriptorCatalog.OaApprovalHumanTask, ErpDescriptorCatalog.AgentApprovalHumanTask
            ])]);
        var workflowRegistry = new WorkflowRegistry(new RegistryValidationEngine<WorkflowDescriptor>([]));
        workflowRegistry.Build([new ErpDescriptorProvider<WorkflowDescriptor>(
            [
                ErpDescriptorCatalog.ApprovalWorkflow, ErpDescriptorCatalog.SalesApprovalWorkflow,
                ErpDescriptorCatalog.OaApprovalWorkflow, ErpDescriptorCatalog.AgentApprovalWorkflow
            ])]);
        var formRegistry = new FormRegistry(new RegistryValidationEngine<FormDescriptor>([]));
        formRegistry.Build([new ErpDescriptorProvider<FormDescriptor>(
            [
                ErpDescriptorCatalog.ApprovalForm, ErpDescriptorCatalog.SalesApprovalForm,
                ErpDescriptorCatalog.OaApprovalForm, ErpDescriptorCatalog.AgentApprovalForm
            ])]);

        services.AddDescriptorStableHash();
        services.AddRuntimePersistence();
        services.AddSingleton<IRuntimeStateContractContributor, ErpRuntimeStateContractContributor>();

        var runtimeConnectionString = configuration["Erp:Runtime:ConnectionString"]
                                      ?? configuration.GetConnectionString("Default")
                                      ?? throw new InvalidOperationException("Erp runtime requires a PostgreSQL connection string.");
        services.AddCrestCreatesPostgreSqlRuntimePersistence(new PostgreSqlRuntimePersistenceOptions
        {
            ConnectionString = runtimeConnectionString,
            Schema = configuration["Erp:Runtime:Schema"] ?? "crest_erp_runtime",
            ApplyMigrations = true
        });
        services.AddCrestCreatesPostgreSqlControlPlaneAndReferenceDataPersistence();
        services.Remove(services.Single(descriptor => descriptor.ServiceType == typeof(IAuditSink)
            && descriptor.ImplementationType == typeof(PostgreSqlAuditSink)));
        services.AddSingleton<PostgreSqlAuditSink>();
        services.AddSingleton<IAuditSink, ErpHttpAuditSink>();
        services.AddRuntimeDelivery();

        services.AddSingleton<ISchemaRegistry>(schemaRegistry);
        services.AddSingleton<IHumanTaskRegistry>(humanTaskRegistry);
        services.AddSingleton<IWorkflowRegistry>(workflowRegistry);
        services.AddSingleton<IFormRegistry>(formRegistry);
        services.AddSingleton<IHumanTaskAssigneeResolver, ErpHumanTaskAssigneeResolver>();

        services.AddFormKernel();
        services.AddHumanTaskRuntime();
        services.AddWorkflowEngine();

        // Requisition approval decision: the HumanTask completion is durably owed to the
        // decision consumer, which is the sole requisition write-back path.
        services.AddHumanTaskCompletionObligation(
            ErpContractIds.RequisitionApprovalHumanTask, 1, ErpRequisitionDecisionConsumer.ConsumerIdValue);
        services.AddOutboxRequiredConsumer<HumanTaskCompletedEvent, ErpRequisitionDecisionConsumer>(
            ErpContractIds.RequisitionDecisionConsumerId);

        services.AddHumanTaskCompletionObligation(
            ErpContractIds.SalesApprovalHumanTask, 1, ErpSalesOrderDecisionConsumer.ConsumerIdValue);
        services.AddOutboxRequiredConsumer<HumanTaskCompletedEvent, ErpSalesOrderDecisionConsumer>(
            ErpContractIds.SalesDecisionConsumerId);

        // OA approval decision: leave/expense write-back happens only in the OA consumer.
        services.AddHumanTaskCompletionObligation(
            ErpContractIds.OaApprovalHumanTask, 1, OaApprovalDecisionConsumer.ConsumerIdValue);
        services.AddOutboxRequiredConsumer<HumanTaskCompletedEvent, OaApprovalDecisionConsumer>(
            ErpContractIds.OaDecisionConsumerId);

        // Agent tool approval: the completion only carries the approval identity; the consumer
        // resumes the suspended agent run through the framework approval service.
        services.AddHumanTaskCompletionObligation(
            ErpContractIds.AgentApprovalHumanTask, 1, ErpAgentApprovalDecisionConsumer.ConsumerIdValue);
        services.AddOutboxRequiredConsumer<HumanTaskCompletedEvent, ErpAgentApprovalDecisionConsumer>(
            ErpContractIds.AgentDecisionConsumerId);

        services.AddCrestLocalEventDispatch(builder => builder.Declare<StockChanged>());

        services.AddSingleton<IDescriptorLookup>(new ErpDescriptorLookup(
            ErpDescriptorCatalog.Schemas.Cast<IDescriptor>()
                .Append(ErpDescriptorCatalog.ApprovalForm)
                .Append(ErpDescriptorCatalog.SalesApprovalForm)
                .Append(ErpDescriptorCatalog.OaApprovalForm)
                .Append(ErpDescriptorCatalog.AgentApprovalForm)
                .Append(ErpDescriptorCatalog.ApprovalHumanTask)
                .Append(ErpDescriptorCatalog.SalesApprovalHumanTask)
                .Append(ErpDescriptorCatalog.OaApprovalHumanTask)
                .Append(ErpDescriptorCatalog.AgentApprovalHumanTask)
                .Append(ErpDescriptorCatalog.ApprovalWorkflow)
                .Append(ErpDescriptorCatalog.SalesApprovalWorkflow)
                .Append(ErpDescriptorCatalog.OaApprovalWorkflow)
                .Append(ErpDescriptorCatalog.AgentApprovalWorkflow)));

        return services;
    }
}