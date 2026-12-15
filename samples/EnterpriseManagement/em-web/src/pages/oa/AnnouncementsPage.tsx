import React, { useCallback, useEffect, useState } from 'react';
import { Button, Card, Form, Input, message, Modal, Popconfirm, Space, Table, Tag } from 'antd';
import { api, extractError, unwrap } from '../../api/client';
import { useAuth } from '../../auth/AuthContext';

interface AnnouncementDto {
  id: string;
  title: string;
  content: string;
  publisherId?: string;
  publishedAt?: string;
  status: 'Draft' | 'Published' | 'Withdrawn';
  creationTime: string;
}

const statusTag = (status: AnnouncementDto['status']) => {
  switch (status) {
    case 'Published': return <Tag color="success">已发布</Tag>;
    case 'Withdrawn': return <Tag>已撤回</Tag>;
    default: return <Tag color="processing">草稿</Tag>;
  }
};

export default function AnnouncementsPage() {
  const { hasPermission } = useAuth();
  const [items, setItems] = useState<AnnouncementDto[]>([]);
  const [loading, setLoading] = useState(false);
  const [form] = Form.useForm();
  const [editor, setEditor] = useState<{ mode: 'create' | 'edit'; id?: string } | null>(null);
  const [viewing, setViewing] = useState<AnnouncementDto | null>(null);

  const load = useCallback(async () => {
    setLoading(true);
    try {
      const response = await api.get('/api/oa-announcements');
      setItems(unwrap<AnnouncementDto[]>(response.data) ?? []);
    } catch (e) {
      message.error(extractError(e));
    } finally {
      setLoading(false);
    }
  }, []);

  useEffect(() => {
    void load();
  }, [load]);

  const openCreate = () => {
    setEditor({ mode: 'create' });
    form.resetFields();
  };

  const openEdit = (record: AnnouncementDto) => {
    setEditor({ mode: 'edit', id: record.id });
    form.setFieldsValue({ title: record.title, content: record.content });
  };

  const submitEditor = async () => {
    try {
      const values = await form.validateFields();
      if (editor?.mode === 'edit' && editor.id) {
        await api.put(`/api/oa-announcements/${editor.id}`, values);
        message.success('公告已更新');
      } else {
        await api.post('/api/oa-announcements', values);
        message.success('公告已创建');
      }
      setEditor(null);
      await load();
    } catch (e) {
      if ((e as { errorFields?: unknown }).errorFields) return;
      message.error(extractError(e));
    }
  };

  const runAction = async (route: string, success: string) => {
    try {
      await api.post(route);
      message.success(success);
      await load();
    } catch (e) {
      message.error(extractError(e));
    }
  };

  const remove = async (id: string) => {
    try {
      await api.delete(`/api/oa-announcements/${id}`);
      message.success('公告已删除');
      await load();
    } catch (e) {
      message.error(extractError(e));
    }
  };

  return (
    <Card
      title="公司公告"
      extra={(
        <Space>
          <Button onClick={() => void load()} loading={loading}>刷新</Button>
          {hasPermission('OaAnnouncement.Create') && (
            <Button type="primary" onClick={openCreate}>新建公告</Button>
          )}
        </Space>
      )}
    >
      <Table<AnnouncementDto>
        rowKey="id"
        size="small"
        loading={loading}
        dataSource={items}
        pagination={{ pageSize: 10 }}
        columns={[
          {
            title: '标题', dataIndex: 'title',
            render: (value: string, record) => <a onClick={() => setViewing(record)}>{value}</a>,
          },
          { title: '状态', dataIndex: 'status', width: 100, render: (value: AnnouncementDto['status']) => statusTag(value) },
          { title: '发布人', dataIndex: 'publisherId', width: 180, render: (value?: string) => value ?? '-' },
          {
            title: '发布时间', dataIndex: 'publishedAt', width: 180,
            render: (value?: string) => (value ? new Date(value).toLocaleString() : '-'),
          },
          {
            title: '创建时间', dataIndex: 'creationTime', width: 180,
            render: (value: string) => new Date(value).toLocaleString(),
          },
          {
            title: '操作', key: 'actions', width: 220,
            render: (_: unknown, record) => (
              <Space size={12}>
                {record.status === 'Draft' && hasPermission('OaAnnouncement.Update') && (
                  <a onClick={() => openEdit(record)}>编辑</a>
                )}
                {record.status === 'Draft' && hasPermission('OaAnnouncement.Publish') && (
                  <a onClick={() => runAction(`/api/oa-announcements/${record.id}/publish`, '公告已发布')}>发布</a>
                )}
                {record.status === 'Published' && hasPermission('OaAnnouncement.Withdraw') && (
                  <Popconfirm title="确认撤回该公告？" onConfirm={() => runAction(`/api/oa-announcements/${record.id}/withdraw`, '公告已撤回')}>
                    <a>撤回</a>
                  </Popconfirm>
                )}
                {record.status !== 'Published' && hasPermission('OaAnnouncement.Delete') && (
                  <Popconfirm title="确认删除该公告？" onConfirm={() => void remove(record.id)}>
                    <a style={{ color: '#ff4d4f' }}>删除</a>
                  </Popconfirm>
                )}
              </Space>
            ),
          },
        ]}
      />

      <Modal
        title={editor?.mode === 'edit' ? '编辑公告' : '新建公告'}
        open={editor !== null}
        onOk={() => void submitEditor()}
        onCancel={() => setEditor(null)}
        destroyOnClose
        width={640}
      >
        <Form form={form} layout="vertical">
          <Form.Item name="title" label="标题" rules={[{ required: true }]}>
            <Input maxLength={200} />
          </Form.Item>
          <Form.Item name="content" label="内容" rules={[{ required: true }]}>
            <Input.TextArea rows={6} maxLength={4000} showCount />
          </Form.Item>
        </Form>
      </Modal>

      <Modal
        title={viewing?.title}
        open={viewing !== null}
        onCancel={() => setViewing(null)}
        footer={<Button onClick={() => setViewing(null)}>关闭</Button>}
        width={640}
      >
        <div style={{ whiteSpace: 'pre-wrap' }}>{viewing?.content}</div>
        <div style={{ marginTop: 16, color: '#888' }}>
          {viewing?.publisherId && `发布人：${viewing.publisherId}；`}
          {viewing?.publishedAt && `发布时间：${new Date(viewing.publishedAt).toLocaleString()}`}
        </div>
      </Modal>
    </Card>
  );
}
