import React, { useEffect, useMemo, useState } from 'react';
import { Button, Form, message, Modal, Popconfirm, Select, Space, Table, Tag, Typography } from 'antd';
import { api, extractError, unwrap } from '../api/client';
import { useAuth } from '../auth/AuthContext';

interface AclEntryDto {
  resourceType: string;
  resourceId: string;
  permissionName: string;
  subjectKind: number | string;
  subjectKey: string;
  effect: number | string;
}

interface UserDto { id: string; userName: string; email?: string; isActive?: boolean; }
interface RoleDto { id: string; name: string; displayName?: string; isActive?: boolean; }

const permissions = ['Customer.Update', 'Customer.Delete'];

function subjectKindLabel(kind: AclEntryDto['subjectKind']): string {
  if (kind === 1 || kind === 'User') return '用户';
  if (kind === 2 || kind === 'Role') return '角色';
  return String(kind ?? '-');
}

function effectLabel(effect: AclEntryDto['effect']): { text: string; color: string } {
  if (effect === 2 || effect === 'Deny') return { text: 'Deny', color: 'red' };
  return { text: 'Allow', color: 'green' };
}

export default function CustomerAclPanel({ customerId, customerLabel }: { customerId: string; customerLabel?: string }) {
  const { hasPermission } = useAuth();
  const canRead = hasPermission('PermissionManagement.Read');
  const canManage = hasPermission('PermissionManagement.Manage');
  const [open, setOpen] = useState(false);
  const [entries, setEntries] = useState<AclEntryDto[]>([]);
  const [users, setUsers] = useState<UserDto[]>([]);
  const [roles, setRoles] = useState<RoleDto[]>([]);
  const [saving, setSaving] = useState(false);
  const [form] = Form.useForm();
  const subjectKind = Form.useWatch('subjectKind', form);

  const loadEntries = async () => {
    try {
      const response = await api.get('/api/resource-acls/entries', {
        params: { resourceType: 'Customer', resourceId: customerId },
      });
      setEntries(unwrap<AclEntryDto[]>(response.data) ?? []);
    } catch (e) {
      message.error(extractError(e));
    }
  };

  useEffect(() => {
    if (!open) return;
    void loadEntries();
    const loadPrincipals = async () => {
      try {
        const [userResponse, roleResponse] = await Promise.all([api.get('/api/users'), api.get('/api/roles')]);
        setUsers((unwrap<UserDto[]>(userResponse.data) ?? []).filter((user) => user.isActive !== false));
        setRoles((unwrap<RoleDto[]>(roleResponse.data) ?? []).filter((role) => role.isActive !== false));
      } catch {
        setUsers([]);
        setRoles([]);
      }
    };
    void loadPrincipals();
  }, [open, customerId]);

  const userNames = useMemo(() => new Map(users.map((user) => [user.id, user.userName])), [users]);
  const roleNames = useMemo(() => new Map(roles.map((role) => [role.id, role.name])), [roles]);

  const removeEntry = async (entry: AclEntryDto) => {
    try {
      await api.delete('/api/resource-acls/entries', {
        data: {
          resourceType: entry.resourceType,
          resourceId: entry.resourceId,
          permissionName: entry.permissionName,
          subjectKind: entry.subjectKind,
          subjectKey: entry.subjectKey,
          effect: entry.effect,
        },
      });
      message.success('已移除');
      await loadEntries();
    } catch (e) {
      message.error(extractError(e));
    }
  };

  const clearEntries = async () => {
    try {
      await api.delete('/api/resource-acls/by-resource', {
        params: { resourceType: 'Customer', resourceId: customerId },
      });
      message.success('已清空');
      await loadEntries();
    } catch (e) {
      message.error(extractError(e));
    }
  };

  if (!canRead) return null;

  return (
    <>
      <Button type="link" size="small" style={{ padding: 0 }} onClick={() => setOpen(true)}>
        访问控制
      </Button>
      <Modal
        open={open}
        title={`客户访问控制 - ${customerLabel ?? customerId}`}
        width={760}
        footer={null}
        onCancel={() => setOpen(false)}
        destroyOnClose
      >
        <Space direction="vertical" style={{ width: '100%' }} size={16}>
          <Table<AclEntryDto>
            size="small"
            rowKey={(entry) => `${entry.permissionName}:${entry.subjectKind}:${entry.subjectKey}`}
            dataSource={entries}
            pagination={false}
            locale={{ emptyText: '暂无 ACL 行（非超管写操作将被拒绝）' }}
            columns={[
              { title: '权限', dataIndex: 'permissionName', width: 180 },
              {
                title: '主体',
                dataIndex: 'subjectKey',
                render: (_, entry) => {
                  const kind = subjectKindLabel(entry.subjectKind);
                  const name = entry.subjectKind === 1 || entry.subjectKind === 'User'
                    ? userNames.get(entry.subjectKey)
                    : roleNames.get(entry.subjectKey);
                  return (
                    <Space size={4}>
                      <Tag>{kind}</Tag>
                      <Typography.Text>{name ?? entry.subjectKey}</Typography.Text>
                    </Space>
                  );
                },
              },
              {
                title: '效果',
                dataIndex: 'effect',
                width: 100,
                render: (_, entry) => {
                  const effect = effectLabel(entry.effect);
                  return <Tag color={effect.color}>{effect.text}</Tag>;
                },
              },
              ...(canManage
                ? [{
                    title: '操作',
                    key: 'actions',
                    width: 90,
                    render: (_: unknown, entry: AclEntryDto) => (
                      <Popconfirm title="移除该 ACL 行？" onConfirm={() => removeEntry(entry)}>
                        <a style={{ color: '#ff4d4f' }}>移除</a>
                      </Popconfirm>
                    ),
                  }]
                : []),
            ]}
          />

          {canManage && (
            <Form
              form={form}
              layout="inline"
              initialValues={{ permissionName: 'Customer.Update', subjectKind: 'User', effect: 'Allow' }}
              onFinish={async (values) => {
                setSaving(true);
                try {
                  await api.post('/api/resource-acls/entries', {
                    resourceType: 'Customer',
                    resourceId: customerId,
                    permissionName: values.permissionName,
                    subjectKind: values.subjectKind,
                    subjectKey: values.subjectKey,
                    effect: values.effect,
                  });
                  message.success('已保存');
                  form.resetFields(['subjectKey']);
                  await loadEntries();
                } catch (e) {
                  message.error(extractError(e));
                } finally {
                  setSaving(false);
                }
              }}
            >
              <Form.Item name="permissionName" label="权限" rules={[{ required: true }]}>
                <Select style={{ width: 180 }} options={permissions.map((permission) => ({ value: permission, label: permission }))} />
              </Form.Item>
              <Form.Item name="subjectKind" label="主体" rules={[{ required: true }]}>
                <Select
                  style={{ width: 90 }}
                  options={[{ value: 'User', label: '用户' }, { value: 'Role', label: '角色' }]}
                  onChange={() => form.setFieldValue('subjectKey', undefined)}
                />
              </Form.Item>
              <Form.Item name="subjectKey" label="对象" rules={[{ required: true }]}>
                {subjectKind === 'Role' ? (
                  <Select
                    showSearch
                    style={{ width: 220 }}
                    optionFilterProp="label"
                    placeholder="选择角色"
                    options={roles.map((role) => ({ value: role.id, label: role.name }))}
                  />
                ) : (
                  <Select
                    showSearch
                    style={{ width: 220 }}
                    optionFilterProp="label"
                    placeholder="选择用户"
                    options={users.map((user) => ({ value: user.id, label: `${user.userName} (${user.email ?? user.id})` }))}
                  />
                )}
              </Form.Item>
              <Form.Item name="effect" label="效果" rules={[{ required: true }]}>
                <Select
                  style={{ width: 100 }}
                  options={[{ value: 'Allow', label: 'Allow' }, { value: 'Deny', label: 'Deny' }]}
                />
              </Form.Item>
              <Form.Item>
                <Button type="primary" htmlType="submit" loading={saving}>保存</Button>
              </Form.Item>
              <Form.Item>
                <Popconfirm title="清空该客户的全部 ACL 行？" onConfirm={clearEntries}>
                  <Button danger>清空</Button>
                </Popconfirm>
              </Form.Item>
            </Form>
          )}
        </Space>
      </Modal>
    </>
  );
}
