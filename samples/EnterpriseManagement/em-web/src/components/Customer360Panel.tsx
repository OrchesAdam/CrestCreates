import React, { useEffect, useState } from 'react';
import { Button, Descriptions, Drawer, Empty, message, Table, Tag, Typography } from 'antd';
import { api, extractError, unwrap } from '../api/client';
import { useAuth } from '../auth/AuthContext';

interface OpportunityDto {
  id: string; code: string; name: string; estimatedAmount: number; status: string;
}
interface QuoteDto {
  id: string; quoteNumber: string; amount: number; validUntil: string; status: string;
}
interface ContractDto {
  id: string; contractNumber: string; amount: number; signedAt?: string; status: string;
}
interface Customer360Dto {
  customerId: string; code: string; name: string; contactName?: string; phone?: string; email?: string;
  creditLimit: number; ownerUserId?: string;
  opportunities: OpportunityDto[];
  quotes: QuoteDto[];
  contracts: ContractDto[];
}

const statusTag = (status: string) => {
  switch (status) {
    case 'Won': case 'Accepted': case 'Active': return <Tag color="success">{status}</Tag>;
    case 'Lost': case 'Rejected': case 'Terminated': return <Tag>{status}</Tag>;
    case 'Submitted': return <Tag color="blue">{status}</Tag>;
    default: return <Tag color="processing">{status}</Tag>;
  }
};

const money = (value: number) => value?.toLocaleString(undefined, { minimumFractionDigits: 2, maximumFractionDigits: 2 });

export default function Customer360Panel({ customerId, customerLabel }: { customerId: string; customerLabel?: string }) {
  const { hasPermission } = useAuth();
  const canRead = hasPermission('CrmCustomer360.Get');
  const [open, setOpen] = useState(false);
  const [data, setData] = useState<Customer360Dto | null>(null);
  const [loading, setLoading] = useState(false);

  useEffect(() => {
    if (!open) return;
    const load = async () => {
      setLoading(true);
      try {
        const response = await api.get(`/api/crm-customer360/${customerId}`);
        setData(unwrap<Customer360Dto>(response.data) ?? null);
      } catch (e) {
        message.error(extractError(e));
        setData(null);
      } finally {
        setLoading(false);
      }
    };
    void load();
  }, [open, customerId]);

  if (!canRead) return null;

  return (
    <>
      <a onClick={() => setOpen(true)}>CRM 360</a>
      <Drawer
        title={`客户 360 - ${customerLabel ?? customerId}`}
        open={open}
        width={880}
        onClose={() => setOpen(false)}
        destroyOnClose
      >
        {!data && !loading && <Empty description="暂无 CRM 数据" image={Empty.PRESENTED_IMAGE_SIMPLE} />}
        {data && (
          <div style={{ display: 'flex', flexDirection: 'column', gap: 16 }}>
            <Descriptions size="small" column={2} bordered>
              <Descriptions.Item label="客户编码">{data.code}</Descriptions.Item>
              <Descriptions.Item label="客户名称">{data.name}</Descriptions.Item>
              <Descriptions.Item label="联系人">{data.contactName ?? '-'}</Descriptions.Item>
              <Descriptions.Item label="电话">{data.phone ?? '-'}</Descriptions.Item>
              <Descriptions.Item label="邮箱">{data.email ?? '-'}</Descriptions.Item>
              <Descriptions.Item label="信用额度">{money(data.creditLimit)}</Descriptions.Item>
              <Descriptions.Item label="负责人" span={2}>{data.ownerUserId ?? '未设置'}</Descriptions.Item>
            </Descriptions>

            <Typography.Text strong>商机（{data.opportunities.length}）</Typography.Text>
            <Table<OpportunityDto>
              rowKey="id" size="small" pagination={false} dataSource={data.opportunities}
              columns={[
                { title: '编码', dataIndex: 'code', width: 170 },
                { title: '名称', dataIndex: 'name' },
                { title: '预估金额', dataIndex: 'estimatedAmount', width: 120, render: (value: number) => money(value) },
                { title: '状态', dataIndex: 'status', width: 90, render: (value: string) => statusTag(value) },
              ]}
            />

            <Typography.Text strong>报价（{data.quotes.length}）</Typography.Text>
            <Table<QuoteDto>
              rowKey="id" size="small" pagination={false} dataSource={data.quotes}
              columns={[
                { title: '报价单号', dataIndex: 'quoteNumber', width: 170 },
                { title: '金额', dataIndex: 'amount', width: 120, render: (value: number) => money(value) },
                { title: '有效期至', dataIndex: 'validUntil', width: 140, render: (value: string) => new Date(value).toLocaleDateString() },
                { title: '状态', dataIndex: 'status', width: 90, render: (value: string) => statusTag(value) },
              ]}
            />

            <Typography.Text strong>合同（{data.contracts.length}）</Typography.Text>
            <Table<ContractDto>
              rowKey="id" size="small" pagination={false} dataSource={data.contracts}
              columns={[
                { title: '合同编号', dataIndex: 'contractNumber', width: 170 },
                { title: '金额', dataIndex: 'amount', width: 120, render: (value: number) => money(value) },
                { title: '签署时间', dataIndex: 'signedAt', width: 170, render: (value?: string) => (value ? new Date(value).toLocaleString() : '-') },
                { title: '状态', dataIndex: 'status', width: 90, render: (value: string) => statusTag(value) },
              ]}
            />
          </div>
        )}
      </Drawer>
    </>
  );
}
