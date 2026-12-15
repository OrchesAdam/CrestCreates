import React, { useEffect, useMemo, useState } from 'react';
import { ProLayout } from '@ant-design/pro-components';
import { Badge, Button, Dropdown, Space, Tag, Tooltip } from 'antd';
import {
  AuditOutlined,
  LogoutOutlined,
  RobotOutlined,
  SwapOutlined,
  UserOutlined,
} from '@ant-design/icons';
import { Link, Outlet, useLocation, useNavigate } from 'react-router-dom';
import { useAuth, getTenantId } from '../auth/AuthContext';
import { api, unwrap } from '../api/client';
import { filterMenu, menuTree } from './menu';
import CopilotDrawer from '../components/CopilotDrawer';

export default function BasicLayout() {
  const { userName, logout, hasPermission } = useAuth();
  const location = useLocation();
  const navigate = useNavigate();
  const [copilotOpen, setCopilotOpen] = useState(false);
  const [pendingCount, setPendingCount] = useState(0);

  const menuData = useMemo(() => filterMenu(menuTree, hasPermission), [hasPermission]);
  const canUseCopilot =
    hasPermission('AgentChat.SessionCreate') || hasPermission('AgentChat.SessionSearch');
  const canSeeApprovals = hasPermission('HumanTask.Search');
  const canSeeSalesApprovals = hasPermission('SalesApproval.Search');

  useEffect(() => {
    const open = () => setCopilotOpen(true);
    window.addEventListener('erp:open-copilot', open);
    return () => window.removeEventListener('erp:open-copilot', open);
  }, []);

  useEffect(() => {
    if (!canSeeApprovals && !canSeeSalesApprovals) return;
    let active = true;
    const load = async () => {
      let total = 0;
      try {
        if (canSeeApprovals) {
          const resp = await api.get('/api/approval-center/tasks');
          total += (unwrap<unknown[]>(resp.data) ?? []).length;
        }
        if (canSeeSalesApprovals) {
          const resp = await api.get('/api/sales-approval/tasks');
          total += (unwrap<unknown[]>(resp.data) ?? []).length;
        }
      } catch {
        // 待办角标是辅助信息，失败不打断使用。
      }
      if (active) setPendingCount(total);
    };
    void load();
    const timer = setInterval(load, 60_000);
    return () => {
      active = false;
      clearInterval(timer);
    };
  }, [canSeeApprovals, canSeeSalesApprovals, location.pathname]);

  return (
    <ProLayout
      title="CrestCreates ERP"
      logo={<AppstoreLogo />}
      layout="mix"
      fixSiderbar
      fixedHeader
      location={{ pathname: location.pathname }}
      route={{ path: '/', routes: menuData }}
      menuItemRender={(item, dom) => (
        <Link to={item.path ?? '/'}>{dom}</Link>
      )}
      actionsRender={() => [
        (canSeeApprovals || canSeeSalesApprovals) ? (
          <Tooltip key="pending" title="进入审批中心处理待办">
            <Badge count={pendingCount} size="small" overflowCount={99}>
              <Button
                type="text"
                icon={<AuditOutlined />}
                onClick={() => navigate('/approvals')}
              >
                待办审批
              </Button>
            </Badge>
          </Tooltip>
        ) : null,
        canUseCopilot ? (
          <Tooltip key="copilot" title="向 AI 助手提问、起草单据；高风险写入会先进入审批">
            <Button
              ghost
              type="primary"
              icon={<RobotOutlined />}
              onClick={() => setCopilotOpen(true)}
            >
              AI 助手
            </Button>
          </Tooltip>
        ) : null,
        <Tag key="tenant" icon={<SwapOutlined />} color="blue">
          租户: {getTenantId()}
        </Tag>,
        <Dropdown
          key="user"
          menu={{
            items: [
              {
                key: 'logout',
                icon: <LogoutOutlined />,
                label: '退出登录',
                onClick: () => {
                  logout();
                  navigate('/login');
                },
              },
            ],
          }}
        >
          <Space style={{ cursor: 'pointer' }}>
            <UserOutlined />
            {userName || '未知用户'}
          </Space>
        </Dropdown>,
      ]}
    >
      <Outlet />
      <CopilotDrawer open={copilotOpen} onClose={() => setCopilotOpen(false)} />
    </ProLayout>
  );
}

function AppstoreLogo() {
  return (
    <div
      style={{
        width: 32,
        height: 32,
        borderRadius: 6,
        background: '#1677ff',
        color: '#fff',
        display: 'flex',
        alignItems: 'center',
        justifyContent: 'center',
        fontWeight: 700,
      }}
    >
      E
    </div>
  );
}
