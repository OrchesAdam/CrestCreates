import React, { useCallback, useEffect, useMemo, useState } from 'react';
import { PageContainer } from '@ant-design/pro-components';
import {
  Alert, Button, Card, DatePicker, Empty, message, Modal, Popconfirm, Segmented, Select, Space,
  Table, Tag, Tree, Typography,
} from 'antd';
import { ReloadOutlined } from '@ant-design/icons';
import { useSearchParams } from 'react-router-dom';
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
  const { tenantId, hasPermission } = useAuth();
  const [searchParams] = useSearchParams();
  const canManage = hasPermission('PermissionManagement.Manage');
  const [provider, setProvider] = useState<Provider>('role');
  const [key, setKey] = useState(searchParams.get('role') ?? '');
  const [users, setUsers] = useState<UserDto[]>([]);
  const [roles, setRoles] = useState<RoleDto[]>([]);
  const [catalog, setCatalog] = useState<CatalogGroupDto[]>([]);
  const [grants, setGrants] = useState<GrantDto[]>([]);
  const [grantsLoading, setGrantsLoading] = useState(false);
  const [effective, setEffective] = useState<string[]>([]);
  const [roleSources, setRoleSources] = useState<{ roleName: string; permissions: string[] }[]>([]);
  const [directPermissions, setDirectPermissions] = useState<string[]>([]);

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

  const loadGrants = useCallback(async () => {
    if (!key) {
      setGrants([]);
      return;
    }
    setGrantsLoading(true);
    try {
      const response = await api.get(base);
      setGrants(unwrap<GrantDto[]>(response.data) ?? []);
    } catch (e) {
      message.error(extractError(e));
      setGrants([]);
    } finally {
      setGrantsLoading(false);
    }
  }, [base, key]);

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
          const roleGrants = await api.get(`/api/permission-grants/role/${encodeURIComponent(role.roleName)}`);
          return {
            roleName: role.roleName,
            permissions: (unwrap<GrantDto[]>(roleGrants.data) ?? []).map((grant) => grant.permissionName),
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
    void loadGrants();
    if (provider === 'user') {
      void loadEffectiveExplain(key);
    } else {
      setEffective([]);
      setRoleSources([]);
      setDirectPermissions([]);
    }
  }, [key, provider, loadGrants, loadEffectiveExplain]);

  const grantedSet = useMemo(() => new Set(grants.map((grant) => grant.permissionName)), [grants]);

  const catalogTreeData = useMemo(() => catalog.map((group) => {
    const grantedCount = group.permissions.filter((permission) => grantedSet.has(permission.name)).length;
    return {
      title: `${group.displayName || group.name}（${grantedCount}/${group.permissions.length}）`,
      key: `g:${group.name}`,
      selectable: false,
      children: group.permissions.map((permission) => ({
        title: `${permission.displayName || permission.name}  ${permission.name}`,
        key: `p:${permission.name}`,
        isLeaf: true,
      })),
    };
  }), [catalog, grantedSet]);

  const applyToggle = useCallback(async (checkedKeys: React.Key[]) => {
    if (!canManage || !key) return;
    const next = new Set(
      checkedKeys.map(String)
        .filter((entry) => entry.startsWith('p:'))
        .map((entry) => entry.slice(2)),
    );
    const current = new Set(grants.map((grant) => grant.permissionName));
    const toAdd = [...next].filter((name) => !current.has(name));
    const toRemove = [...current].filter((name) => !next.has(name));
    if (toAdd.length === 0 && toRemove.length === 0) return;

    setGrantsLoading(true);
    try {
      for (const name of toAdd) {
        await api.post(base, { permissionName: name, scope: 'Tenant', tenantId, expiresAt: null });
      }
      for (const name of toRemove) {
        const grant = grants.find((entry) => entry.permissionName === name);
        if (!grant) continue;
        await api.delete(base, {
          data: { permissionName: grant.permissionName, scope: grant.scope, tenantId: grant.tenantId },
        });
      }
      message.success(`已更新 ${toAdd.length + toRemove.length} 项授权`);
    } catch (e) {
      message.error(extractError(e));
    } finally {
      setGrantsLoading(false);
      await loadGrants();
    }
  }, [base, canManage, grants, key, loadGrants, tenantId]);

  const removeGrant = async (grant: GrantDto) => {
    try {
      await api.delete(base, {
        data: { permissionName: grant.permissionName, scope: grant.scope, tenantId: grant.tenantId },
      });
      message.success('已撤销');
      await loadGrants();
      if (provider === 'user') void loadEffectiveExplain(key);
    } catch (e) {
      message.error(extractError(e));
    }
  };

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

  const grantColumns = [
    {
      title: '权限',
      dataIndex: 'permissionName',
      render: (_: unknown, record: GrantDto) => <Typography.Text code>{record.permissionName}</Typography.Text>,
    },
    {
      title: '范围',
      dataIndex: 'scope',
      width: 100,
      render: (_: unknown, record: GrantDto) => (
        <Tag color={scopeLabel(record.scope) === 'Global' ? 'gold' : 'blue'}>{scopeLabel(record.scope)}</Tag>
      ),
    },
    {
      title: '到期',
      dataIndex: 'expiresAt',
      width: 180,
      render: (_: unknown, record: GrantDto) => (record.expiresAt ? new Date(record.expiresAt).toLocaleString() : '永久'),
    },
    {
      title: '操作',
      key: 'actions',
      width: 90,
      render: (_: unknown, record: GrantDto) => (canManage ? (
        <Popconfirm title="撤销该权限？" onConfirm={() => void removeGrant(record)}>
          <Typography.Link type="danger">撤销</Typography.Link>
        </Popconfirm>
      ) : null),
    },
  ];

  return (
    <PageContainer
      title="权限授予"
      content={
        <Alert
          type="info"
          showIcon
          message="权限模型：授权以“角色”或“用户”为主体存放在目录库；用户的动作权限 = 用户直授 ∪ 其全部角色权限，租户之间隔离。资源实例级（如客户编辑）另由 ACL / 业务策略控制。"
          description="查看/修改角色权限：选“按角色” → 选择角色 → 在上方目录树勾选（授予，租户范围）或取消勾选（撤销）；Global 范围或到期时间用下方“高级授予”。角色变更对用户重新登录后生效。"
        />
      }
    >
      <Space direction="vertical" style={{ width: '100%' }} size={16}>
        <Card>
          <Space wrap style={{ marginBottom: 16 }}>
            <Segmented
              options={[{ label: '按角色', value: 'role' }, { label: '按用户', value: 'user' }]}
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
                placeholder="选择用户查看其直授权限"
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
                placeholder="选择角色查看/修改其权限"
                value={key || undefined}
                optionFilterProp="label"
                onChange={(selected) => setKey((selected as string) ?? '')}
                options={roles.map((role) => ({
                  value: role.name,
                  label: `${role.name}${role.displayName ? ` (${role.displayName})` : ''}`,
                }))}
              />
            )}
            <Button icon={<ReloadOutlined />} onClick={() => void loadGrants()}>刷新</Button>
            <AdvancedGrant
              canManage={canManage && Boolean(key)}
              providerLabel={provider === 'user' ? '用户' : '角色'}
              permissionOptions={catalog.flatMap((group) => group.permissions.map((permission) => ({
                label: `${group.displayName || group.name} / ${permission.displayName || permission.name} (${permission.name})`,
                value: permission.name,
              })))}
              tenantId={tenantId}
              base={base}
              onGranted={() => {
                void loadGrants();
                if (provider === 'user') void loadEffectiveExplain(key);
              }}
            />
          </Space>

          {!key ? (
            <Empty
              image={Empty.PRESENTED_IMAGE_SIMPLE}
              description={provider === 'role'
                ? '先选择一个角色，即可查看并勾选它的权限'
                : '先选择一个用户，查看其直授权限与有效权限来源'}
            />
          ) : (
            <Space direction="vertical" style={{ width: '100%' }} size={16}>
              {provider === 'role' && (
                <Card size="small" title={`目录树（勾选 = 授予，取消 = 撤销，默认租户范围）`}>
                  {catalog.length === 0
                    ? <Empty description="权限目录为空" image={Empty.PRESENTED_IMAGE_SIMPLE} />
                    : (
                      <Tree
                        checkable
                        selectable={false}
                        treeData={catalogTreeData}
                        checkedKeys={[...grantedSet].map((name) => `p:${name}`)}
                        onCheck={(checked) => {
                          if (!canManage) {
                            message.warning('没有权限管理权限（PermissionManagement.Manage）');
                            return;
                          }
                          const keys = Array.isArray(checked) ? checked : checked.checked;
                          void applyToggle(keys);
                        }}
                        defaultExpandAll
                      />
                    )}
                </Card>
              )}

              <Table<GrantDto>
                size="small"
                rowKey="permissionName"
                loading={grantsLoading}
                dataSource={grants}
                columns={grantColumns}
                pagination={{ pageSize: 10 }}
                locale={{ emptyText: '该主体还没有授权记录' }}
              />
            </Space>
          )}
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
    </PageContainer>
  );
}

interface AdvancedGrantProps {
  canManage: boolean;
  providerLabel: string;
  permissionOptions: { label: string; value: string }[];
  tenantId: string;
  base: string;
  onGranted: () => void;
}

function AdvancedGrant({ canManage, providerLabel, permissionOptions, tenantId, base, onGranted }: AdvancedGrantProps) {
  const [open, setOpen] = React.useState(false);
  const [permissionName, setPermissionName] = React.useState<string>();
  const [scope, setScope] = React.useState<'Global' | 'Tenant'>('Tenant');
  if (!canManage) return null;
  return (
    <>
      <Button onClick={() => setOpen(true)}>高级授予</Button>
      <ModalFormAdapter
        open={open}
        onClose={() => setOpen(false)}
        title={`授予权限（${providerLabel}）`}
        permissionOptions={permissionOptions}
        permissionName={permissionName}
        setPermissionName={setPermissionName}
        scope={scope}
        setScope={setScope}
        onDone={() => { setOpen(false); setPermissionName(undefined); onGranted(); }}
        request={async (values) => {
          await api.post(base, {
            permissionName: values.permissionName,
            scope: values.scope,
            tenantId: values.scope === 'Tenant' ? tenantId : null,
            expiresAt: values.expiresAt ? new Date(values.expiresAt as string).toISOString() : null,
          });
        }}
      />
    </>
  );
}

interface ModalFormAdapterProps {
  open: boolean;
  onClose: () => void;
  title: string;
  permissionOptions: { label: string; value: string }[];
  permissionName?: string;
  setPermissionName: (value?: string) => void;
  scope: 'Global' | 'Tenant';
  setScope: (value: 'Global' | 'Tenant') => void;
  onDone: () => void;
  request: (values: { permissionName: string; scope: 'Global' | 'Tenant'; expiresAt?: string | null }) => Promise<void>;
}

function ModalFormAdapter({
  open, onClose, title, permissionOptions, permissionName, setPermissionName,
  scope, setScope, onDone, request,
}: ModalFormAdapterProps) {
  const [expiresAt, setExpiresAt] = React.useState<string | null>(null);
  const [saving, setSaving] = React.useState(false);
  return (
    <Modal
      title={title}
      open={open}
      onCancel={onClose}
      okText="授予"
      confirmLoading={saving}
      onOk={async () => {
        if (!permissionName) {
          message.warning('请选择权限');
          return;
        }
        setSaving(true);
        try {
          await request({ permissionName, scope, expiresAt });
          message.success('已授予');
          setExpiresAt(null);
          onDone();
        } catch (e) {
          message.error(extractError(e));
        } finally {
          setSaving(false);
        }
      }}
      destroyOnClose
    >
      <Space direction="vertical" style={{ width: '100%' }}>
        <div>
          <Typography.Text type="secondary">权限</Typography.Text>
          <Select
            showSearch
            style={{ width: '100%', marginTop: 4 }}
            placeholder="按目录分组选择权限"
            optionFilterProp="label"
            value={permissionName}
            onChange={setPermissionName}
            options={permissionOptions}
          />
        </div>
        <div>
          <Typography.Text type="secondary">范围</Typography.Text>
          <Select
            style={{ width: '100%', marginTop: 4 }}
            value={scope}
            onChange={(value) => setScope(value)}
            options={[
              { label: '租户 Tenant', value: 'Tenant' },
              { label: '全局 Global', value: 'Global' },
            ]}
          />
        </div>
        <div>
          <Typography.Text type="secondary">到期时间（可选）</Typography.Text>
          <DatePicker
            showTime
            style={{ width: '100%', marginTop: 4 }}
            onChange={(_, dateString) => setExpiresAt(dateString ? String(dateString) : null)}
          />
        </div>
      </Space>
    </Modal>
  );
}
