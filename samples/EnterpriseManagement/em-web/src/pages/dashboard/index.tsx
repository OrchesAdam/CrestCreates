import { useCallback, useEffect, useMemo, useState } from 'react';
import { PageContainer } from '@ant-design/pro-components';
import {
  Alert,
  Button,
  Card,
  Col,
  Empty,
  Row,
  Space,
  Statistic,
  Table,
  Tag,
  Typography,
} from 'antd';
import {
  ArrowRightOutlined,
  AuditOutlined,
  InboxOutlined,
  PlusOutlined,
  RobotOutlined,
} from '@ant-design/icons';
import { Link, useNavigate } from 'react-router-dom';
import { api, extractError, unwrap } from '../../api/client';
import { useAuth } from '../../auth/AuthContext';

interface DashboardSummary {
  pendingRequisitionCount: number;
  lowStockMaterialCount: number;
  monthlyPurchaseAmount: number;
  monthlySalesAmount: number;
  outstandingReceivableAmount: number;
  outstandingPayableAmount: number;
}

interface PendingTask {
  humanTaskId: string;
  taskType?: 'requisition' | 'leave' | 'expense' | 'agent';
  requisitionNumber?: string;
  salesOrderNumber?: string;
  documentTitle?: string;
  toolName?: string;
  requesterId: string;
  requesterName?: string;
  createdAt: string;
}

const taskTypeLabel = (task: PendingTask) => {
  switch (task.taskType) {
    case 'leave': return <Tag color="blue">请假</Tag>;
    case 'expense': return <Tag color="purple">报销</Tag>;
    case 'agent': return <Tag color="gold">Agent 工具</Tag>;
    case 'requisition': return <Tag color="geekblue">请购</Tag>;
    default: return <Tag>销售</Tag>;
  }
};

const taskTitle = (task: PendingTask) =>
  task.requisitionNumber ?? task.salesOrderNumber ?? task.documentTitle ?? task.toolName ?? '-';

export default function Dashboard() {
  const { hasPermission, tenantId, userName } = useAuth();
  const navigate = useNavigate();
  const [summary, setSummary] = useState<DashboardSummary>();
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string>();
  const [tasks, setTasks] = useState<PendingTask[]>([]);

  const canSeeApprovals = hasPermission('HumanTask.Search');
  const canSeeSalesApprovals = hasPermission('SalesApproval.Search');
  const canUseCopilot =
    hasPermission('AgentChat.SessionCreate') || hasPermission('AgentChat.SessionSearch');

  useEffect(() => {
    let active = true;
    setSummary(undefined);
    setError(undefined);
    setLoading(true);
    api.get('/api/dashboard/summary')
      .then(({ data }) => {
        if (active) setSummary(unwrap<DashboardSummary>(data));
      })
      .catch((failure: unknown) => {
        if (active) setError(extractError(failure));
      })
      .finally(() => {
        if (active) setLoading(false);
      });
    return () => { active = false; };
  }, [tenantId]);

  useEffect(() => {
    if (!canSeeApprovals && !canSeeSalesApprovals) return;
    let active = true;
    const load = async () => {
      const collected: PendingTask[] = [];
      try {
        if (canSeeApprovals) {
          const resp = await api.get('/api/approval-center/tasks');
          collected.push(...(unwrap<PendingTask[]>(resp.data) ?? []));
        }
        if (canSeeSalesApprovals) {
          const resp = await api.get('/api/sales-approval/tasks');
          collected.push(...(unwrap<PendingTask[]>(resp.data) ?? []));
        }
      } catch {
        // 待办列表失败不阻断工作台其他区块。
      }
      if (active) {
        setTasks(collected.sort((a, b) => (a.createdAt < b.createdAt ? -1 : 1)));
      }
    };
    void load();
    return () => { active = false; };
  }, [canSeeApprovals, canSeeSalesApprovals, tenantId]);

  const openCopilot = useCallback(() => {
    window.dispatchEvent(new CustomEvent('erp:open-copilot'));
  }, []);

  const metrics = useMemo(() => ([
    { key: 'pendingRequisitionCount', title: '待审批请购', precision: 0, prefix: undefined, suffix: '单' },
    { key: 'lowStockMaterialCount', title: '低库存物料', precision: 0, prefix: undefined, suffix: '项' },
    { key: 'monthlyPurchaseAmount', title: '本月采购额', precision: 2, prefix: '¥', suffix: undefined },
    { key: 'monthlySalesAmount', title: '本月销售额', precision: 2, prefix: '¥', suffix: undefined },
    { key: 'outstandingReceivableAmount', title: '应收余额', precision: 2, prefix: '¥', suffix: undefined },
    { key: 'outstandingPayableAmount', title: '应付余额', precision: 2, prefix: '¥', suffix: undefined },
  ] as const), []);

  const shortcuts = [
    { label: '新建请购', path: '/procurement/requisitions', icon: <PlusOutlined />, permission: 'PurchaseRequisition.Create' },
    { label: '库存余额', path: '/inventory/balances', icon: <InboxOutlined />, permission: 'StockBalance.Search' },
    { label: '审批中心', path: '/approvals', icon: <AuditOutlined />, permission: 'HumanTask.Search' },
    { label: '审计日志', path: '/system/audit', icon: <AuditOutlined />, permission: 'AuditLogging.Read' },
  ].filter((entry) => hasPermission(entry.permission));

  return (
    <PageContainer
      title={`工作台`}
      subTitle={userName ? `欢迎，${userName}。先处理待办，或让 AI 助手起草单据。` : undefined}
    >
      {error && <Alert type="error" showIcon message="看板加载失败" description={error} style={{ marginBottom: 16 }} />}

      <Row gutter={[16, 16]}>
        {metrics.map(({ key, title, precision, prefix, suffix }) => (
          <Col key={key} xs={24} sm={12} lg={8} xl={4}>
            <Card size="small">
              <Statistic
                title={title}
                loading={loading}
                value={summary?.[key] ?? '-'}
                precision={precision}
                prefix={prefix}
                suffix={suffix}
              />
            </Card>
          </Col>
        ))}
      </Row>

      <Row gutter={[16, 16]} style={{ marginTop: 16 }}>
        <Col xs={24} lg={14}>
          <Card
            title="待我审批"
            size="small"
            extra={<Link to="/approvals">全部待办 <ArrowRightOutlined /></Link>}
          >
            {(canSeeApprovals || canSeeSalesApprovals) ? (
              <Table<PendingTask>
                rowKey="humanTaskId"
                size="small"
                dataSource={tasks.slice(0, 6)}
                pagination={false}
                locale={{ emptyText: <Empty description="没有待办，审批任务会出现在这里" /> }}
                columns={[
                  { title: '类型', width: 96, render: (_, task) => taskTypeLabel(task) },
                  { title: '单据 / 摘要', render: (_, task) => taskTitle(task) },
                  {
                    title: '申请人', width: 120,
                    render: (_, task) => task.requesterName || task.requesterId?.slice(0, 8),
                  },
                  {
                    title: '操作', width: 90,
                    render: () => <a onClick={() => navigate('/approvals')}>去处理</a>,
                  },
                ]}
              />
            ) : (
              <Empty description="当前账号没有审批权限" />
            )}
          </Card>
        </Col>
        <Col xs={24} lg={10}>
          <Card title="常用入口" size="small">
            <Space wrap>
              {shortcuts.map((entry) => (
                <Button key={entry.path} icon={entry.icon} onClick={() => navigate(entry.path)}>
                  {entry.label}
                </Button>
              ))}
              {canUseCopilot && (
                <Button type="primary" ghost icon={<RobotOutlined />} onClick={openCopilot}>
                  AI 助手
                </Button>
              )}
            </Space>
            <Alert
              style={{ marginTop: 12 }}
              type="info"
              showIcon
              message="演示路线"
              description={
                <Typography.Paragraph style={{ marginBottom: 0, fontSize: 13 }}>
                  ① 点「AI 助手」问库存或起草补货请购 → ② 高风险写入进入「待办审批」（本账号或审批人账号处理）
                  → ③ 批准后 Agent 自动继续并把请购落为草稿 → ④ 在「审计日志」筛选 `AGENT` 查看留痕。
                </Typography.Paragraph>
              }
            />
          </Card>
          <Card title="低库存提醒" size="small" style={{ marginTop: 16 }}>
            <Space direction="vertical" style={{ width: '100%' }}>
              <Typography.Text>
                当前低库存物料：<b>{summary?.lowStockMaterialCount ?? '-'}</b> 项
                （低于安全库存口径）
              </Typography.Text>
              <Space>
                <Button icon={<InboxOutlined />} onClick={() => navigate('/inventory/balances')}>
                  查看库存
                </Button>
                {canUseCopilot && (
                  <Button type="primary" icon={<RobotOutlined />} onClick={openCopilot}>
                    让 AI 起草补货
                  </Button>
                )}
              </Space>
            </Space>
          </Card>
        </Col>
      </Row>
    </PageContainer>
  );
}
