import React, { useCallback, useEffect, useMemo, useState } from 'react';
import {
  Button, Card, Descriptions, Drawer, Empty, Form, Input, InputNumber, message, Modal, Popconfirm,
  Space, Table, Tag, Typography,
} from 'antd';
import { api, extractError, unwrap } from '../../api/client';
import { useAuth } from '../../auth/AuthContext';

interface ProductionOrderDto {
  id: string;
  orderNumber: string;
  materialCode: string;
  quantity: number;
  status: string;
  plannedStartDate: string;
  concurrencyStamp: string;
}

interface WorkOrderDto {
  id: string;
  productionOrderId: string;
  operationCode: string;
  operationName: string;
  plannedQuantity: number;
  completedQuantity: number;
  qualifiedQuantity: number;
  status: string;
  startedAt?: string;
  completedAt?: string;
}

interface OperationReportDto {
  id: string;
  workOrderId: string;
  quantity: number;
  qualifiedQuantity: number;
  note?: string;
  reportedAt: string;
}

const orderStatusTag = (status: string) => {
  switch (status) {
    case 'Released': return <Tag color="blue">已下达</Tag>;
    case 'InProduction': return <Tag color="processing">生产中</Tag>;
    case 'Completed': return <Tag color="success">已完工</Tag>;
    case 'Closed': return <Tag>已关闭</Tag>;
    default: return <Tag>草稿</Tag>;
  }
};

const workOrderStatusTag = (status: string) => {
  switch (status) {
    case 'InProgress': return <Tag color="processing">执行中</Tag>;
    case 'Completed': return <Tag color="success">已完工</Tag>;
    default: return <Tag>待开工</Tag>;
  }
};

export default function ProductionOrderPage() {
  const { hasPermission } = useAuth();
  const canRelease = hasPermission('MesProductionOrder.Release');
  const canStart = hasPermission('MesProductionOrder.Start');
  const canComplete = hasPermission('MesProductionOrder.Complete');
  const canManageWorkOrders = hasPermission('MesWorkOrder.Create');

  const [orders, setOrders] = useState<ProductionOrderDto[]>([]);
  const [loading, setLoading] = useState(false);
  const [selectedOrder, setSelectedOrder] = useState<ProductionOrderDto | null>(null);
  const [workOrders, setWorkOrders] = useState<WorkOrderDto[]>([]);
  const [workOrdersLoading, setWorkOrdersLoading] = useState(false);
  const [reports, setReports] = useState<Record<string, OperationReportDto[]>>({});
  const [createForm] = Form.useForm();
  const [reportForm] = Form.useForm();
  const [createOpen, setCreateOpen] = useState(false);
  const [reportTarget, setReportTarget] = useState<WorkOrderDto | null>(null);

  const loadOrders = useCallback(async () => {
    setLoading(true);
    try {
      const response = await api.get('/api/mes-production-orders/all');
      setOrders(unwrap<ProductionOrderDto[]>(response.data) ?? []);
    } catch (e) {
      message.error(extractError(e));
    } finally {
      setLoading(false);
    }
  }, []);

  const loadWorkOrders = useCallback(async (orderId: string) => {
    setWorkOrdersLoading(true);
    try {
      const response = await api.get('/api/mes-work-orders', { params: { productionOrderId: orderId } });
      setWorkOrders(unwrap<WorkOrderDto[]>(response.data) ?? []);
    } catch (e) {
      message.error(extractError(e));
    } finally {
      setWorkOrdersLoading(false);
    }
  }, []);

  const loadReports = useCallback(async (workOrderId: string) => {
    try {
      const response = await api.get(`/api/mes-work-orders/${workOrderId}/reports`);
      setReports((current) => ({ ...current, [workOrderId]: unwrap<OperationReportDto[]>(response.data) ?? [] }));
    } catch (e) {
      message.error(extractError(e));
    }
  }, []);

  useEffect(() => {
    void loadOrders();
  }, [loadOrders]);

  useEffect(() => {
    if (selectedOrder) {
      void loadWorkOrders(selectedOrder.id);
    } else {
      setWorkOrders([]);
    }
  }, [selectedOrder, loadWorkOrders]);

  const runOrderAction = async (order: ProductionOrderDto, action: string, success: string) => {
    try {
      await api.post(`/api/mes-production-orders/${order.id}/${action}`);
      message.success(success);
      await loadOrders();
      setSelectedOrder((current) => (current && current.id === order.id ? { ...current } : current));
    } catch (e) {
      message.error(extractError(e));
    }
  };

  const runWorkOrderAction = async (workOrder: WorkOrderDto, action: string, success: string) => {
    try {
      await api.post(`/api/mes-work-orders/${workOrder.id}/${action}`);
      message.success(success);
      if (selectedOrder) await loadWorkOrders(selectedOrder.id);
    } catch (e) {
      message.error(extractError(e));
    }
  };

  const submitReport = async () => {
    if (!reportTarget) return;
    try {
      const values = await reportForm.validateFields();
      await api.post(`/api/mes-work-orders/${reportTarget.id}/reports`, values);
      message.success('报工成功');
      setReportTarget(null);
      reportForm.resetFields();
      if (selectedOrder) await loadWorkOrders(selectedOrder.id);
      await loadReports(reportTarget.id);
    } catch (e) {
      if ((e as { errorFields?: unknown }).errorFields) return;
      message.error(extractError(e));
    }
  };

  const submitCreateWorkOrder = async () => {
    if (!selectedOrder) return;
    try {
      const values = await createForm.validateFields();
      await api.post('/api/mes-work-orders', { productionOrderId: selectedOrder.id, ...values });
      message.success('工单已创建');
      setCreateOpen(false);
      createForm.resetFields();
      await loadWorkOrders(selectedOrder.id);
    } catch (e) {
      if ((e as { errorFields?: unknown }).errorFields) return;
      message.error(extractError(e));
    }
  };

  const orderColumns = useMemo(() => [
    { title: '生产订单号', dataIndex: 'orderNumber', width: 180 },
    { title: '物料编码', dataIndex: 'materialCode', width: 140 },
    { title: '数量', dataIndex: 'quantity', width: 90 },
    { title: '状态', dataIndex: 'status', width: 100, render: (_: unknown, record: ProductionOrderDto) => orderStatusTag(record.status) },
    {
      title: '计划开始',
      dataIndex: 'plannedStartDate',
      width: 180,
      render: (value: string) => (value ? new Date(value).toLocaleString() : '-'),
    },
    {
      title: '操作',
      key: 'actions',
      width: 280,
      render: (_: unknown, record: ProductionOrderDto) => (
        <Space size={4}>
          {record.status === 'Draft' && canRelease && (
            <Popconfirm title="下达该生产订单？" onConfirm={() => runOrderAction(record, 'release', '已下达')}>
              <a>下达</a>
            </Popconfirm>
          )}
          {record.status === 'Released' && canStart && (
            <Popconfirm title="开工该生产订单？" onConfirm={() => runOrderAction(record, 'start', '已开工')}>
              <a>开工</a>
            </Popconfirm>
          )}
          {record.status === 'InProduction' && canComplete && (
            <Popconfirm title="确认完工（需全部工单完工）？" onConfirm={() => runOrderAction(record, 'complete', '已完工')}>
              <a>完工</a>
            </Popconfirm>
          )}
          <a onClick={() => setSelectedOrder(record)}>工单</a>
        </Space>
      ),
    },
  ], [canRelease, canStart, canComplete, selectedOrder]);

  const workOrderColumns = [
    { title: '工序', dataIndex: 'operationCode', width: 90 },
    { title: '工序名称', dataIndex: 'operationName', width: 120 },
    { title: '计划', dataIndex: 'plannedQuantity', width: 70 },
    { title: '已报工', dataIndex: 'completedQuantity', width: 80 },
    { title: '合格', dataIndex: 'qualifiedQuantity', width: 70 },
    { title: '状态', dataIndex: 'status', width: 90, render: (_: unknown, record: WorkOrderDto) => workOrderStatusTag(record.status) },
    {
      title: '操作',
      key: 'actions',
      render: (_: unknown, record: WorkOrderDto) => (
        <Space size={4}>
          {record.status === 'Planned' && (
            <a onClick={() => runWorkOrderAction(record, 'start', '工单已开工')}>开工</a>
          )}
          {record.status === 'InProgress' && hasPermission('MesWorkOrder.Report') && (
            <a onClick={() => { setReportTarget(record); reportForm.resetFields(); }}>报工</a>
          )}
          {record.status === 'InProgress' && hasPermission('MesWorkOrder.Complete') && (
            <Popconfirm title="确认工单完工？" onConfirm={() => runWorkOrderAction(record, 'complete', '工单已完工')}>
              <a>完工</a>
            </Popconfirm>
          )}
          <a onClick={() => void loadReports(record.id)}>报工记录</a>
        </Space>
      ),
    },
  ];

  return (
    <Space direction="vertical" style={{ width: '100%' }} size={16}>
      <Card
        title="MES 生产订单（PalORM 执行闭环）"
        extra={<Button onClick={() => void loadOrders()} loading={loading}>刷新</Button>}
      >
        <Table<ProductionOrderDto>
          rowKey="id"
          size="small"
          loading={loading}
          dataSource={orders}
          columns={orderColumns}
          pagination={{ pageSize: 10 }}
          expandable={{
            expandedRowRender: (record) => (
              <Descriptions size="small" column={3}>
                <Descriptions.Item label="创建时间">{new Date((record as ProductionOrderDto & { creationTime?: string }).creationTime ?? '').toLocaleString() || '-'}</Descriptions.Item>
                <Descriptions.Item label="组织">{((record as ProductionOrderDto & { organizationId?: string }).organizationId) ?? '-'}</Descriptions.Item>
                <Descriptions.Item label="并发戳">{record.concurrencyStamp}</Descriptions.Item>
              </Descriptions>
            ),
          }}
        />
      </Card>

      <Drawer
        title={selectedOrder ? `工单 - ${selectedOrder.orderNumber}` : '工单'}
        open={selectedOrder !== null}
        width={900}
        onClose={() => setSelectedOrder(null)}
        destroyOnClose
      >
        <Space direction="vertical" style={{ width: '100%' }} size={16}>
          {canManageWorkOrders && (
            <Button type="primary" onClick={() => setCreateOpen(true)}>新建工单</Button>
          )}
          <Table<WorkOrderDto>
            rowKey="id"
            size="small"
            loading={workOrdersLoading}
            dataSource={workOrders}
            columns={workOrderColumns}
            pagination={false}
            locale={{ emptyText: '暂无工单（生产订单下达后可创建工单）' }}
            expandable={{
              expandedRowRender: (record) => (
                <Table<OperationReportDto>
                  rowKey="id"
                  size="small"
                  pagination={false}
                  dataSource={reports[record.id] ?? []}
                  locale={{ emptyText: '暂无报工记录' }}
                  columns={[
                    { title: '报工数量', dataIndex: 'quantity', width: 100 },
                    { title: '合格数量', dataIndex: 'qualifiedQuantity', width: 100 },
                    { title: '备注', dataIndex: 'note', render: (value?: string) => value ?? '-' },
                    { title: '时间', dataIndex: 'reportedAt', width: 180, render: (value: string) => new Date(value).toLocaleString() },
                  ]}
                />
              ),
              onExpand: (expanded, record) => {
                if (expanded) void loadReports(record.id);
              },
            }}
          />
        </Space>
      </Drawer>

      <Modal
        title="新建工单"
        open={createOpen}
        onOk={() => void submitCreateWorkOrder()}
        onCancel={() => setCreateOpen(false)}
        destroyOnClose
      >
        <Form form={createForm} layout="vertical">
          <Form.Item name="operationCode" label="工序编码" rules={[{ required: true }]}>
            <Input placeholder="如 OP-10" />
          </Form.Item>
          <Form.Item name="operationName" label="工序名称" rules={[{ required: true }]}>
            <Input placeholder="如 下料" />
          </Form.Item>
          <Form.Item name="plannedQuantity" label="计划数量" rules={[{ required: true }]}>
            <InputNumber min={1} style={{ width: '100%' }} />
          </Form.Item>
        </Form>
      </Modal>

      <Modal
        title={reportTarget ? `报工 - ${reportTarget.operationName}` : '报工'}
        open={reportTarget !== null}
        onOk={() => void submitReport()}
        onCancel={() => setReportTarget(null)}
        destroyOnClose
      >
        <Form form={reportForm} layout="vertical" initialValues={{ qualifiedQuantity: 0 }}>
          <Form.Item name="quantity" label="报工数量" rules={[{ required: true }]}>
            <InputNumber min={1} style={{ width: '100%' }} />
          </Form.Item>
          <Form.Item name="qualifiedQuantity" label="合格数量" rules={[{ required: true }]}>
            <InputNumber min={0} style={{ width: '100%' }} />
          </Form.Item>
          <Form.Item name="note" label="备注">
            <Input.TextArea rows={2} />
          </Form.Item>
          {reportTarget && (
            <Typography.Text type="secondary">
              当前已报工 {reportTarget.completedQuantity} / 计划 {reportTarget.plannedQuantity}
            </Typography.Text>
          )}
        </Form>
      </Modal>

      {orders.length === 0 && !loading && (
        <Empty description="暂无生产订单" image={Empty.PRESENTED_IMAGE_SIMPLE} />
      )}
    </Space>
  );
}
