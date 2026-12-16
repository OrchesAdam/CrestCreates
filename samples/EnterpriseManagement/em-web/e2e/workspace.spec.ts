import { test, expect } from '@playwright/test';
import { resolve } from 'node:path';

// Browser-only fixtures. All requests, including mutations, stay inside this test.
test('从工作台核对库存、请购、收货和订单交付', async ({ page }) => {
  const root = resolve(process.env.ERP_UI_DIST || '../EnterpriseManagement.Web/wwwroot');
  const now = new Date().toISOString();
  const materials = [
    { id: 'motor', code: 'MAT-MOTOR-01', name: '伺服电机 750W', safetyStock: 20 },
    { id: 'case', code: 'MAT-HOUSING-01', name: '铝合金壳体', safetyStock: 50 },
    { id: 'pump', code: 'FG-PUMP-01', name: '智能增压泵 X1', safetyStock: 30 },
    { id: 'steel', code: 'MAT-STEEL-01', name: '45# 圆钢', safetyStock: 100 },
  ];
  const line = {
    warehouseId: 'wh',
    storageLocationId: 'loc',
    materialId: 'motor',
    quantity: 10,
    unitPrice: 1200,
    id: 'l1',
    receivedQuantity: 4,
  };
  const base = {
    creationTime: now,
    supplierId: 'sup',
    status: 'PartiallyReceived',
    totalAmount: 12000,
    lines: [line],
  };
  const requests: unknown[] = [];
  const resources: Record<string, unknown> = {
    'permission-grants/me': { userId: '1', permissions: [] },
    'material/all': materials,
    'warehouse/all': [{ id: 'wh', code: 'WH-RAW', name: '原材料仓' }],
    'storage-location/all': [{ id: 'loc', code: 'A-01', name: 'A 区 01 架' }],
    'supplier/all': [{ id: 'sup', code: 'SUP-002', name: '南方电子元件厂' }],
    'purchase-requisitions/all': requests,
    'purchase-orders/all': [{ ...base, id: 'po', number: 'PO-261214-031' }],
    'stock-balances/all': ['motor', 'motor', 'case', 'pump', 'steel'].map((materialId, i) => ({
      ...line,
      id: String(i),
      materialId,
      storageLocationId: i === 1 ? 'other' : 'loc',
      quantity: [3, 5, 36, 31, 120][i],
    })),
    'sales-orders/all': [42, 20, 15].map((quantity, i) => ({
      ...base,
      id: 's' + i,
      number: 'SO-261214-00' + (i + 1),
      status: i === 1 ? 'PartiallyShipped' : 'Approved',
      lines: [
        { ...line, quantity, materialId: 'pump', shippedQuantity: 0 },
        ...(i === 1 ? [{ ...line, shippedQuantity: 10 }] : []),
      ],
    })),
    'work-orders/all': [
      {
        ...base,
        id: 'wo',
        number: 'WO-261214-015',
        sourceSalesOrderId: 's0',
        status: 'InProgress',
        materialId: 'pump',
        quantity: 11,
        reports: [{ reportedQuantity: 4 }],
      },
    ],
    'approval-center/tasks': [
      {
        humanTaskId: 't',
        taskType: 'requisition',
        requisitionNumber: 'PR-261214-028',
        requesterName: '王明',
        createdAt: now,
        amount: 4600,
        reason: '二号线设备检修备料',
        lines: [line],
      },
    ],
    'dashboard/summary': {
      monthlyPurchaseAmount: 786700,
      monthlySalesAmount: 1256400,
      outstandingReceivableAmount: 245000,
      outstandingPayableAmount: 56000,
    },
  };
  const errors: string[] = [];
  page.on('pageerror', (e) => errors.push(e.message));
  await page.addInitScript(() =>
    localStorage.setItem(
      'erp_access_token',
      'x.' + btoa(JSON.stringify({ name: 'admin', sub: '1', is_super_admin: 'true' })) + '.x',
    ),
  );
  await page.route('**/*', (route) => {
    const path = new URL(route.request().url()).pathname;
    if (path === '/api/purchase-requisitions' && route.request().method() === 'POST') {
      const doc = {
        ...route.request().postDataJSON(),
        id: 'pr',
        number: 'PR-261214-029',
        status: 'Draft',
        creationTime: now,
      };
      requests.push(doc);
      return route.fulfill({ json: doc });
    }
    if (path.startsWith('/api/')) return route.fulfill({ json: resources[path.slice(5)] ?? [] });
    return route.fulfill({ path: root + (path.startsWith('/assets/') ? path : '/index.html') });
  });
  await page.setViewportSize({ width: 1440, height: 920 });
  const shot = async (name: string) => {
    if (!process.env.ERP_UI_SHOTS) return;
    await page.screenshot({
      path: resolve(process.env.ERP_UI_SHOTS, name + '.png'),
      animations: 'disabled',
      fullPage: true,
    });
  };
  await page.goto('http://localhost/dashboard');
  await expect(page.getByText('运营工作台')).toBeVisible();
  await shot('dashboard');
  await page.getByText('核对交付').first().click();
  await expect(page.getByText('缺 11', { exact: true })).toBeVisible();
  await expect(page.getByText(/已报工 4/)).toBeVisible();
  await shot('delivery');
  await page.goto('http://localhost/dashboard');
  await page.locator('a.todo').filter({ hasText: '伺服电机' }).click();
  const drawer = page.locator('.ant-drawer-content');
  await expect(drawer.getByRole('spinbutton').first()).toHaveValue('6.0000');
  await shot('replenish');
  await drawer.getByText('委托助手', { exact: false }).click();
  await expect(page.getByPlaceholder(/告诉 Copilot/)).toHaveValue('起草补货请购 物料=MAT-MOTOR-01 数量=6');
  await page.keyboard.press('Escape');
  await drawer.locator('.ant-select-selector').first().click();
  await page.locator('.ant-select-item-option').first().click();
  await drawer.getByRole('spinbutton').last().fill('1200');
  await drawer.getByText('生成请购草稿').click();
  await expect(page.getByText('PR-261214-029', { exact: true })).toBeVisible();
  expect(requests).toMatchObject([
    { supplierId: 'sup', lines: [{ materialId: 'motor', quantity: 6, unitPrice: 1200 }] },
  ]);
  await page.goto('http://localhost/inventory/balances?material=motor');
  await expect(page.getByText('已有单据，请先核对', { exact: false })).toBeVisible();
  await page.goto('http://localhost/procurement/orders');
  await page.getByText('登记收货').click();
  await expect(page.getByRole('dialog').getByText('PO-261214-031')).toBeVisible();
  await expect(page.getByRole('dialog').getByLabel('采购订单行ID')).toBeHidden();
  await expect(page.getByRole('dialog').getByLabel('数量')).toHaveValue('6.0000');
  await page.goto('http://localhost/approvals?kind=requisition&task=t');
  await page
    .getByRole('button', { name: /批\s*准/ })
    .first()
    .click();
  await expect(page.getByRole('dialog').getByText(/伺服电机/)).toBeVisible();
  await shot('approval');
  await page.setViewportSize({ width: 390, height: 844 });
  await page.goto('http://localhost/dashboard');
  await expect(page.getByText('运营工作台')).toBeVisible();
  await shot('mobile');
  expect(errors).toEqual([]);
});
