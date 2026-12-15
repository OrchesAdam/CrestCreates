import React from 'react';
import {
  AccountBookOutlined,
  ApiOutlined,
  AuditOutlined,
  DashboardOutlined,
  DatabaseOutlined,
  DeploymentUnitOutlined,
  FileSearchOutlined,
  FileTextOutlined,
  InboxOutlined,
  SafetyOutlined,
  SettingOutlined,
  ShoppingCartOutlined,
  TeamOutlined,
  ToolOutlined,
} from '@ant-design/icons';
import type { MenuDataItem } from '@ant-design/pro-components';

export interface ErpMenuItem extends MenuDataItem {
  permission?: string;
  permissionAny?: string[];
  children?: ErpMenuItem[];
}

// 菜单按“用户要做的事”分组而不是按数据表分组：待办审批紧跟工作台，
// 采购与库存、销售与客户、生产制造、协同办公各自成组；平台类配置收进底部两组。
export const menuTree: ErpMenuItem[] = [
  { path: '/dashboard', name: '工作台', icon: <DashboardOutlined /> },
  {
    path: '/approvals',
    name: '待办审批',
    icon: <AuditOutlined />,
    permissionAny: ['HumanTask.Search', 'SalesApproval.Search'],
  },
  {
    path: '/purchase',
    name: '采购与库存',
    icon: <ShoppingCartOutlined />,
    children: [
      { path: '/procurement/requisitions', name: '请购单', permission: 'PurchaseRequisition.Search' },
      { path: '/procurement/orders', name: '采购订单', permission: 'PurchaseOrder.Search' },
      { path: '/procurement/receipts', name: '收货单', permission: 'GoodsReceipt.Search' },
      { path: '/inventory/balances', name: '库存余额', permission: 'StockBalance.Search' },
      { path: '/inventory/transactions', name: '库存流水', permission: 'StockTransaction.Search' },
      { path: '/inventory/transfers', name: '调拨单', permission: 'StockTransfer.Search' },
      { path: '/inventory/counts', name: '盘点单', permission: 'StockCount.Search' },
    ],
  },
  {
    path: '/sell',
    name: '销售与客户',
    icon: <AccountBookOutlined />,
    children: [
      { path: '/sales/orders', name: '销售订单', permission: 'SalesOrder.Search' },
      { path: '/sales/shipments', name: '发货单', permission: 'SalesShipment.Search' },
      { path: '/master-data/customers', name: '客户档案', permission: 'Customer.Search' },
      { path: '/crm/pipeline', name: '销售漏斗', permission: 'CrmLead.Search' },
    ],
  },
  {
    path: '/manufacture',
    name: '生产制造',
    icon: <ToolOutlined />,
    children: [
      { path: '/production/work-orders', name: '生产工单', permission: 'WorkOrder.Search' },
      { path: '/mes/production-orders', name: '生产订单（MES）', permission: 'MesProductionOrder.Search' },
    ],
  },
  {
    path: '/collaboration',
    name: '协同办公',
    icon: <FileTextOutlined />,
    children: [
      { path: '/oa/announcements', name: '公告', permission: 'OaAnnouncement.Search' },
      { path: '/oa/leave', name: '请假', permission: 'OaLeaveRequest.Search' },
      { path: '/oa/expenses', name: '报销', permission: 'OaExpenseClaim.Search' },
    ],
  },
  {
    path: '/master-data',
    name: '基础资料',
    icon: <DatabaseOutlined />,
    children: [
      { path: '/master-data/materials', name: '物料', permission: 'Material.Search' },
      { path: '/master-data/categories', name: '物料分类', permission: 'MaterialCategory.Search' },
      { path: '/master-data/units', name: '计量单位', permission: 'UnitOfMeasure.Search' },
      { path: '/master-data/warehouses', name: '仓库与库位', permission: 'Warehouse.Search' },
      { path: '/master-data/suppliers', name: '供应商', permission: 'Supplier.Search' },
      { path: '/master-data/boms', name: 'BOM', permission: 'Bom.Search' },
    ],
  },
  {
    path: '/finance',
    name: '财务往来',
    icon: <FileSearchOutlined />,
    children: [
      { path: '/finance/ledger', name: '往来台账', permission: 'ArApLedger.Search' },
    ],
  },
  {
    path: '/org',
    name: '组织与权限',
    icon: <SafetyOutlined />,
    children: [
      { path: '/system/users', name: '用户管理', permission: 'IdentityManagement.Users.Read' },
      { path: '/system/roles', name: '角色管理', permission: 'IdentityManagement.Users.Read' },
      { path: '/system/permissions', name: '权限授予', permission: 'PermissionManagement.Read' },
      { path: '/system/organization', name: '组织架构', permission: 'OrganizationManagement.Read' },
      { path: '/system/tenants', name: '租户管理', permission: 'TenantManagement.View' },
    ],
  },
  {
    path: '/platform',
    name: '平台设置',
    icon: <SettingOutlined />,
    children: [
      { path: '/system/settings', name: '参数设置', permission: 'SettingManagement.Read' },
      { path: '/system/features', name: '功能开关', permission: 'FeatureManagement.Read' },
      { path: '/system/audit', name: '审计日志', permission: 'AuditLogging.Read' },
      { path: '/system/jobs', name: '定时任务', permission: 'Scheduling.Jobs' },
      { path: '/integration/mes', name: 'MES 接入', permission: 'ErpIntegration.Mes' },
      { path: '/integration/crm', name: 'CRM 接入', permission: 'ErpIntegration.Crm' },
    ],
  },
];

export function filterMenu(items: ErpMenuItem[], hasPermission: (p: string) => boolean): ErpMenuItem[] {
  return items
    .map((item) => {
      if (item.children) {
        const children = filterMenu(item.children, hasPermission);
        if (children.length === 0) return null;
        return { ...item, children };
      }
      if (item.permission && !hasPermission(item.permission)) return null;
      if (item.permissionAny && !item.permissionAny.some(hasPermission)) return null;
      return item;
    })
    .filter((item): item is ErpMenuItem => item !== null);
}
