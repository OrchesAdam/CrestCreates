import React, { useCallback, useEffect, useState } from 'react';
import {
  Button, Card, DatePicker, Form, Input, InputNumber, message, Modal, Popconfirm, Select, Space,
  Table, Tabs, Tag,
} from 'antd';
import dayjs, { type Dayjs } from 'dayjs';
import { api, extractError, unwrap } from '../../api/client';
import { useAuth } from '../../auth/AuthContext';

interface LeadDto {
  id: string; code: string; name: string; source: string; contactName: string; contactPhone?: string;
  ownerUserId?: string; status: string; opportunityId?: string;
}
interface OpportunityDto {
  id: string; code: string; name: string; customerId: string; leadId?: string;
  estimatedAmount: number; ownerUserId?: string; status: string;
}
interface QuoteDto {
  id: string; quoteNumber: string; opportunityId: string; amount: number; validUntil: string; status: string;
}
interface ContractDto {
  id: string; contractNumber: string; opportunityId: string; quoteId: string; amount: number;
  signedAt?: string; status: string;
}
interface CustomerOption { id: string; code: string; name: string; }

const leadStatusTag = (status: string) => {
  switch (status) {
    case 'Qualified': return <Tag color="blue">已合格</Tag>;
    case 'Converted': return <Tag color="success">已转化</Tag>;
    case 'Disqualified': return <Tag>已淘汰</Tag>;
    default: return <Tag>新线索</Tag>;
  }
};

const opportunityStatusTag = (status: string) => {
  switch (status) {
    case 'Won': return <Tag color="success">已赢单</Tag>;
    case 'Lost': return <Tag>已输单</Tag>;
    default: return <Tag color="processing">跟进中</Tag>;
  }
};

const quoteStatusTag = (status: string) => {
  switch (status) {
    case 'Submitted': return <Tag color="blue">已提交</Tag>;
    case 'Accepted': return <Tag color="success">已接受</Tag>;
    case 'Rejected': return <Tag>已拒绝</Tag>;
    default: return <Tag>草稿</Tag>;
  }
};

const contractStatusTag = (status: string) => {
  switch (status) {
    case 'Active': return <Tag color="success">生效中</Tag>;
    case 'Terminated': return <Tag>已终止</Tag>;
    default: return <Tag>草稿</Tag>;
  }
};

const money = (value: number) => value?.toLocaleString(undefined, { minimumFractionDigits: 2, maximumFractionDigits: 2 });

export default function CrmPage() {
  const { hasPermission } = useAuth();
  const [leads, setLeads] = useState<LeadDto[]>([]);
  const [opportunities, setOpportunities] = useState<OpportunityDto[]>([]);
  const [quotes, setQuotes] = useState<QuoteDto[]>([]);
  const [contracts, setContracts] = useState<ContractDto[]>([]);
  const [customers, setCustomers] = useState<CustomerOption[]>([]);
  const [loading, setLoading] = useState(false);

  const [leadForm] = Form.useForm();
  const [convertForm] = Form.useForm();
  const [quoteForm] = Form.useForm();
  const [contractForm] = Form.useForm();
  const [leadModalOpen, setLeadModalOpen] = useState(false);
  const [convertTarget, setConvertTarget] = useState<LeadDto | null>(null);
  const [quoteModalOpen, setQuoteModalOpen] = useState(false);
  const [contractModalOpen, setContractModalOpen] = useState(false);

  const loadAll = useCallback(async () => {
    setLoading(true);
    try {
      const [leadResponse, opportunityResponse, quoteResponse, contractResponse] = await Promise.all([
        api.get('/api/crm-pipeline/leads'),
        api.get('/api/crm-pipeline/opportunities'),
        api.get('/api/crm-sales/quotes'),
        api.get('/api/crm-sales/contracts'),
      ]);
      setLeads(unwrap<LeadDto[]>(leadResponse.data) ?? []);
      setOpportunities(unwrap<OpportunityDto[]>(opportunityResponse.data) ?? []);
      setQuotes(unwrap<QuoteDto[]>(quoteResponse.data) ?? []);
      setContracts(unwrap<ContractDto[]>(contractResponse.data) ?? []);
    } catch (e) {
      message.error(extractError(e));
    } finally {
      setLoading(false);
    }
  }, []);

  useEffect(() => {
    void loadAll();
    const loadCustomers = async () => {
      try {
        const response = await api.get('/api/customer/all');
        setCustomers(unwrap<CustomerOption[]>(response.data) ?? []);
      } catch {
        setCustomers([]);
      }
    };
    void loadCustomers();
  }, [loadAll]);

  const runAction = async (route: string, success: string) => {
    try {
      await api.post(route);
      message.success(success);
      await loadAll();
    } catch (e) {
      message.error(extractError(e));
    }
  };

  const submitLead = async () => {
    try {
      const values = await leadForm.validateFields();
      await api.post('/api/crm-pipeline/leads', values);
      message.success('线索已创建');
      setLeadModalOpen(false);
      leadForm.resetFields();
      await loadAll();
    } catch (e) {
      if ((e as { errorFields?: unknown }).errorFields) return;
      message.error(extractError(e));
    }
  };

  const submitConvert = async () => {
    if (!convertTarget) return;
    try {
      const values = await convertForm.validateFields();
      await api.post(`/api/crm-pipeline/leads/${convertTarget.id}/convert`, values);
      message.success('已转化商机');
      setConvertTarget(null);
      convertForm.resetFields();
      await loadAll();
    } catch (e) {
      if ((e as { errorFields?: unknown }).errorFields) return;
      message.error(extractError(e));
    }
  };

  const submitQuote = async () => {
    try {
      const values = await quoteForm.validateFields();
      await api.post('/api/crm-sales/quotes', {
        quoteNumber: values.quoteNumber,
        opportunityId: values.opportunityId,
        amount: values.amount,
        validUntil: (values.validUntil as Dayjs).toISOString(),
      });
      message.success('报价已创建');
      setQuoteModalOpen(false);
      quoteForm.resetFields();
      await loadAll();
    } catch (e) {
      if ((e as { errorFields?: unknown }).errorFields) return;
      message.error(extractError(e));
    }
  };

  const submitContract = async () => {
    try {
      const values = await contractForm.validateFields();
      await api.post('/api/crm-sales/contracts', values);
      message.success('合同已创建');
      setContractModalOpen(false);
      contractForm.resetFields();
      await loadAll();
    } catch (e) {
      if ((e as { errorFields?: unknown }).errorFields) return;
      message.error(extractError(e));
    }
  };

  const leadColumns = [
    { title: '线索编码', dataIndex: 'code', width: 150 },
    { title: '名称', dataIndex: 'name' },
    { title: '来源', dataIndex: 'source', width: 100 },
    { title: '联系人', dataIndex: 'contactName', width: 100 },
    { title: '电话', dataIndex: 'contactPhone', width: 130 },
    { title: '状态', dataIndex: 'status', width: 90, render: (_: unknown, record: LeadDto) => leadStatusTag(record.status) },
    {
      title: '操作',
      key: 'actions',
      width: 200,
      render: (_: unknown, record: LeadDto) => (
        <Space size={8}>
          {record.status === 'New' && hasPermission('CrmLead.Qualify') && (
            <a onClick={() => runAction(`/api/crm-pipeline/leads/${record.id}/qualify`, '线索已合格')}>合格</a>
          )}
          {(record.status === 'New' || record.status === 'Qualified') && hasPermission('CrmLead.Disqualify') && (
            <Popconfirm title="确认淘汰该线索？" onConfirm={() => runAction(`/api/crm-pipeline/leads/${record.id}/disqualify`, '线索已淘汰')}>
              <a>淘汰</a>
            </Popconfirm>
          )}
          {record.status === 'Qualified' && hasPermission('CrmLead.Convert') && (
            <a onClick={() => { setConvertTarget(record); convertForm.resetFields(); }}>转化</a>
          )}
        </Space>
      ),
    },
  ];

  const opportunityColumns = [
    { title: '商机编码', dataIndex: 'code', width: 170 },
    { title: '名称', dataIndex: 'name' },
    { title: '预估金额', dataIndex: 'estimatedAmount', width: 130, render: (value: number) => money(value) },
    { title: '状态', dataIndex: 'status', width: 90, render: (_: unknown, record: OpportunityDto) => opportunityStatusTag(record.status) },
    {
      title: '操作',
      key: 'actions',
      width: 90,
      render: (_: unknown, record: OpportunityDto) => (record.status === 'Open' && hasPermission('CrmOpportunity.Lose') ? (
        <Popconfirm title="确认输单？" onConfirm={() => runAction(`/api/crm-pipeline/opportunities/${record.id}/lose`, '商机已输单')}>
          <a>输单</a>
        </Popconfirm>
      ) : null),
    },
  ];

  const quoteColumns = [
    { title: '报价单号', dataIndex: 'quoteNumber', width: 170 },
    { title: '金额', dataIndex: 'amount', width: 130, render: (value: number) => money(value) },
    { title: '有效期至', dataIndex: 'validUntil', width: 180, render: (value: string) => new Date(value).toLocaleDateString() },
    { title: '状态', dataIndex: 'status', width: 90, render: (_: unknown, record: QuoteDto) => quoteStatusTag(record.status) },
    {
      title: '操作',
      key: 'actions',
      width: 170,
      render: (_: unknown, record: QuoteDto) => (
        <Space size={8}>
          {record.status === 'Draft' && hasPermission('CrmQuote.Submit') && (
            <a onClick={() => runAction(`/api/crm-sales/quotes/${record.id}/submit`, '报价已提交')}>提交</a>
          )}
          {record.status === 'Submitted' && hasPermission('CrmQuote.Accept') && (
            <a onClick={() => runAction(`/api/crm-sales/quotes/${record.id}/accept`, '报价已接受')}>接受</a>
          )}
          {record.status === 'Submitted' && hasPermission('CrmQuote.Reject') && (
            <Popconfirm title="确认拒绝该报价？" onConfirm={() => runAction(`/api/crm-sales/quotes/${record.id}/reject`, '报价已拒绝')}>
              <a>拒绝</a>
            </Popconfirm>
          )}
        </Space>
      ),
    },
  ];

  const contractColumns = [
    { title: '合同编号', dataIndex: 'contractNumber', width: 170 },
    { title: '金额', dataIndex: 'amount', width: 130, render: (value: number) => money(value) },
    { title: '签署时间', dataIndex: 'signedAt', width: 180, render: (value?: string) => (value ? new Date(value).toLocaleString() : '-') },
    { title: '状态', dataIndex: 'status', width: 90, render: (_: unknown, record: ContractDto) => contractStatusTag(record.status) },
    {
      title: '操作',
      key: 'actions',
      width: 130,
      render: (_: unknown, record: ContractDto) => (
        <Space size={8}>
          {record.status === 'Draft' && hasPermission('CrmContract.Activate') && (
            <a onClick={() => runAction(`/api/crm-sales/contracts/${record.id}/activate`, '合同已生效')}>生效</a>
          )}
          {record.status === 'Active' && hasPermission('CrmContract.Terminate') && (
            <Popconfirm title="确认终止合同？" onConfirm={() => runAction(`/api/crm-sales/contracts/${record.id}/terminate`, '合同已终止')}>
              <a>终止</a>
            </Popconfirm>
          )}
        </Space>
      ),
    },
  ];

  const acceptedQuotes = quotes.filter((quote) => quote.status === 'Accepted');
  const openOpportunities = opportunities.filter((opportunity) => opportunity.status === 'Open');

  return (
    <Card title="CRM 销售漏斗（线索 → 商机 → 报价 → 合同）" extra={<Button onClick={() => void loadAll()} loading={loading}>刷新</Button>}>
      <Tabs
        items={[
          {
            key: 'leads',
            label: '线索',
            children: (
              <Space direction="vertical" style={{ width: '100%' }} size={12}>
                {hasPermission('CrmLead.Create') && (
                  <Button type="primary" onClick={() => setLeadModalOpen(true)}>新建线索</Button>
                )}
                <Table<LeadDto> rowKey="id" size="small" loading={loading} dataSource={leads} columns={leadColumns} pagination={{ pageSize: 10 }} />
              </Space>
            ),
          },
          {
            key: 'opportunities',
            label: '商机',
            children: (
              <Table<OpportunityDto> rowKey="id" size="small" loading={loading} dataSource={opportunities} columns={opportunityColumns} pagination={{ pageSize: 10 }} />
            ),
          },
          {
            key: 'quotes',
            label: '报价',
            children: (
              <Space direction="vertical" style={{ width: '100%' }} size={12}>
                {hasPermission('CrmQuote.Create') && (
                  <Button type="primary" onClick={() => setQuoteModalOpen(true)} disabled={openOpportunities.length === 0}>新建报价</Button>
                )}
                <Table<QuoteDto> rowKey="id" size="small" loading={loading} dataSource={quotes} columns={quoteColumns} pagination={{ pageSize: 10 }} />
              </Space>
            ),
          },
          {
            key: 'contracts',
            label: '合同',
            children: (
              <Space direction="vertical" style={{ width: '100%' }} size={12}>
                {hasPermission('CrmContract.Create') && (
                  <Button type="primary" onClick={() => setContractModalOpen(true)} disabled={acceptedQuotes.length === 0}>新建合同</Button>
                )}
                <Table<ContractDto> rowKey="id" size="small" loading={loading} dataSource={contracts} columns={contractColumns} pagination={{ pageSize: 10 }} />
              </Space>
            ),
          },
        ]}
      />

      <Modal title="新建线索" open={leadModalOpen} onOk={() => void submitLead()} onCancel={() => setLeadModalOpen(false)} destroyOnClose>
        <Form form={leadForm} layout="vertical">
          <Form.Item name="code" label="线索编码" rules={[{ required: true }]}>
            <Input placeholder="如 CRM-LD-1001" />
          </Form.Item>
          <Form.Item name="name" label="名称" rules={[{ required: true }]}>
            <Input />
          </Form.Item>
          <Form.Item name="source" label="来源" rules={[{ required: true }]}>
            <Input placeholder="展会 / 官网 / 转介绍" />
          </Form.Item>
          <Form.Item name="contactName" label="联系人" rules={[{ required: true }]}>
            <Input />
          </Form.Item>
          <Form.Item name="contactPhone" label="电话">
            <Input />
          </Form.Item>
        </Form>
      </Modal>

      <Modal
        title={convertTarget ? `转化线索 - ${convertTarget.code}` : '转化线索'}
        open={convertTarget !== null}
        onOk={() => void submitConvert()}
        onCancel={() => setConvertTarget(null)}
        destroyOnClose
      >
        <Form form={convertForm} layout="vertical" initialValues={{ estimatedAmount: 0 }}>
          <Form.Item name="customerId" label="关联客户" rules={[{ required: true }]}>
            <Select
              showSearch
              optionFilterProp="label"
              placeholder="选择客户"
              options={customers.map((customer) => ({ value: customer.id, label: `${customer.code} ${customer.name}` }))}
            />
          </Form.Item>
          <Form.Item name="estimatedAmount" label="预估金额" rules={[{ required: true }]}>
            <InputNumber min={0} style={{ width: '100%' }} />
          </Form.Item>
        </Form>
      </Modal>

      <Modal title="新建报价" open={quoteModalOpen} onOk={() => void submitQuote()} onCancel={() => setQuoteModalOpen(false)} destroyOnClose>
        <Form form={quoteForm} layout="vertical">
          <Form.Item name="opportunityId" label="商机" rules={[{ required: true }]}>
            <Select
              showSearch
              optionFilterProp="label"
              placeholder="选择跟进中的商机"
              options={openOpportunities.map((opportunity) => ({ value: opportunity.id, label: `${opportunity.code} ${opportunity.name}` }))}
            />
          </Form.Item>
          <Form.Item name="quoteNumber" label="报价单号" rules={[{ required: true }]}>
            <Input placeholder="如 QT-2026-001" />
          </Form.Item>
          <Form.Item name="amount" label="金额" rules={[{ required: true }]}>
            <InputNumber min={0} style={{ width: '100%' }} />
          </Form.Item>
          <Form.Item name="validUntil" label="有效期至" rules={[{ required: true }]}>
            <DatePicker style={{ width: '100%' }} disabledDate={(current) => current.isBefore(dayjs(), 'day')} />
          </Form.Item>
        </Form>
      </Modal>

      <Modal title="新建合同" open={contractModalOpen} onOk={() => void submitContract()} onCancel={() => setContractModalOpen(false)} destroyOnClose>
        <Form form={contractForm} layout="vertical">
          <Form.Item name="quoteId" label="已接受报价" rules={[{ required: true }]}>
            <Select
              showSearch
              optionFilterProp="label"
              placeholder="选择已接受的报价"
              options={acceptedQuotes.map((quote) => ({ value: quote.id, label: `${quote.quoteNumber}（${money(quote.amount)}）` }))}
            />
          </Form.Item>
          <Form.Item name="contractNumber" label="合同编号" rules={[{ required: true }]}>
            <Input placeholder="如 CT-2026-001" />
          </Form.Item>
        </Form>
      </Modal>
    </Card>
  );
}
