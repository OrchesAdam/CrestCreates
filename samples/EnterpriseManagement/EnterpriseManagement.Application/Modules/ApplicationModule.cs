using CrestCreates.Authorization;
using CrestCreates.Domain.Shared.Attributes;
using CrestCreates.EventBus.Abstractions;
using CrestCreates.Modularity;
using EnterpriseManagement.Application.Approval;
using EnterpriseManagement.Application.Authorization;
using EnterpriseManagement.Application.Contracts.Events;
using EnterpriseManagement.Application.Contracts.Interfaces;
using EnterpriseManagement.Application.Contracts.Modules;
using EnterpriseManagement.Application.Events;
using EnterpriseManagement.Application.Services;
using Microsoft.Extensions.DependencyInjection;

namespace EnterpriseManagement.Application.Modules;

[CrestModule(typeof(ApplicationContractsModule), Order = -100)]
public class ApplicationModule : ModuleBase
{
    public override void OnConfigureServices(IServiceCollection services)
    {
        services.AddPermissionDefinitionProvider<ErpPermissionDefinitionProvider>();
        services.AddPermissionDefinitionProvider<MesPermissionDefinitionProvider>();
        services.AddPermissionDefinitionProvider<CrmPermissionDefinitionProvider>();
        services.AddPermissionDefinitionProvider<OaPermissionDefinitionProvider>();
        services.AddScoped<IMesProductionOrderAppService, MesProductionOrderAppService>();
        services.AddScoped<IMesWorkOrderAppService, MesWorkOrderAppService>();
        services.AddScoped<ICrmPipelineAppService, CrmPipelineAppService>();
        services.AddScoped<ICrmSalesAppService, CrmSalesAppService>();
        services.AddScoped<ICrmCustomer360AppService, CrmCustomer360AppService>();
        services.AddScoped<IOaAnnouncementAppService, OaAnnouncementAppService>();
        services.AddScoped<IOaLeaveRequestAppService, OaLeaveRequestAppService>();
        services.AddScoped<IOaExpenseClaimAppService, OaExpenseClaimAppService>();
        services.AddScoped<OaApprovalOrchestrator>();
        services.AddScoped<ErpAgentApprovalOrchestrator>();
        services.AddScoped<IMaterialAppService, MaterialAppService>();
        services.AddScoped<IMaterialCategoryAppService, MaterialCategoryAppService>();
        services.AddScoped<IUnitOfMeasureAppService, UnitOfMeasureAppService>();
        services.AddScoped<IWarehouseAppService, WarehouseAppService>();
        services.AddScoped<IStorageLocationAppService, StorageLocationAppService>();
        services.AddScoped<ISupplierAppService, SupplierAppService>();
        services.AddScoped<CustomerAppService>();
        services.AddScoped<ICustomerAppService>(sp => sp.GetRequiredService<CustomerAppService>());
        services.AddScoped<IBomAppService, BomAppService>();

        // P1 procurement + inventory + approval center.
        services.AddScoped<IPurchaseRequisitionAppService, PurchaseRequisitionAppService>();
        services.AddScoped<IPurchaseOrderAppService, PurchaseOrderAppService>();
        services.AddScoped<IGoodsReceiptAppService, GoodsReceiptAppService>();
        services.AddScoped<IStockBalanceAppService, StockBalanceAppService>();
        services.AddScoped<IStockTransactionAppService, StockTransactionAppService>();
        services.AddScoped<IStockTransferAppService, StockTransferAppService>();
        services.AddScoped<IStockCountAppService, StockCountAppService>();
        services.AddScoped<IApprovalCenterAppService, ApprovalCenterAppService>();

        services.AddScoped<ISalesOrderAppService, SalesOrderAppService>();
        services.AddScoped<ISalesShipmentAppService, SalesShipmentAppService>();
        services.AddScoped<ISalesApprovalAppService, SalesApprovalAppService>();
        services.AddScoped<IWorkOrderAppService, WorkOrderAppService>();
        services.AddScoped<IArApLedgerAppService, ArApLedgerAppService>();
        services.AddScoped<IDashboardAppService, DashboardAppService>();
        services.AddScoped<ErpSalesApprovalOrchestrator>();

        services.AddResourceAuthorizationDefinitionProvider<ErpResourceAuthorizationDefinitionProvider>();
        services.AddResourceAuthorizationPolicy<SalesOrderCreditPolicy>();
        services.AddScoped<SalesOrderCreditAttributeProvider>();

        services.AddScoped<ErpRequisitionApprovalOrchestrator>();
        services.AddScoped<StockPostedEventPublisher>();
        services.AddScoped<ILocalEventHandler<StockChanged>, StockChangedNotificationHandler>();
    }
}