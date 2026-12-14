import { useState } from 'react';
import { Alert, Button, Empty, Segmented, Skeleton } from 'antd';
import {
  ArrowRightOutlined,
  AuditOutlined,
  CarOutlined,
  InboxOutlined,
  ReloadOutlined,
  ShoppingCartOutlined,
  ToolOutlined,
  WarningOutlined,
  CalendarOutlined,
} from '@ant-design/icons';
import { Link } from 'react-router-dom';
import { useAuth } from '../../auth/AuthContext';
import { activeSale, availability, awaiting, money, named, plan, useResources } from '../../operations/data';

const keys = [
  'stock',
  'materials',
  'requests',
  'purchases',
  'sales',
  'customers',
  'work',
  'summary',
  'tasks',
  'salesTasks',
  'ledger',
] as const;
const types = { requisition: '请购', sales: '销售', leave: '请假', expense: '报销', agent: '助手申请' };
const date = (value: string) => new Date(value).toLocaleDateString('zh-CN', { month: 'numeric', day: 'numeric' });

export default function Dashboard() {
  const { hasPermission, userName, userId } = useAuth();
  const { data: d, errors, loading, refresh } = useResources(keys);
  const [selected, select] = useState('');
  const shortages = plan(d).filter((m) => m.gap > 0);
  const sales = d.sales?.filter(activeSale);
  const orders = d.purchases?.filter(awaiting);
  const work = d.work?.filter((w) => !['Closed', 'Completed'].includes(w.status));
  const tasks = [...(d.tasks ?? []), ...(d.salesTasks ?? []).map((t) => ({ ...t, taskType: 'sales' }))]
    .filter((t) => t.requesterId !== userId)
    .sort((a, b) => a.createdAt.localeCompare(b.createdAt));
  const checks = new Map(sales?.map((order) => [order.id, d.stock ? availability(order, d.stock) : []]));
  const risks = sales?.filter((o) => checks.get(o.id)?.some((line) => line.missing));
  const customer = (id?: string) => d.customers?.find((c) => c.id === id)?.name;
  const shortage = (id: string) => {
    const line = checks.get(id)?.find((l) => l.missing);
    if (!line) return '';
    const name = d.materials?.find((m) => m.id === line.line.materialId)?.name ?? '指定库位';
    return name + ' 缺 ' + line.missing;
  };
  const due = d.ledger?.filter(
    (entry) =>
      entry.amount > entry.settledAmount &&
      entry.dueDate &&
      new Date(entry.dueDate).getTime() < new Date().setHours(0, 0, 0, 0),
  );
  const queue = [
    ...tasks.map((t) => ({
      title: t.requisitionNumber || t.salesOrderNumber || t.documentTitle || '审批申请',
      meta: [
        t.requesterName,
        date(t.createdAt),
        t.amount ? (t.taskType === 'leave' ? t.amount + ' 天' : money(t.amount)) : '',
      ]
        .filter(Boolean)
        .join(' · '),
      label: types[t.taskType as keyof typeof types] || '请购',
      action: '处理审批',
      group: '审批',
      path:
        '/approvals?kind=' +
        (['expense', 'leave'].includes(t.taskType || '') ? 'oa' : t.taskType || 'requisition') +
        '&task=' +
        encodeURIComponent(t.humanTaskId),
    })),
    ...(due ?? []).map((entry) => ({
      title:
        (entry.direction === 'Receivable' ? '应收未收 ' : '应付未付 ') + money(entry.amount - entry.settledAmount),
      meta: date(entry.dueDate) + ' 到期',
      label: '已逾期',
      group: '财务',
      action: '查看往来',
      path: '/finance/ledger?focus=' + entry.id,
    })),
    ...(risks ?? []).map((o) => ({
      title: customer(o.customerId) || o.number,
      meta: [o.number, shortage(o.id)].join(' · '),
      label: '发货受阻',
      action: '核对交付',
      group: '销售',
      path: '/sales/orders?detail=' + o.id,
    })),
    ...shortages
      .filter((m) => m.suggested !== 0 && !m.pending.length)
      .map((m) => ({
        title: m.name,
        meta: m.code + ' · 现存 ' + m.onHand + ' / 安全库存 ' + m.safetyStock,
        label: '缺口 ' + m.gap,
        action: '核对补货',
        group: '库存',
        path: '/inventory/balances?material=' + m.id,
      })),
    ...(d.requests ?? [])
      .filter(
        (r) =>
          r.status === 'Approved' ||
          r.status === 'Draft' ||
          (r.status === 'PendingApproval' && r.requesterId === userId),
      )
      .map((r) => ({
        title: r.number,
        meta: date(r.creationTime) + ' · ' + r.lines.length + ' 项物料',
        label: r.status === 'Approved' ? '可转单' : r.status === 'PendingApproval' ? '审批中' : '草稿',
        action: '查看请购',
        group: '采购',
        path: '/procurement/requisitions?focus=' + r.id,
      })),
    ...(orders ?? []).map((o) => ({
      title: o.number,
      meta: date(o.creationTime) + ' · ' + money(o.totalAmount),
      label: o.status === 'Confirmed' ? '待收货' : '部分收货',
      action: '跟进采购',
      group: '采购',
      path: '/procurement/orders?focus=' + o.id,
    })),
    ...(work ?? []).map((w) => ({
      title: w.number,
      meta: named(d.materials, w.materialId) + ' · 计划 ' + w.quantity,
      label: w.status === 'Planned' ? '待下达' : '执行中',
      action: '查看工单',
      group: '生产',
      path: '/production/work-orders?focus=' + w.id,
    })),
  ];
  const groups = ['全部', ...new Set(queue.map((q) => q.group))];
  const current = groups.includes(selected) ? selected : '全部';
  const rows = queue.filter((q) => current === '全部' || q.group === current);
  const focus =
    d.purchases && d.sales
      ? '运营'
      : d.purchases || d.requests
        ? '采购'
        : d.sales
          ? '销售'
          : d.work
            ? '生产'
            : d.stock
              ? '仓储'
              : d.ledger
                ? '财务'
                : hasPermission('Customer.Search')
                  ? '客户'
                  : d.tasks || d.salesTasks
                    ? '审批'
                    : '';
  const stats = [
    d.stock &&
      d.materials && {
        icon: <InboxOutlined />,
        title: '低库存物料',
        value: shortages.length,
        path: '/inventory/balances?low=1',
        hint: d.requests && d.purchases ? shortages.filter((m) => m.suggested).length + ' 项可补货' : '查看库存',
        color: 'amber',
      },
    orders && {
      icon: <ShoppingCartOutlined />,
      title: '待收货订单',
      value: orders.length,
      path: '/procurement/orders',
      hint: orders.filter((o) => o.status === 'PartiallyReceived').length + ' 单部分到货',
      color: 'teal',
    },
    sales && {
      icon: <CarOutlined />,
      title: '待交付订单',
      value: sales.length,
      path: '/sales/orders',
      hint: d.stock ? risks?.length + ' 单库位缺货' : '查看销售订单',
      color: 'indigo',
    },
    work && {
      icon: <ToolOutlined />,
      title: '未完工工单',
      value: work.length,
      path: '/production/work-orders',
      hint: work.filter((o) => o.status === 'InProgress').length + ' 单生产中',
      color: 'blue',
    },
    due &&
      !orders && {
        icon: <CalendarOutlined />,
        title: '逾期往来',
        value: due.length,
        path: '/finance/ledger',
        hint: '查看台账',
        color: 'amber',
      },
    (d.tasks || d.salesTasks) && {
      icon: <AuditOutlined />,
      title: '待我审批',
      value: tasks.length,
      path: '/approvals',
      hint: '进入审批中心',
      color: 'teal',
    },
  ].filter(Boolean);
  const links = [
    ['PurchaseRequisition.Create', '新建请购', '/procurement/requisitions?new=1'],
    ['GoodsReceipt.Search', '收货登记', '/procurement/receipts'],
    ['SalesOrder.Create', '新建销售订单', '/sales/orders?new=1'],
    ['WorkOrder.Create', '新建工单', '/production/work-orders?new=1'],
    ['Customer.Search', '客户档案', '/master-data/customers'],
    ['ArApLedger.Search', '核对往来', '/finance/ledger'],
    ['OaLeaveRequest.Search', '请假申请', '/oa/leave'],
    ['OaExpenseClaim.Search', '费用报销', '/oa/expenses'],
    ['HumanTask.Search', '审批中心', '/approvals'],
    ['SalesApproval.Search', '销售审批', '/approvals?kind=sales'],
  ].filter(([p]) => hasPermission(p));
  const summary = d.summary;
  const [page, setPage] = useState(0);
  const start = page * 6 < rows.length ? page * 6 : 0;
  return (
    <main className="ops">
      <header className="page-head">
        <div>
          <h1>{focus}工作台</h1>
          <span>
            {userName} · <CalendarOutlined />{' '}
            {new Date().toLocaleDateString('zh-CN', { month: 'long', day: 'numeric', weekday: 'long' })}
          </span>
        </div>
        <Button icon={<ReloadOutlined />} onClick={refresh} loading={loading}>
          刷新
        </Button>
      </header>
      {errors.length > 0 && <Alert type="warning" message={'部分数据暂不可用 · ' + errors.join(' / ')} />}
      {loading ? (
        <Skeleton active />
      ) : (
        <>
          <div className="metrics">
            {stats.map(
              (s) =>
                s && (
                  <Link key={s.path} to={s.path} className="metric">
                    <span className={'glyph ' + s.color}>{s.icon}</span>
                    {s.title}
                    <strong>{s.value}</strong>
                    <small>
                      {s.hint} <ArrowRightOutlined />
                    </small>
                  </Link>
                ),
            )}
          </div>
          <div className="workspace">
            <section className="sheet">
              <div className="sheet-top">
                <h2>
                  需要跟进 <small>{queue.length}</small>
                </h2>
                {groups.length > 1 && (
                  <Segmented
                    size="small"
                    options={groups}
                    value={current}
                    onChange={(v) => {
                      select(v);
                      setPage(0);
                    }}
                  />
                )}
              </div>
              {rows.length === 0 && (
                <Empty
                  image={Empty.PRESENTED_IMAGE_SIMPLE}
                  description={errors.length ? '部分事项未能加载' : '当前没有待跟进事项'}
                />
              )}
              {rows.slice(start, start + 6).map((q) => (
                <Link className="todo" key={q.path} to={q.path}>
                  <span
                    className={
                      'chip ' +
                      (['销售', '库存', '财务'].includes(q.group)
                        ? 'amber'
                        : q.group === '审批'
                          ? 'indigo'
                          : 'teal')
                    }
                  >
                    {q.label}
                  </span>
                  <div>
                    <b>{q.title}</b>
                    <small>{q.meta}</small>
                  </div>
                  <span>
                    {q.action} <ArrowRightOutlined />
                  </span>
                </Link>
              ))}
              {rows.length > 6 && (
                <div className="pager">
                  <Button size="small" disabled={!start} onClick={() => setPage(page - 1)}>
                    上一页
                  </Button>
                  {start + 1} – {Math.min(start + 6, rows.length)} / {rows.length}
                  <Button size="small" disabled={start + 6 >= rows.length} onClick={() => setPage(page + 1)}>
                    下一页
                  </Button>
                </div>
              )}
            </section>
            <aside>
              {sales && (
                <section className="sheet">
                  <div className="sheet-top">
                    <h2>订单交付</h2>
                    <Link to="/sales/orders">
                      全部订单 <ArrowRightOutlined />
                    </Link>
                  </div>
                  {sales.length === 0 && (
                    <Empty image={Empty.PRESENTED_IMAGE_SIMPLE} description="暂无待交付订单" />
                  )}
                  {[...sales]
                    .sort((a, b) => Number(risks?.includes(b)) - Number(risks?.includes(a)))
                    .slice(0, 3)
                    .map((o) => {
                      const lines = checks.get(o.id);
                      const single = lines?.length === 1 ? lines[0] : undefined;
                      const complete = o.lines.filter((l) => l.shippedQuantity === l.quantity).length;
                      return (
                        <Link key={o.id} to={'/sales/orders?detail=' + o.id} className="delivery">
                          <div>
                            <b>{o.number}</b>
                            {risks?.includes(o) ? (
                              <span>
                                <WarningOutlined /> 缺货
                              </span>
                            ) : (
                              <small>待交付</small>
                            )}
                          </div>
                          <small>{customer(o.customerId)}</small>
                          {single ? (
                            <>
                              <progress max={single.need || 1} value={Math.min(single.need, single.available)} />
                              <small>
                                库位可供 {Math.min(single.need, single.available)} / 待发 {single.need} ·{' '}
                                {single.missing ? '还缺 ' + single.missing : '已备齐'}
                              </small>
                            </>
                          ) : (
                            <>
                              <progress max={o.lines.length || 1} value={complete} />
                              <small>
                                已发齐 {complete} / {o.lines.length} 行
                              </small>
                            </>
                          )}
                        </Link>
                      );
                    })}
                </section>
              )}
              {links.length > 0 && (
                <section className="sheet">
                  <div className="sheet-top">
                    <h2>常用操作</h2>
                  </div>
                  <div className="shortcuts">
                    {links.slice(0, 6).map(([, name, path]) => (
                      <Link key={path} to={path}>
                        {name} ↗
                      </Link>
                    ))}
                  </div>
                </section>
              )}
              {summary && (d.purchases || d.sales || hasPermission('ArApLedger.Search')) && (
                <section className="sheet">
                  <div className="sheet-top">
                    <h2>经营概览</h2>
                  </div>
                  {d.purchases && (
                    <p>
                      本月采购<b>{money(summary.monthlyPurchaseAmount)}</b>
                    </p>
                  )}
                  {d.sales && (
                    <p>
                      本月销售<b>{money(summary.monthlySalesAmount)}</b>
                    </p>
                  )}
                  {hasPermission('ArApLedger.Search') && (
                    <>
                      <p>
                        应收余额<b>{money(summary.outstandingReceivableAmount)}</b>
                      </p>
                      <p>
                        应付余额<b>{money(summary.outstandingPayableAmount)}</b>
                      </p>
                    </>
                  )}
                </section>
              )}
            </aside>
          </div>
        </>
      )}
    </main>
  );
}
