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
  const { userId, userName, logout, hasPermission } = useAuth();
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
          total += (unwrap<{requesterId?:string}[]>(resp.data) ?? []).filter(t => t.requesterId !== userId).length;
        }
        if (canSeeSalesApprovals) {
          const resp = await api.get('/api/sales-approval/tasks');
          total += (unwrap<{requesterId?:string}[]>(resp.data) ?? []).filter(t => t.requesterId !== userId).length;
        }
      } catch {
        // 待办角标是辅助信息，失败不打断使用。
      }
      if (active) setPendingCount(total);
    };
    void load();
    window.addEventListener('erp:approval-changed', load);
    const timer = setInterval(load, 60_000);
    return () => {
      active = false;
      window.removeEventListener('erp:approval-changed', load);
      clearInterval(timer);
    };
  }, [canSeeApprovals, canSeeSalesApprovals, userId, location.pathname]);

  return (
    <ProLayout
      title="CrestCreates · 制造"
      logo={<AppstoreLogo />}
      layout="mix"
      contentWidth="Fluid"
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
                <span className="header-label">待办审批</span>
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
              <span className="header-label">AI 助手</span>
            </Button>
          </Tooltip>
        ) : null,
        <Tag className="tenant-label" key="tenant" icon={<SwapOutlined />} color="blue">
          {getTenantId()}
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
        background: '#00786c',
        color: '#fff',
        display: 'flex',
        alignItems: 'center',
        justifyContent: 'center',
        fontWeight: 700,
      }}
    >
      C
    </div>
  );
}
