import React, { useEffect, useMemo, useState } from 'react';
import { ApartmentOutlined, IdcardOutlined, PlusOutlined, TeamOutlined } from '@ant-design/icons';
import {
  Button, Card, Empty, Form, Input, InputNumber, Modal, Popconfirm, Select, Space, Switch, Table, Tag, Tree, message,
} from 'antd';
import type { DataNode } from 'antd/es/tree';
import { api, extractError, unwrap } from '../../api/client';
import { useAuth } from '../../auth/AuthContext';

interface UnitDto {
  id: string;
  parentId?: string | null;
  name: string;
  code?: string | null;
  sortOrder: number;
  isActive: boolean;
}

interface PositionDto {
  id: string;
  name: string;
  code?: string | null;
  isActive: boolean;
}

interface MembershipDto {
  id: string;
  userId: string;
  organizationUnitId: string;
  positionId?: string | null;
  isPrimary: boolean;
  isActive: boolean;
}

interface UserDto {
  id: string;
  userName: string;
  isActive: boolean;
}

interface UnitNode extends DataNode {
  unit: UnitDto;
  children?: UnitNode[];
}

export default function OrganizationPage() {
  const { hasPermission } = useAuth();
  const canManage = hasPermission('OrganizationManagement.Manage');
  const canReadUsers = hasPermission('IdentityManagement.Users.Read');

  const [units, setUnits] = useState<UnitDto[]>([]);
  const [positions, setPositions] = useState<PositionDto[]>([]);
  const [users, setUsers] = useState<UserDto[]>([]);
  const [memberships, setMemberships] = useState<MembershipDto[]>([]);
  const [selectedUnitId, setSelectedUnitId] = useState<string>();

  const [unitModal, setUnitModal] = useState<{ open: boolean; unit?: UnitDto; parentId?: string }>({ open: false });
  const [positionModal, setPositionModal] = useState<{ open: boolean; position?: PositionDto }>({ open: false });
  const [membershipModalOpen, setMembershipModalOpen] = useState(false);

  const [unitForm] = Form.useForm();
  const [positionForm] = Form.useForm();
  const [membershipForm] = Form.useForm();

  const loadUnits = async () => {
    try {
      const response = await api.get('/api/organization/units');
      setUnits(unwrap<UnitDto[]>(response.data) ?? []);
    } catch (error) {
      message.error(extractError(error));
    }
  };

  const loadPositions = async () => {
    try {
      const response = await api.get('/api/organization/positions');
      setPositions(unwrap<PositionDto[]>(response.data) ?? []);
    } catch (error) {
      message.error(extractError(error));
    }
  };

  const loadUsers = async () => {
    if (!canReadUsers) return;
    try {
      const response = await api.get('/api/users');
      setUsers(unwrap<UserDto[]>(response.data) ?? []);
    } catch {
      setUsers([]);
    }
  };

  const loadMemberships = async (unitId?: string) => {
    if (!unitId) {
      setMemberships([]);
      return;
    }
    try {
      const response = await api.get('/api/organization/memberships', { params: { organizationUnitId: unitId } });
      setMemberships(unwrap<MembershipDto[]>(response.data) ?? []);
    } catch (error) {
      message.error(extractError(error));
    }
  };

  useEffect(() => {
    void loadUnits();
    void loadPositions();
    void loadUsers();
  }, []);

  useEffect(() => {
    void loadMemberships(selectedUnitId);
  }, [selectedUnitId]);

  const treeData = useMemo<UnitNode[]>(() => {
    const nodes = new Map<string, UnitNode>();
    units.forEach((unit) => nodes.set(unit.id, { key: unit.id, title: unit.name, unit, children: [] }));
    const roots: UnitNode[] = [];
    units.forEach((unit) => {
      const node = nodes.get(unit.id)!;
      const parent = unit.parentId ? nodes.get(unit.parentId) : undefined;
      if (parent) parent.children!.push(node);
      else roots.push(node);
    });
    const sort = (list: UnitNode[]) => {
      list.sort((left, right) => left.unit.sortOrder - right.unit.sortOrder || left.unit.name.localeCompare(right.unit.name));
      list.forEach((node) => sort(node.children as UnitNode[]));
      list.forEach((node) => {
        if (node.children && node.children.length === 0) delete node.children;
      });
    };
    sort(roots);
    return roots;
  }, [units]);

  const unitOptions = units
    .filter((unit) => unit.isActive)
    .map((unit) => ({ label: unit.name, value: unit.id }));
  const positionOptions = positions
    .filter((position) => position.isActive)
    .map((position) => ({ label: position.name, value: position.id }));
  const userOptions = users
    .filter((user) => user.isActive)
    .map((user) => ({ label: user.userName, value: user.id }));

  const openCreateUnit = (parentId?: string) => {
    unitForm.resetFields();
    unitForm.setFieldsValue({ sortOrder: 0, parentId });
    setUnitModal({ open: true, parentId });
  };

  const openEditUnit = (unit: UnitDto) => {
    unitForm.resetFields();
    unitForm.setFieldsValue({
      name: unit.name,
      code: unit.code ?? undefined,
      sortOrder: unit.sortOrder,
      parentId: unit.parentId ?? undefined,
    });
    setUnitModal({ open: true, unit });
  };

  const submitUnit = async () => {
    const values = await unitForm.validateFields();
    try {
      if (unitModal.unit) {
        await api.put(`/api/organization/units/${unitModal.unit.id}`, values);
      } else {
        await api.post('/api/organization/units', values);
      }
      message.success('部门已保存');
      setUnitModal({ open: false });
      await loadUnits();
    } catch (error) {
      message.error(extractError(error));
    }
  };

  const toggleUnit = async (unit: UnitDto) => {
    try {
      await api.patch(`/api/organization/units/${unit.id}/active`, null, { params: { isActive: !unit.isActive } });
      message.success('状态已切换');
      await loadUnits();
    } catch (error) {
      message.error(extractError(error));
    }
  };

  const openCreatePosition = () => {
    positionForm.resetFields();
    setPositionModal({ open: true });
  };

  const openEditPosition = (position: PositionDto) => {
    positionForm.resetFields();
    positionForm.setFieldsValue({ name: position.name, code: position.code ?? undefined });
    setPositionModal({ open: true, position });
  };

  const submitPosition = async () => {
    const values = await positionForm.validateFields();
    try {
      if (positionModal.position) {
        await api.put(`/api/organization/positions/${positionModal.position.id}`, values);
      } else {
        await api.post('/api/organization/positions', values);
      }
      message.success('岗位已保存');
      setPositionModal({ open: false });
      await loadPositions();
    } catch (error) {
      message.error(extractError(error));
    }
  };

  const togglePosition = async (position: PositionDto) => {
    try {
      await api.patch(`/api/organization/positions/${position.id}/active`, null, { params: { isActive: !position.isActive } });
      message.success('状态已切换');
      await loadPositions();
    } catch (error) {
      message.error(extractError(error));
    }
  };

  const openMembership = () => {
    membershipForm.resetFields();
    membershipForm.setFieldsValue({ organizationUnitId: selectedUnitId, isPrimary: false });
    setMembershipModalOpen(true);
  };

  const submitMembership = async () => {
    const values = await membershipForm.validateFields();
    try {
      await api.post('/api/organization/memberships', values);
      message.success('成员已分配');
      setMembershipModalOpen(false);
      await loadMemberships(selectedUnitId);
    } catch (error) {
      message.error(extractError(error));
    }
  };

  const removeMembership = async (membership: MembershipDto) => {
    try {
      await api.delete(`/api/organization/memberships/${membership.id}`, { params: { userId: membership.userId } });
      message.success('成员已移除');
      await loadMemberships(selectedUnitId);
    } catch (error) {
      message.error(extractError(error));
    }
  };

  const resolveUserName = (userId: string) => users.find((user) => user.id === userId)?.userName ?? userId;
  const resolveUnitName = (unitId: string) => units.find((unit) => unit.id === unitId)?.name ?? unitId;
  const resolvePositionName = (positionId?: string | null) =>
    positionId ? positions.find((position) => position.id === positionId)?.name ?? positionId : '-';

  const renderUnitTitle = (node: UnitNode) => (
    <Space>
      <span>{node.unit.name}</span>
      {node.unit.code ? <Tag>{node.unit.code}</Tag> : null}
      {!node.unit.isActive ? <Tag color="red">停用</Tag> : null}
      {canManage ? (
        <>
          <a onClick={(event) => { event.stopPropagation(); openCreateUnit(node.unit.id); }}>新增子部门</a>
          <a onClick={(event) => { event.stopPropagation(); openEditUnit(node.unit); }}>编辑</a>
          <a onClick={(event) => { event.stopPropagation(); void toggleUnit(node.unit); }}>
            {node.unit.isActive ? '停用' : '启用'}
          </a>
        </>
      ) : null}
    </Space>
  );

  return (
    <Space direction="vertical" style={{ width: '100%' }} size="middle">
      <Card
        title={<Space><ApartmentOutlined />组织架构</Space>}
        extra={canManage ? (
          <Button type="primary" icon={<PlusOutlined />} onClick={() => openCreateUnit()}>
            新建部门
          </Button>
        ) : null}
      >
        {treeData.length === 0 ? (
          <Empty description="暂无部门" />
        ) : (
          <Tree
            blockNode
            defaultExpandAll
            selectedKeys={selectedUnitId ? [selectedUnitId] : []}
            onSelect={(keys) => setSelectedUnitId(keys[0] as string | undefined)}
            treeData={treeData}
            titleRender={(node) => renderUnitTitle(node as UnitNode)}
          />
        )}
      </Card>

      <Card
        title={<Space><IdcardOutlined />岗位</Space>}
        extra={canManage ? (
          <Button icon={<PlusOutlined />} onClick={openCreatePosition}>
            新建岗位
          </Button>
        ) : null}
      >
        <Table<PositionDto>
          rowKey="id"
          size="small"
          pagination={false}
          dataSource={positions}
          columns={[
            { title: '岗位', dataIndex: 'name' },
            { title: '编码', dataIndex: 'code', render: (value: string | null) => value ?? '-' },
            {
              title: '状态', dataIndex: 'isActive', width: 90,
              render: (value: boolean) => (value ? <Tag color="green">启用</Tag> : <Tag>停用</Tag>),
            },
            {
              title: '操作', width: 160,
              render: (_, record) => (canManage ? (
                <Space>
                  <a onClick={() => openEditPosition(record)}>编辑</a>
                  <a onClick={() => void togglePosition(record)}>{record.isActive ? '停用' : '启用'}</a>
                </Space>
              ) : '-'),
            },
          ]}
        />
      </Card>

      <Card
        title={<Space><TeamOutlined />成员</Space>}
        extra={canManage && selectedUnitId ? (
          <Button icon={<PlusOutlined />} onClick={openMembership}>
            分配成员
          </Button>
        ) : null}
      >
        {!selectedUnitId ? (
          <Empty description="请选择部门查看成员" />
        ) : (
          <Table<MembershipDto>
            rowKey="id"
            size="small"
            pagination={false}
            dataSource={memberships}
            columns={[
              { title: '用户', dataIndex: 'userId', render: (value: string) => resolveUserName(value) },
              { title: '部门', dataIndex: 'organizationUnitId', render: (value: string) => resolveUnitName(value) },
              { title: '岗位', dataIndex: 'positionId', render: (value: string | null) => resolvePositionName(value) },
              {
                title: '主归属', dataIndex: 'isPrimary', width: 90,
                render: (value: boolean) => (value ? <Tag color="blue">主</Tag> : '-'),
              },
              {
                title: '状态', dataIndex: 'isActive', width: 90,
                render: (value: boolean) => (value ? <Tag color="green">在岗</Tag> : <Tag>已移除</Tag>),
              },
              {
                title: '操作', width: 100,
                render: (_, record) => (canManage && record.isActive ? (
                  <Popconfirm title="移除该成员？" onConfirm={() => void removeMembership(record)}>
                    <a style={{ color: '#ff4d4f' }}>移除</a>
                  </Popconfirm>
                ) : '-'),
              },
            ]}
          />
        )}
      </Card>

      <Modal
        open={unitModal.open}
        title={unitModal.unit ? '编辑部门' : '新建部门'}
        onCancel={() => setUnitModal({ open: false })}
        onOk={() => void submitUnit()}
        destroyOnClose
      >
        <Form form={unitForm} layout="vertical">
          <Form.Item name="parentId" label="上级部门">
            <Select allowClear showSearch optionFilterProp="label" options={unitOptions} placeholder="不选则为根部门" />
          </Form.Item>
          <Form.Item name="name" label="名称" rules={[{ required: true }]}>
            <Input maxLength={200} />
          </Form.Item>
          <Form.Item name="code" label="编码">
            <Input maxLength={64} />
          </Form.Item>
          <Form.Item name="sortOrder" label="排序">
            <InputNumber min={0} max={9999} style={{ width: '100%' }} />
          </Form.Item>
        </Form>
      </Modal>

      <Modal
        open={positionModal.open}
        title={positionModal.position ? '编辑岗位' : '新建岗位'}
        onCancel={() => setPositionModal({ open: false })}
        onOk={() => void submitPosition()}
        destroyOnClose
      >
        <Form form={positionForm} layout="vertical">
          <Form.Item name="name" label="名称" rules={[{ required: true }]}>
            <Input maxLength={200} />
          </Form.Item>
          <Form.Item name="code" label="编码">
            <Input maxLength={64} />
          </Form.Item>
        </Form>
      </Modal>

      <Modal
        open={membershipModalOpen}
        title="分配成员"
        onCancel={() => setMembershipModalOpen(false)}
        onOk={() => void submitMembership()}
        destroyOnClose
      >
        <Form form={membershipForm} layout="vertical">
          <Form.Item name="userId" label="用户" rules={[{ required: true }]}>
            {canReadUsers && userOptions.length > 0 ? (
              <Select showSearch optionFilterProp="label" options={userOptions} />
            ) : (
              <Input placeholder="用户 ID (GUID)" />
            )}
          </Form.Item>
          <Form.Item name="organizationUnitId" label="部门" rules={[{ required: true }]}>
            <Select showSearch optionFilterProp="label" options={unitOptions} />
          </Form.Item>
          <Form.Item name="positionId" label="岗位">
            <Select allowClear showSearch optionFilterProp="label" options={positionOptions} />
          </Form.Item>
          <Form.Item name="isPrimary" label="设为主任职" valuePropName="checked">
            <Switch />
          </Form.Item>
        </Form>
      </Modal>
    </Space>
  );
}
