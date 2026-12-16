import { useEffect, useState } from 'react';
import { api, extractError, unwrap } from '../api/client';
import { useAuth } from '../auth/AuthContext';

export interface Master {
  id: string;
  code: string;
  name: string;
}
export interface Material extends Master {
  safetyStock: number;
  baseUnitId: string;
}
export interface Balance {
  id: string;
  materialId: string;
  warehouseId: string;
  storageLocationId: string;
  quantity: number;
}
export interface Line {
  materialId: string;
  quantity: number;
  receivedQuantity?: number;
  shippedQuantity?: number;
  warehouseId?: string;
  storageLocationId?: string;
  unitPrice: number;
}
export interface Document {
  id: string;
  number: string;
  status: string;
  creationTime: string;
  lines: Line[];
  totalAmount: number;
  customerId?: string;
  requesterId?: string;
  sourceSalesOrderId?: string;
  salesOrderId?: string;
  requisitionId?: string;
  materialId?: string;
  quantity?: number;
  reports?: { reportedQuantity: number }[];
}
export interface Task {
  humanTaskId: string;
  taskType?: string;
  requisitionNumber?: string;
  documentTitle?: string;
  salesOrderNumber?: string;
  requesterId?: string;
  requesterName?: string;
  createdAt: string;
  amount?: number;
}
interface Resources {
  materials: Material[];
  stock: Balance[];
  purchases: Document[];
  requests: Document[];
  sales: Document[];
  work: Document[];
  shipments: Document[];
  customers: Master[];
  suppliers: Master[];
  warehouses: Master[];
  locations: Master[];
  units: Master[];
  tasks: Task[];
  salesTasks: Task[];
  ledger: {
    id: string;
    sourceDocId: string;
    direction: string;
    amount: number;
    settledAmount: number;
    dueDate: string;
  }[];
  summary: {
    monthlyPurchaseAmount: number;
    monthlySalesAmount: number;
    outstandingReceivableAmount: number;
    outstandingPayableAmount: number;
  };
}
type Key = keyof Resources;
const sources: Record<Key, [string, string, string]> = {
  materials: ['Material.Search', 'material/all', '物料'],
  units: ['UnitOfMeasure.Search', 'unit-of-measure/all', '单位'],
  stock: ['StockBalance.Search', 'stock-balances/all', '库存'],
  purchases: ['PurchaseOrder.Search', 'purchase-orders/all', '采购订单'],
  requests: ['PurchaseRequisition.Search', 'purchase-requisitions/all', '请购'],
  sales: ['SalesOrder.Search', 'sales-orders/all', '销售订单'],
  work: ['WorkOrder.Search', 'work-orders/all', '生产工单'],
  shipments: ['SalesShipment.Search', 'sales-shipments/all', '发货单'],
  customers: ['Customer.Search', 'customer/all', '客户'],
  suppliers: ['Supplier.Search', 'supplier/all', '供应商'],
  warehouses: ['Warehouse.Search', 'warehouse/all', '仓库'],
  locations: ['StorageLocation.Search', 'storage-location/all', '库位'],
  tasks: ['HumanTask.Search', 'approval-center/tasks', '审批'],
  salesTasks: ['SalesApproval.Search', 'sales-approval/tasks', '销售审批'],
  ledger: ['ArApLedger.Search', 'arap-ledger/all', '往来台账'],
  summary: ['Dashboard.Get', 'dashboard/summary', '经营数据'],
};

export function useResources(keys: readonly Key[]) {
  const { hasPermission, tenantId, userId } = useAuth();
  const [version, setVersion] = useState(0);
  const [result, setResult] = useState<{ data: Partial<Resources>; errors: string[] }>();
  useEffect(() => {
    const controller = new AbortController();
    setResult(undefined);
    const data: Partial<Resources> = {};
    const errors: string[] = [];
    async function load<K extends Key>(key: K) {
      const [permission, path, label] = sources[key];
      if (!hasPermission(permission)) return;
      try {
        const response = await api.get('/api/' + path, { signal: controller.signal });
        const value = unwrap<Resources[K]>(response.data);
        if (!value || (key !== 'summary' && !Array.isArray(value))) throw new Error('数据格式异常');
        data[key] = value;
      } catch (e) {
        errors.push(label + ' · ' + extractError(e));
      }
    }
    void Promise.all(keys.map(load)).then(() => {
      if (!controller.signal.aborted) setResult({ data, errors });
    });
    return () => controller.abort();
  }, [keys, userId, tenantId, hasPermission, version]);
  return {
    data: result?.data ?? {},
    loading: !result,
    errors: result?.errors ?? [],
    refresh: () => setVersion((v) => v + 1),
  };
}

export const qty = (v: number) => Number(v.toFixed(4));
export const money = (v: number) => v.toLocaleString('zh-CN', { style: 'currency', currency: 'CNY' });
export const named = (items: Master[] | undefined, id?: string) => {
  const item = items?.find((i) => i.id === id);
  return item ? item.code + ' - ' + item.name : id || '—';
};
export const awaiting = (order: Document) => ['Confirmed', 'PartiallyReceived'].includes(order.status);
export const activeSale = (order: Document) => ['Approved', 'PartiallyShipped'].includes(order.status);
export const outstanding = (order: Document) =>
  qty(order.lines.reduce((n, l) => n + l.quantity - (l.shippedQuantity ?? 0), 0));

export function plan(data: Partial<Resources>) {
  const stock = new Map<string, number>();
  for (const b of data.stock ?? []) stock.set(b.materialId, qty((stock.get(b.materialId) ?? 0) + b.quantity));
  const inbound = new Map<string, number>();
  const open = new Map<string, Document[]>();
  for (const order of data.purchases?.filter(awaiting) ?? []) {
    for (const line of order.lines) {
      const remaining = Math.max(0, line.quantity - (line.receivedQuantity ?? 0));
      inbound.set(line.materialId, qty((inbound.get(line.materialId) ?? 0) + remaining));
    }
  }
  for (const doc of [...(data.requests ?? []), ...(data.purchases ?? []).filter((o) => o.status === 'Draft')]) {
    if (!['Draft', 'PendingApproval', 'Approved'].includes(doc.status)) continue;
    for (const line of doc.lines) {
      const list = open.get(line.materialId) ?? [];
      if (!list.includes(doc)) list.push(doc);
      open.set(line.materialId, list);
    }
  }
  return (data.materials ?? [])
    .filter((m) => stock.has(m.id))
    .map((m) => {
      const onHand = stock.get(m.id)!;
      const gap = m.safetyStock > 0 ? Math.max(0, qty(m.safetyStock - onHand)) : 0;
      const incoming = data.purchases ? (inbound.get(m.id) ?? 0) : undefined;
      const pending = open.get(m.id) ?? [];
      const suggested =
        incoming === undefined || !data.requests || pending.length ? undefined : Math.max(0, qty(gap - incoming));
      return { ...m, onHand, gap, incoming, pending, suggested };
    })
    .sort((a, b) => b.gap - a.gap || a.code.localeCompare(b.code));
}
export type Suggestion = ReturnType<typeof plan>[number];

// Check each order independently at the specified shipping location. No reservation is implied.
export function availability(order: Document, stock: Balance[]) {
  const remaining = new Map<string, number>();
  const key = (line: Line | Balance) => [line.materialId, line.warehouseId, line.storageLocationId].join('/');
  for (const row of stock) remaining.set(key(row), qty((remaining.get(key(row)) ?? 0) + row.quantity));
  return order.lines.map((line) => {
    const need = Math.max(0, qty(line.quantity - (line.shippedQuantity ?? 0)));
    const available = Math.max(0, remaining.get(key(line)) ?? 0);
    remaining.set(key(line), qty(available - need));
    return { line, need, available, missing: Math.max(0, qty(need - available)) };
  });
}
