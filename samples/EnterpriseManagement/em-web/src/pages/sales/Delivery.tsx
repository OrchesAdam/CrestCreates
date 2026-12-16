import { Alert, Drawer, Empty, Progress, Skeleton, Tag } from 'antd';
import { Link, useSearchParams } from 'react-router-dom';
import { useAuth } from '../../auth/AuthContext';
import { activeSale, availability, money, named, qty, useResources } from '../../operations/data';

const keys = [
  'sales',
  'customers',
  'stock',
  'materials',
  'warehouses',
  'locations',
  'work',
  'shipments',
  'ledger',
] as const;
export default function Delivery() {
  const [params, setParams] = useSearchParams();
  const { data, errors, loading } = useResources(keys);
  const { hasPermission } = useAuth();
  const order = data.sales?.find((o) => o.id === params.get('detail'));
  const jobs = data.work?.filter((w) => w.sourceSalesOrderId === order?.id);
  const shipments = data.shipments?.filter((s) => s.salesOrderId === order?.id);
  return (
    <Drawer open onClose={() => setParams({})} width={650} title="订单交付详情">
      {errors.length > 0 && <Alert type="warning" message={errors.join(' / ')} />}
      {loading ? (
        <Skeleton active />
      ) : !order ? (
        <Empty description="未找到该订单" />
      ) : (
        <main className="ops">
          <header className="page-head">
            <div>
              <h1>{order.number}</h1>
              <b>{data.customers?.find((c) => c.id === order.customerId)?.name}</b>
              <span>{new Date(order.creationTime).toLocaleDateString('zh-CN')} 下单</span>
            </div>
            <h2>{money(order.totalAmount)}</h2>
          </header>
          <h2>发货准备</h2>
          <small>按本单行顺序核对指定库位，不预留库存，其他订单也可能使用同一批货。</small>
          {availability(order, data.stock ?? []).map(({ line, need, available, missing }, i) => (
            <section key={i} className="sheet calc">
              <p>
                <b>{named(data.materials, line.materialId)}</b>
                {!need ? (
                  <Tag color="green">已发齐</Tag>
                ) : !data.stock ? (
                  '库存未知'
                ) : missing ? (
                  <Tag color="orange">缺 {missing}</Tag>
                ) : (
                  <Tag color="cyan">库存充足</Tag>
                )}
              </p>
              <p>
                {named(data.warehouses, line.warehouseId)} · {named(data.locations, line.storageLocationId)}
                <b>
                  待发 {need} / 订购 {line.quantity}
                </b>
              </p>
              {data.stock && (
                <p>
                  本行可用 {available}
                  {missing > 0 &&
                    activeSale(order) &&
                    jobs &&
                    !jobs.some(
                      (w) => w.materialId === line.materialId && !['Completed', 'Closed'].includes(w.status),
                    ) &&
                    hasPermission('WorkOrder.Create') && (
                      <Link
                        to="/production/work-orders?new=1"
                        state={{
                          prefill: {
                            sourceSalesOrderId: order.id,
                            materialId: line.materialId,
                            quantity: missing,
                            notes: order.number + ' 交付缺口',
                          },
                        }}
                      >
                        新建关联工单 →
                      </Link>
                    )}
                </p>
              )}
            </section>
          ))}
          {jobs && (
            <section className="sheet calc">
              <div className="sheet-top">
                <h2>关联工单 · {jobs.length}</h2>
              </div>
              {jobs.map((w) => {
                const done = qty((w.reports ?? []).reduce((n, r) => n + r.reportedQuantity, 0));
                return (
                  <div className="delivery" key={w.id}>
                    <Link to={'/production/work-orders?focus=' + w.id}>{w.number} →</Link>
                    <Progress percent={Math.round((done / (w.quantity || 1)) * 100)} />
                    <small>
                      {named(data.materials, w.materialId)} · 已报工 {done} / {w.quantity}
                    </small>
                  </div>
                );
              })}
            </section>
          )}
          {shipments && (
            <section className="sheet calc">
              <div className="sheet-top">
                <h2>发货与回款 · {shipments.length}</h2>
                <Link to="/sales/shipments">发货单 →</Link>
              </div>
              {shipments.map((s) => {
                const entry = data.ledger?.find((r) => r.sourceDocId === s.id);
                return (
                  <p key={s.id}>
                    <Link to={'/sales/shipments?focus=' + s.id}>{s.number}</Link>
                    {s.status === 'Posted' ? '已过账' : '草稿'}
                    {entry && (
                      <Link to={'/finance/ledger?focus=' + entry.id}>
                        未收 {money(entry.amount - entry.settledAmount)} →
                      </Link>
                    )}
                  </p>
                );
              })}
            </section>
          )}
        </main>
      )}
    </Drawer>
  );
}
