import React from 'react';
import CrudPage, { type FieldDef } from '../../components/CrudPage';
import { useMasterOptions } from '../../hooks/useMasterOptions';

export default function BalanceList() {
  const options = useMasterOptions();

  const fields: FieldDef[] = [
    { name: 'materialId', label: '物料', type: 'select', options: options.materials },
    { name: 'warehouseId', label: '仓库', type: 'select', options: options.warehouses },
    { name: 'storageLocationId', label: '库位', type: 'select', options: options.locations },
    { name: 'quantity', label: '数量', type: 'number', precision: 4, width: 140 },
  ];

  return (
    <CrudPage
      title="库存余额"
      tip="余额是库存流水的汇总；低于安全库存的物料会出现在工作台提醒，也可以让 AI 助手起草补货请购。"
      apiPrefix="/api/stock-balances"
      fields={fields}
      readOnly
    />
  );
}