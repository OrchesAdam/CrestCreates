import React, { useCallback, useEffect, useState } from 'react';
import { Alert, Button, Card, Form, Input, InputNumber, message, Modal, Space, Table, Tag } from 'antd';
import { api, extractError, unwrap } from '../../api/client';
import { useAuth } from '../../auth/AuthContext';

interface ExpenseDto {
  id: string;
  claimantId: string;
  title: string;
  amount: number;
  notes?: string;
  status: 'Draft' | 'PendingApproval' | 'Approved' | 'Rejected';
  approverId?: string;
  decisionComment?: string;
  decidedAt?: string;
  creationTime: string;
}

const money = (value: number) => value?.toLocaleString(undefined, { minimumFractionDigits: 2, maximumFractionDigits: 2 });

const statusTag = (status: ExpenseDto['status']) => {
  switch (status) {
    case 'PendingApproval': return <Tag color="blue">审批中</Tag>;
    case 'Approved': return <Tag color="success">已批准</Tag>;
    case 'Rejected': return <Tag color="error">已驳回</Tag>;
    default: return <Tag>草稿</Tag>;
  }
};

export default function ExpenseList() {
  const { hasPermission } = useAuth();
  const [items, setItems] = useState<ExpenseDto[]>([]);
  const [loading, setLoading] = useState(false);
  const [form] = Form.useForm();
  const [createOpen, setCreateOpen] = useState(false);

  const load = useCallback(async () => {
    setLoading(true);
    try {
      const response = await api.get('/api/oa-expenses');
      setItems(unwrap<ExpenseDto[]>(response.data) ?? []);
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
      await api.post('/api/oa-expenses', values);
      message.success('报销单已创建，可在列表中提交审批');
      setCreateOpen(false);
      form.resetFields();
      await load();
    } catch (e) {
      if ((e as { errorFields?: unknown }).errorFields) return;
      message.error(extractError(e));
    }
  };

  const submitClaim = async (id: string) => {
    try {
      await api.post(`/api/oa-expenses/${id}/submit`);
      message.success('已提交审批，结果由审批中心异步回写');
      await load();
    } catch (e) {
      message.error(extractError(e));
    }
  };

  return (
    <Card
      title="费用报销"
      extra={(
        <Space>
          <Button onClick={() => void load()} loading={loading}>刷新</Button>
          {hasPermission('OaExpenseClaim.Create') && (
            <Button type="primary" onClick={() => { form.resetFields(); setCreateOpen(true); }}>新建报销</Button>
          )}
        </Space>
      )}
    >
      <Alert
        type="info"
        showIcon
        style={{ marginBottom: 12 }}
        message="报销提交后进入审批中心，由 oa-approver 审批；批准后进入财务往来台账。"
      />
      <Table<ExpenseDto>
        rowKey="id"
        size="small"
        loading={loading}
        dataSource={items}
        pagination={{ pageSize: 10 }}
        columns={[
          { title: '报销事由', dataIndex: 'title' },
          { title: '金额', dataIndex: 'amount', width: 130, render: (value: number) => money(value) },
          { title: '备注', dataIndex: 'notes', width: 200, render: (value?: string) => value ?? '-' },
          { title: '状态', dataIndex: 'status', width: 90, render: (value: ExpenseDto['status']) => statusTag(value) },
          { title: '审批人', dataIndex: 'approverId', width: 170, render: (value?: string) => value ?? '-' },
          { title: '审批意见', dataIndex: 'decisionComment', width: 180, render: (value?: string) => value ?? '-' },
          {
            title: '操作', key: 'actions', width: 100,
            render: (_: unknown, record) => (
              record.status === 'Draft' && hasPermission('OaExpenseClaim.Submit')
                ? <a onClick={() => void submitClaim(record.id)}>提交审批</a>
                : null
            ),
          },
        ]}
      />

      <Modal title="新建报销" open={createOpen} onOk={() => void submitCreate()} onCancel={() => setCreateOpen(false)} destroyOnClose>
        <Form form={form} layout="vertical">
          <Form.Item name="title" label="报销事由" rules={[{ required: true }]}>
            <Input maxLength={200} />
          </Form.Item>
          <Form.Item name="amount" label="金额" rules={[{ required: true }]}>
            <InputNumber min={0.01} precision={2} style={{ width: '100%' }} />
          </Form.Item>
          <Form.Item name="notes" label="备注">
            <Input.TextArea rows={3} maxLength={1000} showCount />
          </Form.Item>
        </Form>
      </Modal>
    </Card>
  );
}
