// Explicit opt-in. Never run during application startup or Playwright test discovery.
import { request } from '@playwright/test';

const url = new URL(process.env.ERP_E2E_BASE_URL || 'https://localhost:8443');
if (!['localhost', '127.0.0.1', '[::1]'].includes(url.hostname) || !['http:', 'https:'].includes(url.protocol))
  throw new Error('仅支持本机独立示例环境');
const password = process.env.ERP_E2E_ADMIN_PASSWORD;
if (!password) throw new Error('请设置 ERP_E2E_ADMIN_PASSWORD');
const tenant = process.env.ERP_DEMO_TENANT || 'host';
const http = await request.newContext({
  baseURL: url.origin,
  ignoreHTTPSErrors: true,
  extraHTTPHeaders: { 'X-Tenant-Id': tenant },
  maxRedirects: 0,
});
try {
  const login = await http.post('/connect/token', {
    form: {
      grant_type: 'password',
      username: 'admin',
      password,
      client_id: 'crestcreates-client',
      scope: 'openid profile offline_access',
    },
  });
  if (!login.ok()) throw new Error('登录失败 ' + login.status());
  const token = (await login.json()).access_token;
  async function call(path, data) {
    const r = await http.fetch('/api/' + path, {
      method: data === undefined ? 'GET' : 'POST',
      data: data ?? undefined,
      headers: { Authorization: 'Bearer ' + token },
    });
    if (!r.ok()) throw new Error(path + ' ' + r.status() + ' ' + (await r.text()).slice(0, 300));
    if (r.status() === 204) return;
    const body = await r.json();
    return body.data ?? body;
  }
  for (const key of [
    'stock-balances',
    'stock-counts',
    'purchase-orders',
    'purchase-requisitions',
    'sales-orders',
    'work-orders',
  ]) {
    const rows = await call(key + '/all');
    if (!Array.isArray(rows) || rows.length) throw new Error('需要空白示例租户，停止写入：' + key);
  }
  const ids = new Map();
  for (const key of ['material', 'warehouse', 'storage-location', 'supplier', 'customer'])
    for (const row of await call(key + '/all')) ids.set(row.code, row.id);
  for (const code of [
    'MAT-MOTOR-01',
    'MAT-HOUSING-01',
    'MAT-STEEL-01',
    'FG-PUMP-01',
    'WH-RAW',
    'WH-FG',
    'A-01',
    'A-02',
    'B-01',
    'SUP-002',
    'CUS-001',
  ])
    if (!ids.has(code)) throw new Error('缺少基础资料 ' + code);
  const motor = ids.get('MAT-MOTOR-01'),
    pump = ids.get('FG-PUMP-01');
  const raw = ids.get('WH-RAW'),
    fg = ids.get('WH-FG');
  const countLine = (materialId, location, countedQuantity) => ({
    materialId,
    storageLocationId: ids.get(location),
    countedQuantity,
  });
  const count = async (warehouseId, lines) => {
    const doc = await call('stock-counts', { warehouseId, lines, notes: '月初实盘' });
    await call('stock-counts/' + doc.id + '/post', null);
  };
  await count(raw, [
    countLine(motor, 'A-01', 3),
    countLine(motor, 'A-02', 5),
    countLine(ids.get('MAT-HOUSING-01'), 'A-01', 36),
    countLine(ids.get('MAT-STEEL-01'), 'A-01', 120),
  ]);
  await count(fg, [countLine(pump, 'B-01', 31)]);
  const supplierId = ids.get('SUP-002');
  const po = await call('purchase-orders', {
    supplierId,
    notes: '一号线常规备料',
    lines: [
      {
        materialId: motor,
        warehouseId: raw,
        storageLocationId: ids.get('A-01'),
        position: 1,
        quantity: 6,
        unitPrice: 1200,
      },
    ],
  });
  await call('purchase-orders/' + po.id + '/confirm', null);
  const order = await call('sales-orders', {
    customerId: ids.get('CUS-001'),
    notes: '北方机械 · 首批交付',
    lines: [
      {
        materialId: pump,
        warehouseId: fg,
        storageLocationId: ids.get('B-01'),
        position: 1,
        quantity: 42,
        unitPrice: 1100,
      },
    ],
  });
  await call('sales-orders/' + order.id + '/submit', null);
  const work = await call('work-orders', {
    materialId: pump,
    quantity: 11,
    sourceSalesOrderId: order.id,
    notes: '补齐首批交付缺口',
  });
  console.log(
    '已创建采购订单 %s、销售订单 %s、生产工单 %s。打开 %s/dashboard',
    po.number,
    order.number,
    work.number,
    url.origin,
  );
} finally {
  await http.dispose();
}
