import React, { useState } from 'react';
import { LockOutlined, UserOutlined } from '@ant-design/icons';
import { Alert, Button, Card, Form, Input, Select, Space, Tag, Typography } from 'antd';
import { useNavigate } from 'react-router-dom';
import { useAuth } from '../../auth/AuthContext';
import { extractError, getTenantId, setTenantId } from '../../api/client';

interface DemoAccount {
  label: string;
  username: string;
  password: string;
  tenant: string;
  hint: string;
}

const demoAccounts: DemoAccount[] = [
  { label: '管理员', username: 'admin', password: 'Admin123!', tenant: 'host', hint: '全功能：Copilot、单据、系统配置' },
  { label: '审批人', username: 'oa-approver', password: 'OaApprover#2026', tenant: 'host', hint: '处理请购 / OA / Agent 审批' },
  { label: '租户 B', username: 'tenant-b-admin', password: 'TenantBAdmin#2026', tenant: 'tenant-b', hint: '验证租户隔离' },
];

interface LoginForm {
  tenant: string;
  username: string;
  password: string;
}

export default function LoginPage() {
  const { login } = useAuth();
  const navigate = useNavigate();
  const [form] = Form.useForm<LoginForm>();
  const [error, setError] = useState('');
  const [loading, setLoading] = useState(false);

  const onFinish = async (values: LoginForm) => {
    setError('');
    setLoading(true);
    try {
      setTenantId(values.tenant);
      await login(values.username, values.password);
      navigate('/dashboard');
    } catch (e) {
      setError(extractError(e));
    } finally {
      setLoading(false);
    }
  };

  const fillAccount = (account: DemoAccount) => {
    form.setFieldsValue({
      tenant: account.tenant,
      username: account.username,
      password: account.password,
    });
    setError('');
  };

  return (
    <div
      style={{
        minHeight: '100vh',
        display: 'flex',
        alignItems: 'center',
        justifyContent: 'center',
        background: 'linear-gradient(135deg, #f0f5ff 0%, #e6f4ff 100%)',
      }}
    >
      <Card style={{ width: 440 }}>
        <Typography.Title level={3} style={{ textAlign: 'center', marginBottom: 8 }}>
          CrestCreates ERP
        </Typography.Title>
        <Typography.Paragraph type="secondary" style={{ textAlign: 'center' }}>
          企业资源计划示例系统 · 先用下方演示账号一键填充
        </Typography.Paragraph>
        {error && <Alert type="error" message={error} style={{ marginBottom: 16 }} showIcon />}
        <Form
          form={form}
          onFinish={onFinish}
          initialValues={{ tenant: getTenantId() || 'host', username: 'admin' }}
        >
          <Form.Item name="tenant" label="租户" rules={[{ required: true }]}>
            <Select
              options={[
                { label: 'host（主租户）', value: 'host' },
                { label: 'tenant-b（第二租户）', value: 'tenant-b' },
              ]}
            />
          </Form.Item>
          <Form.Item name="username" rules={[{ required: true, message: '请输入用户名' }]}>
            <Input prefix={<UserOutlined />} placeholder="用户名" size="large" />
          </Form.Item>
          <Form.Item name="password" rules={[{ required: true, message: '请输入密码' }]}>
            <Input.Password prefix={<LockOutlined />} placeholder="密码" size="large" />
          </Form.Item>
          <Button type="primary" htmlType="submit" block size="large" loading={loading}>
            登录
          </Button>
        </Form>
        <Typography.Text type="secondary" style={{ display: 'block', marginTop: 20, marginBottom: 8 }}>
          演示账号（点击自动填充）
        </Typography.Text>
        <Space direction="vertical" style={{ width: '100%' }} size={8}>
          {demoAccounts.map((account) => (
            <Button key={account.username} block onClick={() => fillAccount(account)} style={{ textAlign: 'left' }}>
              <Tag color="blue">{account.label}</Tag>
              {account.username}
              <Typography.Text type="secondary" style={{ marginLeft: 8, fontSize: 12 }}>
                {account.hint}
              </Typography.Text>
            </Button>
          ))}
        </Space>
        <Typography.Paragraph type="secondary" style={{ marginTop: 16, marginBottom: 0, fontSize: 12 }}>
          演示数据每租户独立；审批人账号用于演示“高风险操作 → 审批 → 自动继续”的闭环。
        </Typography.Paragraph>
      </Card>
    </div>
  );
}
