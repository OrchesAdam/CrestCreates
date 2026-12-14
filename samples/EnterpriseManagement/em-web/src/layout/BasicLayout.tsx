import React, { useMemo, useState } from 'react';
import { ProLayout } from '@ant-design/pro-components';
import { Button, Dropdown, Space, Tag } from 'antd';
import { LogoutOutlined, RobotOutlined, UserOutlined, SwapOutlined } from '@ant-design/icons';
import { Link, Outlet, useLocation, useNavigate } from 'react-router-dom';
import { useAuth, getTenantId } from '../auth/AuthContext';
import { filterMenu, menuTree } from './menu';
import CopilotDrawer from '../components/CopilotDrawer';

export default function BasicLayout() {
  const { userName, logout, hasPermission } = useAuth();
  const location = useLocation();
  const navigate = useNavigate();
  const [copilotOpen, setCopilotOpen] = useState(false);

  const menuData = useMemo(() => filterMenu(menuTree, hasPermission), [hasPermission]);
  const canUseCopilot =
    hasPermission('AgentChat.SessionCreate') || hasPermission('AgentChat.SessionSearch');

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
        canUseCopilot ? (
          <Button
            key="copilot"
            type="text"
            icon={<RobotOutlined />}
            onClick={() => setCopilotOpen(true)}
          >
            Copilot
          </Button>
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