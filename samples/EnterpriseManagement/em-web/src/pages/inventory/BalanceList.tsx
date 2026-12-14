import { useState } from 'react';
import {
  Alert,
  Button,
  Drawer,
  Empty,
  Form,
  Input,
  InputNumber,
  message,
  Segmented,
  Select,
  Space,
  Table,
  Tag,
} from 'antd';
import { ReloadOutlined, RobotOutlined, SearchOutlined } from '@ant-design/icons';
import { Link, useNavigate, useSearchParams } from 'react-router-dom';
import { api, extractError, unwrap } from '../../api/client';
import { useAuth } from '../../auth/AuthContext';
import { named, plan, useResources, type Suggestion } from '../../operations/data';

const keys = [
  'stock',
  'materials',
  'units',
  'purchases',
  'requests',
  'suppliers',
  'warehouses',
  'locations',
] as const;

export default function BalanceList() {
  const { hasPermission, userId } = useAuth();
  const { data, loading, errors, refresh } = useResources(keys);
  const [params, setParams] = useSearchParams();
  const [search, setSearch] = useState('');
  const [saving, setSaving] = useState(false);
  const navigate = useNavigate();
  const rows = plan(data);
  const low = rows.filter((m) => m.gap > 0);
  const current = rows.find((m) => m.id === params.get('material'));
  const detail = !params.has('low') && !params.has('material');
  const matches = (value: string) => value.toLowerCase().includes(search.trim().toLowerCase());
  const unit = (m: Suggestion) => data.units?.find((u) => u.id === m.baseUnitId)?.name ?? '';
  const canCreate = hasPermission('PurchaseRequisition.Create');
  async function draft(m: Suggestion, fields: { supplierId: string; quantity: number; unitPrice: number }) {
    setSaving(true);
    try {
      const body = {
        requesterId: userId,
        supplierId: fields.supplierId,
        notes:
          '补至安全库存 · ' +
          m.code +
          ' 现存 ' +
          m.onHand +
          '，安全库存 ' +
          m.safetyStock +
          '，待收 ' +
          m.incoming,
        lines: [{ position: 1, materialId: m.id, quantity: fields.quantity, unitPrice: fields.unitPrice }],
      };
      const doc = unwrap<{ id: string; number: string }>(
        (await api.post('/api/purchase-requisitions', body)).data,
      );
      message.success('已生成草稿 ' + doc.number + '，请核对后提交');
      navigate('/procurement/requisitions?focus=' + doc.id);
    } catch (e) {
      message.error(extractError(e));
    } finally {
      setSaving(false);
    }
  }
  return (
    <main className="ops">
      <header className="page-head">
        <div>
          <h1>库存余额</h1>
          <span>按库位查看账面数量，按物料合计核对安全库存</span>
        </div>
        <Button onClick={refresh} icon={<ReloadOutlined />}>
          刷新
        </Button>
      </header>
      {errors.length > 0 && <Alert type="warning" message={errors.join(' / ')} />}
      <section className="sheet">
        <div className="sheet-top">
          <Segmented
            value={detail ? 'detail' : 'low'}
            onChange={(v) => setParams(v === 'low' ? { low: '1' } : {})}
            options={[
              { label: '库位明细', value: 'detail' },
              {
                label: '补货建议 · ' + (data.stock && data.materials ? low.length : '—'),
                value: 'low',
                disabled: !data.materials || !data.stock,
              },
            ]}
          />
          <Input
            style={{ width: 240 }}
            prefix={<SearchOutlined />}
            placeholder="搜索物料名称或编码"
            value={search}
            allowClear
            onChange={(e) => setSearch(e.target.value)}
          />
        </div>
        {detail ? (
          <Table
            loading={loading}
            rowKey="id"
            scroll={{ x: 700 }}
            dataSource={data.stock?.filter((b) => matches(named(data.materials, b.materialId)))}
            columns={[
              { title: '物料', render: (_, b) => named(data.materials, b.materialId) },
              { title: '仓库', render: (_, b) => named(data.warehouses, b.warehouseId) },
              { title: '库位', render: (_, b) => named(data.locations, b.storageLocationId) },
              { title: '数量', dataIndex: 'quantity', align: 'right' },
              {
                title: '库存状态',
                render: (_, b) =>
                  low.some((m) => m.id === b.materialId) ? (
                    <Link to={'?material=' + b.materialId}>
                      <Tag color="orange">低于安全库存</Tag>核对
                    </Link>
                  ) : (
                    '—'
                  ),
              },
            ]}
          />
        ) : (
          <Table
            loading={loading}
            rowKey="id"
            scroll={{ x: 780 }}
            locale={{
              emptyText: (
                <Empty
                  description={data.stock && data.materials ? '没有符合条件的低库存物料' : '库存或物料数据不可用'}
                />
              ),
            }}
            dataSource={low.filter((m) => matches(m.code + m.name))}
            columns={[
              {
                title: '物料',
                render: (_, m) => (
                  <>
                    <b>{m.name}</b>
                    <small>{[m.code, unit(m)].filter(Boolean).join(' · ')}</small>
                  </>
                ),
              },
              { title: '现存', dataIndex: 'onHand', align: 'right' },
              { title: '安全库存', dataIndex: 'safetyStock', align: 'right' },
              { title: '缺口', render: (_, m) => <span className="chip amber">{m.gap}</span>, align: 'right' },
              { title: '待收货', render: (_, m) => m.incoming ?? '—', align: 'right' },
              {
                title: '建议补货',
                align: 'right',
                render: (_, m) => (m.pending.length ? '已有单据' : (m.suggested ?? '待核对')),
              },
              { title: '操作', render: (_, m) => <Link to={'?material=' + m.id}>核对补货 →</Link> },
            ]}
          />
        )}
      </section>
      <Drawer
        open={params.has('material')}
        title="核对补货"
        width={470}
        onClose={() => setParams({ low: '1' })}
        destroyOnClose
      >
        {current ? (
          <div className="ops" key={current.id}>
            <h1>{current.name}</h1>
            <small>{[current.code, unit(current)].filter(Boolean).join(' · ')}</small>
            <section className="sheet calc">
              <p>
                安全库存<b>{current.safetyStock}</b>
              </p>
              <p>
                现存合计<b>− {current.onHand}</b>
              </p>
              <p>
                已确认待收货<b>{current.incoming === undefined ? '未知' : '− ' + current.incoming}</b>
              </p>
              <p>
                建议补货
                <b>
                  {current.suggested ?? '待核对'} {unit(current)}
                </b>
              </p>
            </section>
            <small>按已过账库存计算，未扣除未来生产或销售需求。</small>
            {current.pending.map((doc) => (
              <p key={doc.id}>
                已有单据，请先核对{' '}
                <Link
                  to={
                    '/procurement/' +
                    (data.requests?.includes(doc) ? 'requisitions' : 'orders') +
                    '?focus=' +
                    doc.id
                  }
                >
                  {doc.number} →
                </Link>
              </p>
            ))}
            {current.suggested === undefined && !current.pending.length && (
              <Alert type="warning" message="无法核实采购订单或已有请购，暂不建议新建。" />
            )}
            {current.suggested === 0 && <Alert type="success" message="现存及待收货数量已覆盖安全库存。" />}
            {!!current.suggested && canCreate && (
              <Form
                layout="vertical"
                style={{ marginTop: 24 }}
                initialValues={{ quantity: current.suggested }}
                onFinish={(values) => draft(current, values)}
              >
                <Form.Item label="供应商" name="supplierId" rules={[{ required: true }]}>
                  <Select
                    showSearch
                    optionFilterProp="label"
                    options={data.suppliers?.map((s) => ({ label: s.name, value: s.id }))}
                    placeholder="选择供应商"
                  />
                </Form.Item>
                <Space align="start">
                  <Form.Item label="请购数量" name="quantity" rules={[{ required: true }]}>
                    <InputNumber precision={4} min={0.0001} />
                  </Form.Item>
                  <Form.Item label="询价单价（元）" name="unitPrice" rules={[{ required: true }]}>
                    <InputNumber precision={2} min={0} style={{ width: 150 }} />
                  </Form.Item>
                </Space>
                <Button block type="primary" htmlType="submit" loading={saving}>
                  生成请购草稿
                </Button>
                {hasPermission('AgentChat.SessionCreate') && (
                  <Button
                    style={{ marginTop: 12 }}
                    block
                    icon={<RobotOutlined />}
                    onClick={() =>
                      window.dispatchEvent(
                        new CustomEvent('erp:open-copilot', {
                          detail: '起草补货请购 物料=' + current.code + ' 数量=' + current.suggested,
                        }),
                      )
                    }
                  >
                    委托助手起草建议量（需审批）
                  </Button>
                )}
              </Form>
            )}
          </div>
        ) : loading ? (
          '正在核对…'
        ) : (
          '当前没有该物料的库存记录。'
        )}
      </Drawer>
    </main>
  );
}
