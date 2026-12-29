using CrestCreates.Domain.Shared.Attributes;
using EnterpriseManagement.Application.Contracts.Interfaces;

namespace EnterpriseManagement.Web.Projections;

[CapabilityCompatibilityProjection(
    ContractType = typeof(IApprovalCenterAppService),
    RegistrationMode = HttpProjectionRegistrationMode.ExplicitHost,
    RoutePrefix = "api/approval-center",
    CapabilityIdPrefix = "compat.appservice.approval-center")]
public static class ApprovalCenterHttpProjectionAnchor;

[CapabilityCompatibilityProjection(
    ContractType = typeof(IArApLedgerAppService),
    RegistrationMode = HttpProjectionRegistrationMode.ExplicitHost,
    RoutePrefix = "api/arap-ledger",
    CapabilityIdPrefix = "compat.appservice.arap-ledger")]
public static class ArApLedgerHttpProjectionAnchor;

[CapabilityCompatibilityProjection(
    ContractType = typeof(IBomAppService),
    RegistrationMode = HttpProjectionRegistrationMode.ExplicitHost,
    RoutePrefix = "api/bom",
    CapabilityIdPrefix = "compat.appservice.bom")]
public static class BomHttpProjectionAnchor;

[CapabilityCompatibilityProjection(
    ContractType = typeof(ICrmCustomer360AppService),
    RegistrationMode = HttpProjectionRegistrationMode.ExplicitHost,
    RoutePrefix = "api/crm-customer360",
    CapabilityIdPrefix = "compat.appservice.crm-customer360")]
public static class CrmCustomer360HttpProjectionAnchor;

[CapabilityCompatibilityProjection(
    ContractType = typeof(ICrmPipelineAppService),
    RegistrationMode = HttpProjectionRegistrationMode.ExplicitHost,
    RoutePrefix = "api/crm-pipeline",
    CapabilityIdPrefix = "compat.appservice.crm-pipeline")]
public static class CrmPipelineHttpProjectionAnchor;

[CapabilityCompatibilityProjection(
    ContractType = typeof(ICrmSalesAppService),
    RegistrationMode = HttpProjectionRegistrationMode.ExplicitHost,
    RoutePrefix = "api/crm-sales",
    CapabilityIdPrefix = "compat.appservice.crm-sales")]
public static class CrmSalesHttpProjectionAnchor;

[CapabilityCompatibilityProjection(
    ContractType = typeof(ICustomerAppService),
    RegistrationMode = HttpProjectionRegistrationMode.ExplicitHost,
    RoutePrefix = "api/customer",
    CapabilityIdPrefix = "compat.appservice.customer")]
public static class CustomerHttpProjectionAnchor;

[CapabilityCompatibilityProjection(
    ContractType = typeof(IDashboardAppService),
    RegistrationMode = HttpProjectionRegistrationMode.ExplicitHost,
    RoutePrefix = "api/dashboard",
    CapabilityIdPrefix = "compat.appservice.dashboard")]
public static class DashboardHttpProjectionAnchor;

[CapabilityCompatibilityProjection(
    ContractType = typeof(IGoodsReceiptAppService),
    RegistrationMode = HttpProjectionRegistrationMode.ExplicitHost,
    RoutePrefix = "api/goods-receipts",
    CapabilityIdPrefix = "compat.appservice.goods-receipts")]
public static class GoodsReceiptHttpProjectionAnchor;

[CapabilityCompatibilityProjection(
    ContractType = typeof(IMaterialAppService),
    RegistrationMode = HttpProjectionRegistrationMode.ExplicitHost,
    RoutePrefix = "api/material",
    CapabilityIdPrefix = "compat.appservice.material")]
public static class MaterialHttpProjectionAnchor;

[CapabilityCompatibilityProjection(
    ContractType = typeof(IMaterialCategoryAppService),
    RegistrationMode = HttpProjectionRegistrationMode.ExplicitHost,
    RoutePrefix = "api/material-category",
    CapabilityIdPrefix = "compat.appservice.material-category")]
public static class MaterialCategoryHttpProjectionAnchor;

[CapabilityCompatibilityProjection(
    ContractType = typeof(IMesProductionOrderAppService),
    RegistrationMode = HttpProjectionRegistrationMode.ExplicitHost,
    RoutePrefix = "api/mes-production-orders",
    CapabilityIdPrefix = "compat.appservice.mes-production-orders")]
public static class MesProductionOrderHttpProjectionAnchor;

[CapabilityCompatibilityProjection(
    ContractType = typeof(IMesWorkOrderAppService),
    RegistrationMode = HttpProjectionRegistrationMode.ExplicitHost,
    RoutePrefix = "api/mes-work-orders",
    CapabilityIdPrefix = "compat.appservice.mes-work-orders")]
public static class MesWorkOrderHttpProjectionAnchor;

[CapabilityCompatibilityProjection(
    ContractType = typeof(IOaAnnouncementAppService),
    RegistrationMode = HttpProjectionRegistrationMode.ExplicitHost,
    RoutePrefix = "api/oa-announcements",
    CapabilityIdPrefix = "compat.appservice.oa-announcements")]
public static class OaAnnouncementHttpProjectionAnchor;

[CapabilityCompatibilityProjection(
    ContractType = typeof(IOaLeaveRequestAppService),
    RegistrationMode = HttpProjectionRegistrationMode.ExplicitHost,
    RoutePrefix = "api/oa-leave-requests",
    CapabilityIdPrefix = "compat.appservice.oa-leave-requests")]
public static class OaLeaveRequestHttpProjectionAnchor;

[CapabilityCompatibilityProjection(
    ContractType = typeof(IOaExpenseClaimAppService),
    RegistrationMode = HttpProjectionRegistrationMode.ExplicitHost,
    RoutePrefix = "api/oa-expenses",
    CapabilityIdPrefix = "compat.appservice.oa-expenses")]
public static class OaExpenseClaimHttpProjectionAnchor;

[CapabilityCompatibilityProjection(
    ContractType = typeof(IPurchaseOrderAppService),
    RegistrationMode = HttpProjectionRegistrationMode.ExplicitHost,
    RoutePrefix = "api/purchase-orders",
    CapabilityIdPrefix = "compat.appservice.purchase-orders")]
public static class PurchaseOrderHttpProjectionAnchor;

[CapabilityCompatibilityProjection(
    ContractType = typeof(IPurchaseRequisitionAppService),
    RegistrationMode = HttpProjectionRegistrationMode.ExplicitHost,
    RoutePrefix = "api/purchase-requisitions",
    CapabilityIdPrefix = "compat.appservice.purchase-requisitions")]
public static class PurchaseRequisitionHttpProjectionAnchor;

[CapabilityCompatibilityProjection(
    ContractType = typeof(ISalesApprovalAppService),
    RegistrationMode = HttpProjectionRegistrationMode.ExplicitHost,
    RoutePrefix = "api/sales-approval",
    CapabilityIdPrefix = "compat.appservice.sales-approval")]
public static class SalesApprovalHttpProjectionAnchor;

[CapabilityCompatibilityProjection(
    ContractType = typeof(ISalesOrderAppService),
    RegistrationMode = HttpProjectionRegistrationMode.ExplicitHost,
    RoutePrefix = "api/sales-orders",
    CapabilityIdPrefix = "compat.appservice.sales-orders")]
public static class SalesOrderHttpProjectionAnchor;

[CapabilityCompatibilityProjection(
    ContractType = typeof(ISalesShipmentAppService),
    RegistrationMode = HttpProjectionRegistrationMode.ExplicitHost,
    RoutePrefix = "api/sales-shipments",
    CapabilityIdPrefix = "compat.appservice.sales-shipments")]
public static class SalesShipmentHttpProjectionAnchor;

[CapabilityCompatibilityProjection(
    ContractType = typeof(IStockBalanceAppService),
    RegistrationMode = HttpProjectionRegistrationMode.ExplicitHost,
    RoutePrefix = "api/stock-balances",
    CapabilityIdPrefix = "compat.appservice.stock-balances")]
public static class StockBalanceHttpProjectionAnchor;

[CapabilityCompatibilityProjection(
    ContractType = typeof(IStockCountAppService),
    RegistrationMode = HttpProjectionRegistrationMode.ExplicitHost,
    RoutePrefix = "api/stock-counts",
    CapabilityIdPrefix = "compat.appservice.stock-counts")]
public static class StockCountHttpProjectionAnchor;

[CapabilityCompatibilityProjection(
    ContractType = typeof(IStockTransactionAppService),
    RegistrationMode = HttpProjectionRegistrationMode.ExplicitHost,
    RoutePrefix = "api/stock-transactions",
    CapabilityIdPrefix = "compat.appservice.stock-transactions")]
public static class StockTransactionHttpProjectionAnchor;

[CapabilityCompatibilityProjection(
    ContractType = typeof(IStockTransferAppService),
    RegistrationMode = HttpProjectionRegistrationMode.ExplicitHost,
    RoutePrefix = "api/stock-transfers",
    CapabilityIdPrefix = "compat.appservice.stock-transfers")]
public static class StockTransferHttpProjectionAnchor;

[CapabilityCompatibilityProjection(
    ContractType = typeof(IStorageLocationAppService),
    RegistrationMode = HttpProjectionRegistrationMode.ExplicitHost,
    RoutePrefix = "api/storage-location",
    CapabilityIdPrefix = "compat.appservice.storage-location")]
public static class StorageLocationHttpProjectionAnchor;

[CapabilityCompatibilityProjection(
    ContractType = typeof(ISupplierAppService),
    RegistrationMode = HttpProjectionRegistrationMode.ExplicitHost,
    RoutePrefix = "api/supplier",
    CapabilityIdPrefix = "compat.appservice.supplier")]
public static class SupplierHttpProjectionAnchor;

[CapabilityCompatibilityProjection(
    ContractType = typeof(IUnitOfMeasureAppService),
    RegistrationMode = HttpProjectionRegistrationMode.ExplicitHost,
    RoutePrefix = "api/unit-of-measure",
    CapabilityIdPrefix = "compat.appservice.unit-of-measure")]
public static class UnitOfMeasureHttpProjectionAnchor;

[CapabilityCompatibilityProjection(
    ContractType = typeof(IWarehouseAppService),
    RegistrationMode = HttpProjectionRegistrationMode.ExplicitHost,
    RoutePrefix = "api/warehouse",
    CapabilityIdPrefix = "compat.appservice.warehouse")]
public static class WarehouseHttpProjectionAnchor;

[CapabilityCompatibilityProjection(
    ContractType = typeof(IWorkOrderAppService),
    RegistrationMode = HttpProjectionRegistrationMode.ExplicitHost,
    RoutePrefix = "api/work-orders",
    CapabilityIdPrefix = "compat.appservice.work-orders")]
public static class WorkOrderHttpProjectionAnchor;
