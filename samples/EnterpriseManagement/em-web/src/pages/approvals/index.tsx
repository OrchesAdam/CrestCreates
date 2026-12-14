import { useSearchParams } from 'react-router-dom';
import { money, named, useResources, type Line } from '../../operations/data';
import { useCallback, useEffect, useRef, useState } from 'react';
import {
  ModalForm, PageContainer, ProFormTextArea, ProTable,
  type ActionType, type ProColumns,
} from '@ant-design/pro-components';
import { Alert, Button, Descriptions, Input, message, Modal, Space, Tabs, Tag, Typography } from 'antd';
import { api, extractError, unwrap } from '../../api/client';
import { useAuth } from '../../auth/AuthContext';
import { postDocAction } from '../../components/docUtils';

interface ApprovalTask {
  humanTaskId: string;
  taskType?: 'requisition' | 'leave' | 'expense' | 'agent';
  requisitionNumber?: string;
  reason?: string;
  lines?: (Line & { materialName?: string })[];
  salesOrderNumber?: string;
  documentTitle?: string;
  toolName?: string;
  toolArguments?: string;
  agentSessionId?: string;
  agentRunId?: string;
  agentRound?: number;
  amount: number;
  requesterId: string;
  requesterName?: string;
  createdAt: string;
}

type TaskKind = 'requisition' | 'oa' | 'agent' | 'sales';

const materialKeys = ['materials'] as const;
const emptyKeys = [] as const;
const assistantTitle = (task: ApprovalTask) => task.toolName === 'erp.requisition.draft' ? '助手申请创建请购草稿' : task.documentTitle;
const isOaTask = (task: ApprovalTask) => task.taskType === 'leave' || task.taskType === 'expense';
const isAgentTask = (task: ApprovalTask) => task.taskType === 'agent';

function splitTasks(all: ApprovalTask[], kind: TaskKind): ApprovalTask[] {
  switch (kind) {
    case 'requisition': return all.filter((task) => !isOaTask(task) && !isAgentTask(task));
    case 'oa': return all.filter(isOaTask);
    case 'agent': return all.filter(isAgentTask);
    default: return all;
  }
}

const taskTypeTag = (task: ApprovalTask) => {
  switch (task.taskType) {
    case 'leave': return <Tag color="blue">请假</Tag>;
    case 'expense': return <Tag color="purple">报销</Tag>;
    case 'agent': return <Tag color="gold">助手申请</Tag>;
    case 'requisition': return <Tag color="geekblue">请购</Tag>;
    default: return <Tag>销售</Tag>;
  }
};

const argumentLabels: Record<string, string> = {
  materialCode: '物料编码',
  quantity: '数量',
  unitPrice: '单价',
  amount: '金额',
  notes: '备注',
  title: '标题',
  customerCode: '客户编码',
  days: '天数',
  reason: '事由',
};

function parseArguments(raw?: string): { key: string; value: string }[] {
  if (!raw) return [];
  try {
    const data = JSON.parse(raw) as Record<string, unknown>;
    if (!data || typeof data !== 'object' || Array.isArray(data)) return [];
    return Object.entries(data).map(([key, value]) => ({
      key,
      value: typeof value === 'object' && value !== null ? JSON.stringify(value) : String(value ?? ''),
    }));
  } catch {
    return [];
  }
}

function argumentSummary(raw?: string): string {
  const entries = parseArguments(raw);
  if (entries.length === 0) return '无参数明细';
  return entries.slice(0, 3)
    .map(({ key, value }) => `${argumentLabels[key] ?? key} ${value}`)
    .join(' · ');
}

function ApprovalTasks({ type, onChanged }: { type: TaskKind; onChanged: () => void }) {
  const actionRef = useRef<ActionType>();
  const { hasPermission, userId } = useAuth();
  const [params] = useSearchParams();
  const { data } = useResources(type === 'requisition' ? materialKeys : emptyKeys);
  const reload = () => { window.dispatchEvent(new Event('erp:approval-changed')); actionRef.current?.reload(); onChanged(); };

  const permission = type === 'sales' ? 'SalesApproval' : 'HumanTask';
  const canDecide = hasPermission(`${permission}.Complete`);
  const prefix = type === 'sales' ? '/api/sales-approval' : '/api/approval-center';

  const taskTitle = (task: ApprovalTask) =>
    task.requisitionNumber || task.salesOrderNumber || task.documentTitle || task.toolName || '-';

  const decisionForm = (task: ApprovalTask, action: 'approve' | 'reject') => {
    const label = action === 'approve' ? '批准' : '驳回';
    return (
      <ModalForm<{ comment: string }>
        key={action}
        title={`${label} ${taskTitle(task)}`}
        trigger={
          <Button size="small" type={action === 'approve' ? 'primary' : 'default'} danger={action === 'reject'}>
            {label}
          </Button>
        }
        modalProps={{ destroyOnClose: true }}
        onFinish={(values) => postDocAction(
          `${prefix}/tasks/${encodeURIComponent(task.humanTaskId)}/${action}`,
          action === 'approve' ? '已批准，单据状态更新中' : '已驳回',
          reload,
          { comment: values.comment.trim() },
        )}
      >
        <p>{task.requesterName} · {taskTitle(task)} {task.amount ? task.taskType === 'leave' ? task.amount + ' 天' : money(task.amount) : ''}</p>
        {task.reason && <p>{task.reason}</p>}
        {task.lines?.map((l,i) => <p key={i}>{l.materialName || named(data.materials,l.materialId)} × {l.quantity} · {money(l.unitPrice)} / 单位</p>)}
        <ProFormTextArea
          name="comment"
          label="审批意见"
          rules={[{ required: true, whitespace: true, message: '审批意见必填' }]}
          fieldProps={{ rows: 3, maxLength: 1000, showCount: true }}
        />
      </ModalForm>
    );
  };

  const baseColumns: ProColumns<ApprovalTask>[] = [
    { title: '类型', key: 'type', width: 100, render: (_, task) => taskTypeTag(task) },
    {
      title: '单据 / 请求摘要',
      render: (_, task) =>
        isAgentTask(task) ? (
          <Space direction="vertical" size={2}>
            <span>{assistantTitle(task)}</span>
            <span>
              <Typography.Text type="secondary" style={{ fontSize: 12 }}>
                {argumentSummary(task.toolArguments)}
              </Typography.Text>
            </span>
          </Space>
        ) : (
          <div>{taskTitle(task)}{task.reason && <div><Typography.Text type="secondary">{task.reason}</Typography.Text></div>}</div>
        ),
    },
  ];

  if (type === 'requisition' || type === 'sales') {
    baseColumns.push({
      title: '金额', dataIndex: 'amount', valueType: 'money', width: 130,
    });
  }

  if (type === 'oa') {
    baseColumns.push({
      title: '数量 / 金额', dataIndex: 'amount', width: 130,
      render: (_, task) =>
        task.taskType === 'leave'
          ? `${task.amount} 天`
          : task.amount?.toLocaleString(undefined, { minimumFractionDigits: 2, maximumFractionDigits: 2 }),
    });
  }

  baseColumns.push(
    {
      title: '申请人', width: 130,
      render: (_, task) => task.requesterName || task.requesterId?.slice(0, 8) || '-',
    },
    { title: '提交时间', dataIndex: 'createdAt', valueType: 'dateTime', width: 170 },
  );

  if (canDecide) {
    baseColumns.push({
      title: '操作', valueType: 'option', width: type === 'agent' ? 320 : 170,
      render: (_, task) => task.requesterId === userId ? <Tag>本人申请</Tag> : (
        <Space>
          {isAgentTask(task) && (
            <AgentApprovalDetail task={task} prefix={prefix} reload={reload} />
          )}
          {!isAgentTask(task) && <>{decisionForm(task, 'approve')}{decisionForm(task, 'reject')}</>}
        </Space>
      ),
    });
  }

  return (
    <ProTable<ApprovalTask>
      actionRef={actionRef}
      rowKey="humanTaskId"
      rowClassName={row => row.humanTaskId === params.get('task') ? 'selected-task' : ''}
      columns={baseColumns}
      search={false}
      pagination={{ pageSize: 10, showSizeChanger: true }}
      request={async () => {
        try {
          const resp = await api.get(`${prefix}/tasks`);
          const all = unwrap<ApprovalTask[]>(resp.data) ?? [];
          const data = splitTasks(Array.isArray(all) ? all : [], type);
          const focus = params.get('task');
          data.sort((a,b) => Number(b.humanTaskId === focus) - Number(a.humanTaskId === focus));
          return { data, success: true, total: data.length };
        } catch (e) {
          message.error(extractError(e));
          return { data: [], success: false, total: 0 };
        }
      }}
      toolBarRender={() => []}
    />
  );
}

function AgentApprovalDetail({ task, prefix, reload }: { task: ApprovalTask; prefix: string; reload: () => void }) {
  const [open, setOpen] = useState(false);
  const [comment, setComment] = useState('');
  const [submitting, setSubmitting] = useState<'approve' | 'reject'>();
  const args = parseArguments(task.toolArguments);

  const decide = async (action: 'approve' | 'reject') => {
    if (!comment.trim()) {
      message.warning('请填写审批意见');
      return;
    }
    setSubmitting(action);
    const ok = await postDocAction(
      `${prefix}/tasks/${encodeURIComponent(task.humanTaskId)}/${action}`,
      action === 'approve' ? '已批准，助手将继续处理' : '已驳回',
      reload,
      { comment: comment.trim() },
    );
    setSubmitting(undefined);
    if (ok) {
      setOpen(false);
      setComment('');
    }
  };

  return (
    <>
      <Button size="small" onClick={() => setOpen(true)}>审阅内容</Button>
      <Modal
        title="助手申请详情"
        open={open}
        onCancel={() => setOpen(false)}
        width={680}
        footer={[
          <Button key="reject" danger loading={submitting === 'reject'} onClick={() => void decide('reject')}>
            驳回
          </Button>,
          <Button key="approve" type="primary" loading={submitting === 'approve'} onClick={() => void decide('approve')}>
            批准并继续
          </Button>,
        ]}
      >
        <Space direction="vertical" style={{ width: '100%' }} size={12}>
          <Typography.Title level={5} style={{ margin: 0 }}>{assistantTitle(task)}</Typography.Title>
          <p>申请人 · {task.requesterName || task.requesterId}</p>
          <details><summary>查看执行记录</summary>
          <Descriptions size="small" column={2} bordered>
            <Descriptions.Item label="工具">
              <Tag style={{ fontFamily: 'monospace' }}>{task.toolName}</Tag>
            </Descriptions.Item>
            <Descriptions.Item label="发起人">
              {task.requesterName || task.requesterId?.slice(0, 8) || '-'}
            </Descriptions.Item>
            <Descriptions.Item label="提交时间">
              {task.createdAt ? new Date(task.createdAt).toLocaleString() : '-'}
            </Descriptions.Item>
            <Descriptions.Item label="轮次">{task.agentRound ?? '-'}</Descriptions.Item>
            <Descriptions.Item label="会话">
              <Typography.Text code copyable={{ text: task.agentSessionId }}>
                {(task.agentSessionId ?? '').slice(0, 8)}
              </Typography.Text>
            </Descriptions.Item>
            <Descriptions.Item label="运行">
              <Typography.Text code copyable={{ text: task.agentRunId }}>
                {(task.agentRunId ?? '').slice(0, 8)}
              </Typography.Text>
            </Descriptions.Item>
          </Descriptions></details>
          <div>
            <Typography.Text strong>申请内容</Typography.Text>
            {args.length === 0 ? (
              <div><Typography.Text type="secondary">无参数</Typography.Text></div>
            ) : (
              <Descriptions size="small" column={1} bordered style={{ marginTop: 8 }}>
                {args.map((entry) => (
                  <Descriptions.Item key={entry.key} label={argumentLabels[entry.key] ?? entry.key}>
                    {entry.value || <Typography.Text type="secondary">（空）</Typography.Text>}
                  </Descriptions.Item>
                ))}
              </Descriptions>
            )}
          </div>
          <Alert
            type="info"
            showIcon
            message="批准后会发生什么"
            description="助手将创建草稿并把结果发回会话。草稿仍需人工确认，驳回后不会执行。"
          />
          <div>
            <Typography.Text strong>审批意见（必填）</Typography.Text>
            <Input.TextArea
              style={{ marginTop: 6 }}
              rows={3}
              maxLength={1000}
              showCount
              placeholder="例如：补货数量合理，同意"
              value={comment}
              onChange={(event) => setComment(event.target.value)}
            />
          </div>
        </Space>
      </Modal>
    </>
  );
}

export default function ApprovalCenter() {
  const [params, setParams] = useSearchParams();
  const { hasPermission } = useAuth();
  const canSeeAll = hasPermission('HumanTask.Search');
  const canSeeSales = hasPermission('SalesApproval.Search');
  const [counts, setCounts] = useState<Record<TaskKind, number>>({
    requisition: 0, sales: 0, oa: 0, agent: 0,
  });

  const loadCounts = useCallback(async () => {
    const next: Record<TaskKind, number> = { requisition: 0, sales: 0, oa: 0, agent: 0 };
    try {
      if (canSeeAll) {
        const resp = await api.get('/api/approval-center/tasks');
        const all = unwrap<ApprovalTask[]>(resp.data) ?? [];
        next.requisition = splitTasks(all, 'requisition').length;
        next.oa = splitTasks(all, 'oa').length;
        next.agent = splitTasks(all, 'agent').length;
      }
      if (canSeeSales) {
        const resp = await api.get('/api/sales-approval/tasks');
        next.sales = (unwrap<ApprovalTask[]>(resp.data) ?? []).length;
      }
    } catch {
      // 计数失败不影响列表本身。
    }
    setCounts(next);
  }, [canSeeAll, canSeeSales]);

  useEffect(() => {
    void loadCounts();
  }, [loadCounts]);

  const label = (text: string, count: number) => (count > 0 ? `${text} (${count})` : text);

  const items = [
    canSeeAll && {
      key: 'requisition', label: label('请购审批', counts.requisition),
      children: <ApprovalTasks type="requisition" onChanged={loadCounts} />,
    },
    canSeeSales && {
      key: 'sales', label: label('销售审批', counts.sales),
      children: <ApprovalTasks type="sales" onChanged={loadCounts} />,
    },
    canSeeAll && {
      key: 'oa', label: label('OA 审批', counts.oa),
      children: <ApprovalTasks type="oa" onChanged={loadCounts} />,
    },
    canSeeAll && {
      key: 'agent', label: label('助手审批', counts.agent),
      children: <ApprovalTasks type="agent" onChanged={loadCounts} />,
    },
  ].filter((item): item is { key: string; label: string; children: JSX.Element } => Boolean(item));

  return (
    <PageContainer
      title="审批中心"
    >
      {items.length === 0
        ? <Alert type="warning" showIcon message="当前账号没有审批权限" />
        : <Tabs items={items} activeKey={items.find(i => i.key === params.get('kind'))?.key ?? items[0].key}
          onChange={kind => setParams({kind})} />}
    </PageContainer>
  );
}
