import React, { useCallback, useEffect, useState } from 'react';
import { Alert, Button, Card, DatePicker, Form, Input, InputNumber, message, Modal, Select, Space, Table, Tag } from 'antd';
import dayjs, { type Dayjs } from 'dayjs';
import { api, extractError, unwrap } from '../../api/client';
import { useAuth } from '../../auth/AuthContext';

interface LeaveDto {
  id: string;
  requesterId: string;
  leaveType: 'Annual' | 'Sick' | 'Personal';
  startDate: string;
  endDate: string;
  days: number;
  reason: string;
  status: 'Draft' | 'PendingApproval' | 'Approved' | 'Rejected';
  approverId?: string;
  decisionComment?: string;
  decidedAt?: string;
  creationTime: string;
}

const typeLabel: Record<LeaveDto['leaveType'], string> = { Annual: '年假', Sick: '病假', Personal: '事假' };

const statusTag = (status: LeaveDto['status']) => {
  switch (status) {
    case 'PendingApproval': return <Tag color="blue">审批中</Tag>;
    case 'Approved': return <Tag color="success">已批准</Tag>;
    case 'Rejected': return <Tag color="error">已驳回</Tag>;
    default: return <Tag>草稿</Tag>;
  }
};

export default function LeaveList() {
  const { hasPermission } = useAuth();
  const [items, setItems] = useState<LeaveDto[]>([]);
  const [loading, setLoading] = useState(false);
  const [form] = Form.useForm();
  const [createOpen, setCreateOpen] = useState(false);

  const load = useCallback(async () => {
    setLoading(true);
    try {
      const response = await api.get('/api/oa-leave-requests');
      setItems(unwrap<LeaveDto[]>(response.data) ?? []);
    } catch (e) {
      message.error(extractError(e));
    } finally {
      setLoading(false);
    }
  }, []);

  useEffect(() => {
    void load();
  }, [load]);

  const submitCreate = async () => {
    try {
      const values = await form.validateFields();
      const [start, end] = values.period as [Dayjs, Dayjs];
      await api.post('/api/oa-leave-requests', {
        leaveType: values.leaveType,
        startDate: start.toISOString(),
        endDate: end.toISOString(),
        days: values.days,
        reason: values.reason,
      });
      message.success('请假单已创建，可在列表中提交审批');
      setCreateOpen(false);
      form.resetFields();
      await load();
    } catch (e) {
      if ((e as { errorFields?: unknown }).errorFields) return;
      message.error(extractError(e));
    }
  };

  const submitRequest = async (id: string) => {
    try {
      await api.post(`/api/oa-leave-requests/${id}/submit`);
      message.success('已提交审批，结果由审批中心异步回写');
      await load();
    } catch (e) {
      message.error(extractError(e));
    }
  };

  return (
    <Card
      title="请假申请"
      extra={(
        <Space>
          <Button onClick={() => void load()} loading={loading}>刷新</Button>
          {hasPermission('OaLeaveRequest.Create') && (
            <Button type="primary" onClick={() => { form.resetFields(); setCreateOpen(true); }}>新建请假</Button>
          )}
        </Space>
      )}
    >
      <Alert
        type="info"
        showIcon
        style={{ marginBottom: 12 }}
        message="请假提交后进入审批中心，由 oa-approver 处理；批准/驳回结果异步回写状态，申请人可在本页看到。"
      />
      <Table<LeaveDto>
        rowKey="id"
        size="small"
        loading={loading}
        dataSource={items}
        pagination={{ pageSize: 10 }}
        columns={[
          { title: '类型', dataIndex: 'leaveType', width: 80, render: (value: LeaveDto['leaveType']) => typeLabel[value] ?? value },
          {
            title: '期间', key: 'period', width: 220,
            render: (_: unknown, record) =>
              `${new Date(record.startDate).toLocaleDateString()} ~ ${new Date(record.endDate).toLocaleDateString()}`,
          },
          { title: '天数', dataIndex: 'days', width: 80 },
          { title: '事由', dataIndex: 'reason' },
          { title: '状态', dataIndex: 'status', width: 90, render: (value: LeaveDto['status']) => statusTag(value) },
          { title: '审批人', dataIndex: 'approverId', width: 170, render: (value?: string) => value ?? '-' },
          { title: '审批意见', dataIndex: 'decisionComment', width: 180, render: (value?: string) => value ?? '-' },
          {
            title: '操作', key: 'actions', width: 100,
            render: (_: unknown, record) => (
              record.status === 'Draft' && hasPermission('OaLeaveRequest.Submit')
                ? <a onClick={() => void submitRequest(record.id)}>提交审批</a>
                : null
            ),
          },
        ]}
      />

      <Modal title="新建请假" open={createOpen} onOk={() => void submitCreate()} onCancel={() => setCreateOpen(false)} destroyOnClose>
        <Form form={form} layout="vertical" initialValues={{ leaveType: 'Annual', days: 1 }}>
          <Form.Item name="leaveType" label="请假类型" rules={[{ required: true }]}>
            <Select options={[
              { value: 'Annual', label: '年假' },
              { value: 'Sick', label: '病假' },
              { value: 'Personal', label: '事假' },
            ]} />
          </Form.Item>
          <Form.Item name="period" label="请假期间" rules={[{ required: true }]}>
            <DatePicker.RangePicker style={{ width: '100%' }} />
          </Form.Item>
          <Form.Item name="days" label="天数" rules={[{ required: true }]}>
            <InputNumber min={0.5} max={365} step={0.5} style={{ width: '100%' }} />
          </Form.Item>
          <Form.Item name="reason" label="事由" rules={[{ required: true }]}>
            <Input.TextArea rows={3} maxLength={1000} showCount />
          </Form.Item>
        </Form>
      </Modal>
    </Card>
  );
}
