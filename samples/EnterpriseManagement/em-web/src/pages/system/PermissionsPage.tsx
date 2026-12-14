import React, { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import {
  ModalForm,
  ProFormDateTimePicker,
  ProFormSelect,
  ProTable,
  type ActionType,
  type ProColumns,
} from '@ant-design/pro-components';
import { Button, Card, Empty, message, Popconfirm, Segmented, Select, Space, Table, Tag, Tree, Typography } from 'antd';
import dayjs from 'dayjs';
import { api, extractError, unwrap } from '../../api/client';
import { useAuth } from '../../auth/AuthContext';

interface GrantDto {
  permissionName: string;
  providerType?: number | string;
  providerKey?: string;
  scope?: number | string;
  tenantId?: string;
  expiresAt?: string;
}

interface UserDto { id: string; userName: string; email?: string; isActive?: boolean; }
interface RoleDto { id: string; name: string; displayName?: string; isActive?: boolean; }
interface UserRoleDto { roleId: string; roleName: string; displayName?: string; }
interface CatalogGroupDto {
  name: string;
  displayName: string;
  permissions: { name: string; displayName: string; description?: string; assignableScopes?: string }[];
}

type Provider = 'user' | 'role';

function scopeLabel(scope: GrantDto['scope']): string {
  if (scope === 0 || scope === 'Global' || scope === '0') return 'Global';
  if (scope === 1 || scope === 'Tenant' || scope === '1') return 'Tenant';
  return String(scope ?? '-');
}

export default function PermissionsPage() {
  const actionRef = useRef<ActionType>();
  const { tenantId, hasPermission } = useAuth();
  const canManage = hasPermission('PermissionManagement.Manage');
  const [provider, setProvider] = useState<Provider>('user');
  const [key, setKey] = useState('');
  const [users, setUsers] = useState<UserDto[]>([]);
  const [roles, setRoles] = useState<RoleDto[]>([]);
  const [catalog, setCatalog] = useState<CatalogGroupDto[]>([]);
  const [effective, setEffective] = useState<string[]>([]);
  const [roleSources, setRoleSources] = useState<{ roleName: string; permissions: string[] }[]>([]);
  const [directPermissions, setDirectPermissions] = useState<string[]>([]);

  const reload = useCallback(() => actionRef.current?.reload(), []);

  const base = provider === 'user'
    ? `/api/permission-grants/user/${encodeURIComponent(key)}`
    : `/api/permission-grants/role/${encodeURIComponent(key)}`;

  useEffect(() => {
    const loadLookups = async () => {
      try {
        const catalogResponse = await api.get('/api/permission-catalog');
        setCatalog(unwrap<CatalogGroupDto[]>(catalogResponse.data) ?? []);
      } catch {
        setCatalog([]);
      }
      try {
        const [userResponse, roleResponse] = await Promise.all([api.get('/api/users'), api.get('/api/roles')]);
        setUsers((unwrap<UserDto[]>(userResponse.data) ?? []).filter((user) => user.isActive !== false));
        setRoles((unwrap<RoleDto[]>(roleResponse.data) ?? []).filter((role) => role.isActive !== false));
      } catch {
        setUsers([]);
        setRoles([]);
      }
    };
    void loadLookups();
  }, []);

  const loadEffectiveExplain = useCallback(async (userId: string) => {
    if (!userId) {
      setEffective([]);
      setRoleSources([]);
      setDirectPermissions([]);
      return;
    }

    try {
      const response = await api.get(`/api/permission-grants/effective/${encodeURIComponent(userId)}`, {
        params: { tenantId },
      });
      setEffective(unwrap<{ permissions: string[] }>(response.data)?.permissions ?? []);
    } catch {
      setEffective([]);
    }

    try {
      const response = await api.get(`/api/permission-grants/user/${encodeURIComponent(userId)}`);
      setDirectPermissions((unwrap<GrantDto[]>(response.data) ?? []).map((grant) => grant.permissionName));
    } catch {
      setDirectPermissions([]);
    }

    try {
      const response = await api.get(`/api/users/${encodeURIComponent(userId)}/roles`);
      const userRoles = unwrap<UserRoleDto[]>(response.data) ?? [];
      const sources = await Promise.all(userRoles.map(async (role) => {
        try {
          const grants = await api.get(`/api/permission-grants/role/${encodeURIComponent(role.roleName)}`);
          return {
            roleName: role.roleName,
            permissions: (unwrap<GrantDto[]>(grants.data) ?? []).map((grant) => grant.permissionName),
          };
        } catch {
          return { roleName: role.roleName, permissions: [] as string[] };
        }
      }));
      setRoleSources(sources);
    } catch {
      setRoleSources([]);
    }
  }, [tenantId]);

  useEffect(() => {
    reload();
    if (provider === 'user') {
      void loadEffectiveExplain(key);
    } else {
      setEffective([]);
      setRoleSources([]);
      setDirectPermissions([]);
    }
  }, [key, provider, reload, loadEffectiveExplain]);

  const permissionOptions = useMemo(
    () => catalog.flatMap((group) => group.permissions.map((permission) => ({
      label: `${group.displayName || group.name} / ${permission.displayName || permission.name} (${permission.name})`,
      value: permission.name,
    }))),
    [catalog],
  );

  const effectiveByGroup = useMemo(() => {
    const grouped: { title: string; permissions: string[] }[] = [];
    const assigned = new Set<string>();
    for (const group of catalog) {
      const matched = group.permissions.map((permission) => permission.name).filter((name) => effective.includes(name));
      if (matched.length > 0) {
        grouped.push({ title: group.displayName || group.name, permissions: matched });
        matched.forEach((name) => assigned.add(name));
      }
    }
    const rest = effective.filter((name) => !assigned.has(name));
    if (rest.length > 0) grouped.push({ title: '其他', permissions: rest });
    return grouped;
  }, [catalog, effective]);

  const effectiveElsewhere = useMemo(() => {
    const direct = new Set(directPermissions);
    const fromRoles = new Set(roleSources.flatMap((source) => source.permissions));
    return effective.filter((name) => !direct.has(name) && !fromRoles.has(name));
  }, [effective, directPermissions, roleSources]);

  const columns: ProColumns<GrantDto>[] = [
    {
      title: '权限',
      dataIndex: 'permissionName',
      render: (_, record) => <Typography.Text code>{record.permissionName}</Typography.Text>,
    },
    {
      title: '范围',
      dataIndex: 'scope',
      width: 100,
      render: (_, record) => (
        <Tag color={scopeLabel(record.scope) === 'Global' ? 'gold' : 'blue'}>{scopeLabel(record.scope)}</Tag>
      ),
    },
    {
      title: '到期',
      dataIndex: 'expiresAt',
      width: 180,
      render: (_, record) => (record.expiresAt ? new Date(record.expiresAt).toLocaleString() : '永久'),
    },
    {
      title: '操作',
      valueType: 'option',
      width: 100,
      render: (_, record) => (canManage ? (
        <Popconfirm
          title="撤销该权限？"
          onConfirm={async () => {
            try {
              await api.delete(base, {
                data: { permissionName: record.permissionName, scope: record.scope, tenantId: record.tenantId },
              });
              message.success('已撤销');
              reload();
              if (provider === 'user') void loadEffectiveExplain(key);
            } catch (e) {
              message.error(extractError(e));
            }
          }}
        >
          <a style={{ color: '#ff4d4f' }}>撤销</a>
        </Popconfirm>
      ) : null),
    },
  ];

  return (
    <Space direction="vertical" style={{ width: '100%' }} size={16}>
      <Card>
        <Space wrap style={{ marginBottom: 16 }}>
          <Segmented
            options={[{ label: '按用户', value: 'user' }, { label: '按角色', value: 'role' }]}
            value={provider}
            onChange={(value) => {
              setProvider(value as Provider);
              setKey('');
            }}
          />
          {provider === 'user' ? (
            <Select
              showSearch
              allowClear
              style={{ width: 360 }}
              placeholder="选择用户"
              value={key || undefined}
              optionFilterProp="label"
              onChange={(selected) => setKey((selected as string) ?? '')}
              options={users.map((user) => ({
                value: user.id,
                label: `${user.userName} (${user.email ?? user.id})`,
              }))}
            />
          ) : (
            <Select
              showSearch
              allowClear
              style={{ width: 360 }}
              placeholder="选择角色"
              value={key || undefined}
              optionFilterProp="label"
              onChange={(selected) => setKey((selected as string) ?? '')}
              options={roles.map((role) => ({
                value: role.name,
                label: `${role.name}${role.displayName ? ` (${role.displayName})` : ''}`,
              }))}
            />
          )}
        </Space>
        <ProTable<GrantDto>
          headerTitle={`授权列表（${provider === 'user' ? '用户' : '角色'}）`}
          actionRef={actionRef}
          rowKey="permissionName"
          columns={columns}
          search={false}
          pagination={{ pageSize: 10 }}
          request={async () => {
            if (!key) return { data: [], success: true, total: 0 };
            try {
              const response = await api.get(base);
              const data = unwrap<GrantDto[]>(response.data) ?? [];
              return { data, success: true, total: data.length };
            } catch (e) {
              message.error(extractError(e));
              return { data: [], success: false, total: 0 };
            }
          }}
          toolBarRender={() => (canManage && key ? [
            <ModalForm
              key="grant"
              title="授予权限"
              trigger={<Button type="primary">授予权限</Button>}
              modalProps={{ destroyOnClose: true }}
              onFinish={async (values) => {
                try {
                  const scope = values.scope as string;
                  const expiresAt = values.expiresAt
                    ? dayjs(values.expiresAt as never).toISOString()
                    : null;
                  await api.post(base, {
                    permissionName: values.permissionName,
                    scope,
                    tenantId: scope === 'Tenant' ? tenantId : null,
                    expiresAt,
                  });
                  message.success('已授予');
                  reload();
                  if (provider === 'user') void loadEffectiveExplain(key);
                  return true;
                } catch (e) {
                  message.error(extractError(e));
                  return false;
                }
              }}
            >
              <ProFormSelect
                name="permissionName"
                label="权限（按目录分组）"
                rules={[{ required: true }]}
                showSearch
                options={permissionOptions}
              />
              <ProFormSelect
                name="scope"
                label="范围"
                initialValue="Tenant"
                options={[{ label: '全局 Global', value: 'Global' }, { label: '租户 Tenant', value: 'Tenant' }]}
              />
              <ProFormDateTimePicker name="expiresAt" label="到期时间（可选）" />
            </ModalForm>,
          ] : [])}
        />
      </Card>

      {provider === 'user' && key && (
        <Card size="small" title="有效权限解释">
          {effective.length === 0 ? (
            <Empty description="该用户当前没有有效权限" image={Empty.PRESENTED_IMAGE_SIMPLE} />
          ) : (
            <Space direction="vertical" style={{ width: '100%' }} size={16}>
              <div>
                <Typography.Text strong>按权限组分组的有效权限</Typography.Text>
                <div style={{ marginTop: 8 }}>
                  <Tree
                    treeData={effectiveByGroup.map((group) => ({
                      title: `${group.title}（${group.permissions.length}）`,
                      key: `g:${group.title}`,
                      selectable: false,
                      children: group.permissions.map((permission) => ({
                        title: <Tag color="blue">{permission}</Tag>,
                        key: `p:${group.title}:${permission}`,
                        selectable: false,
                      })),
                    }))}
                    defaultExpandAll
                    showLine
                  />
                </div>
              </div>
              <Table
                size="small"
                pagination={false}
                rowKey="source"
                dataSource={[
                  { source: '直接授予（用户）', permissions: directPermissions },
                  ...roleSources.map((source) => ({
                    source: `角色：${source.roleName}`,
                    permissions: source.permissions,
                  })),
                  ...(effectiveElsewhere.length > 0
                    ? [{ source: '其他来源（全局/提供方）', permissions: effectiveElsewhere }]
                    : []),
                ]}
                columns={[
                  { title: '来源', dataIndex: 'source', width: 220 },
                  {
                    title: '权限',
                    dataIndex: 'permissions',
                    render: (permissions: string[]) => (permissions.length === 0
                      ? <Typography.Text type="secondary">无</Typography.Text>
                      : permissions.map((permission) => <Tag key={permission}>{permission}</Tag>)),
                  },
                ]}
              />
            </Space>
          )}
        </Card>
      )}
    </Space>
  );
}
