import { useRef } from 'react';
import { ModalForm, ProFormTextArea, ProTable, type ActionType, type ProColumns } from '@ant-design/pro-components';
import { message, Space, Tabs, Tag } from 'antd';
import { api, extractError, unwrap } from '../../api/client';
import { useAuth } from '../../auth/AuthContext';
import { postDocAction } from '../../components/docUtils';

interface ApprovalTask {
  humanTaskId: string;
  taskType?: 'requisition' | 'leave' | 'expense' | 'agent';
  requisitionNumber?: string;
  salesOrderNumber?: string;
  documentTitle?: string;
  toolName?: string;
  amount: number;
  requesterId: string;
  createdAt: string;
}

type TaskKind = 'requisition' | 'oa' | 'agent';

const approvalTypes = {
  requisition: { prefix: '/api/approval-center', permission: 'HumanTask', kind: 'requisition' as TaskKind },
  sales: { prefix: '/api/sales-approval', permission: 'SalesApproval', kind: null },
  oa: { prefix: '/api/approval-center', permission: 'HumanTask', kind: 'oa' as TaskKind },
  agent: { prefix: '/api/approval-center', permission: 'HumanTask', kind: 'agent' as TaskKind },
} as const;

const isOaTask = (task: ApprovalTask) => task.taskType === 'leave' || task.taskType === 'expense';
const isAgentTask = (task: ApprovalTask) => task.taskType === 'agent';

const taskTypeTag = (task: ApprovalTask) => {
  switch (task.taskType) {
    case 'leave': return <Tag color="blue">请假</Tag>;
    case 'expense': return <Tag color="purple">报销</Tag>;
    case 'agent': return <Tag color="gold">Agent 工具</Tag>;
    default: return null;
  }
};

function ApprovalTasks({ type }: { type: keyof typeof approvalTypes }) {
  const actionRef = useRef<ActionType>();
  const { hasPermission } = useAuth();
  const { prefix, permission, kind } = approvalTypes[type];
  const reload = () => actionRef.current?.reload();
  const canDecide = hasPermission(`${permission}.Complete`);

  const taskTitle = (task: ApprovalTask) => {
    if (type === 'sales') return task.salesOrderNumber ?? '';
    if (type === 'oa' || type === 'agent') return task.documentTitle ?? '';
    return task.requisitionNumber ?? '';
  };

  const taskTypeLabel = (task: ApprovalTask) => {
    if (task.taskType === 'expense') return '报销';
    if (task.taskType === 'leave') return '请假';
    if (task.taskType === 'agent') return 'Agent 工具';
    return '请购';
  };

  const decisionForm = (task: ApprovalTask, action: 'approve' | 'reject') => {
    const label = action === 'approve' ? '批准' : '驳回';
    return (
      <ModalForm<{ comment: string }>
        key={action}
        title={`${label} ${taskTitle(task)}`}
        trigger={<a style={action === 'reject' ? { color: '#ff4d4f' } : undefined}>{label}</a>}
        modalProps={{ destroyOnClose: true }}
        onFinish={(values) => postDocAction(
          `${prefix}/tasks/${encodeURIComponent(task.humanTaskId)}/${action}`,
          '决策已提交，单据状态异步回写',
          reload,
          { comment: values.comment.trim() },
        )}
      >
        <ProFormTextArea name="comment" label="审批意见"
          rules={[{ required: true, whitespace: true, message: '审批意见必填' }]}
          fieldProps={{ rows: 3, maxLength: 1000, showCount: true }} />
      </ModalForm>
    );
  };

  const columns: ProColumns<ApprovalTask>[] = type === 'oa'
    ? [
        { title: '类型', key: 'type', width: 80, render: (_, task) => taskTypeTag(task) },
        { title: '单据摘要', dataIndex: 'documentTitle' },
        {
          title: '数量/金额', dataIndex: 'amount', width: 120,
          render: (_, task) => (task.taskType === 'leave' ? `${task.amount} 天` : task.amount?.toLocaleString(undefined, { minimumFractionDigits: 2, maximumFractionDigits: 2 })),
        },
        { title: '申请人', dataIndex: 'requesterId' },
        { title: '创建时间', dataIndex: 'createdAt', valueType: 'dateTime', width: 170 },
      ]
    : type === 'agent'
      ? [
          { title: '类型', key: 'type', width: 100, render: (_, task) => taskTypeTag(task) },
          { title: '工具', dataIndex: 'toolName', width: 200 },
          { title: '请求摘要', dataIndex: 'documentTitle' },
          { title: '发起人', dataIndex: 'requesterId' },
          { title: '创建时间', dataIndex: 'createdAt', valueType: 'dateTime', width: 170 },
        ]
      : [
          { title: type === 'sales' ? '销售订单号' : '请购单号', dataIndex: type === 'sales' ? 'salesOrderNumber' : 'requisitionNumber', width: 180 },
          { title: '金额', dataIndex: 'amount', valueType: 'money', width: 130 },
          { title: '申请人', dataIndex: 'requesterId' },
          { title: '创建时间', dataIndex: 'createdAt', valueType: 'dateTime', width: 170 },
        ];
  if (canDecide) {
    columns.push({
      title: '操作', valueType: 'option', width: 140,
      render: (_, task) => <Space>{decisionForm(task, 'approve')}{decisionForm(task, 'reject')}</Space>,
    });
  }

  return (
    <ProTable<ApprovalTask>
      actionRef={actionRef}
      rowKey="humanTaskId"
      columns={columns}
      search={false}
      pagination={{ pageSize: 10, showSizeChanger: true }}
      request={async () => {
        try {
          const resp = await api.get(`${prefix}/tasks`);
          const payload = unwrap<ApprovalTask[]>(resp.data);
          const all = Array.isArray(payload) ? payload : [];
          const data = kind === 'requisition'
            ? all.filter((task) => !isOaTask(task) && !isAgentTask(task))
            : kind === 'oa'
              ? all.filter(isOaTask)
              : kind === 'agent'
                ? all.filter(isAgentTask)
                : all;
          return { data, success: true, total: data.length };
        } catch (e) {
          message.error(extractError(e));
          return { data: [], success: false, total: 0 };
        }
      }}
      toolBarRender={() => [<span key="hint" style={{ color: '#888' }}>审批结果经 Outbox 异步回写单据</span>]}
    />
  );
}

export default function ApprovalCenter() {
  const { hasPermission } = useAuth();
  return (
    <Tabs items={[
      { key: 'requisition', label: '请购审批', children: hasPermission('HumanTask.Search') ? <ApprovalTasks type="requisition" /> : '无权查看请购审批' },
      { key: 'sales', label: '销售审批', children: hasPermission('SalesApproval.Search') ? <ApprovalTasks type="sales" /> : '无权查看销售审批' },
      { key: 'oa', label: 'OA 审批', children: hasPermission('HumanTask.Search') ? <ApprovalTasks type="oa" /> : '无权查看 OA 审批' },
      { key: 'agent', label: 'Agent 审批', children: hasPermission('HumanTask.Search') ? <ApprovalTasks type="agent" /> : '无权查看 Agent 审批' },
    ]} defaultActiveKey={hasPermission('HumanTask.Search') ? 'requisition' : 'sales'} />
  );
}
