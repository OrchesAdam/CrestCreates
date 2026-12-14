import React, { useCallback, useEffect, useRef, useState } from 'react';
import {
  Alert,
  Button,
  Drawer,
  Empty,
  Input,
  Select,
  Space,
  Spin,
  Tag,
  Typography,
  message as antdMessage,
} from 'antd';
import { PlusOutlined, SendOutlined, StopOutlined } from '@ant-design/icons';
import { useNavigate } from 'react-router-dom';
import { extractError } from '../api/client';
import {
  AgentChatApproval,
  AgentChatMessage,
  AgentChatSession,
  AgentChatSessionDetail,
  cancelAgentChatRun,
  createAgentChatSession,
  getAgentChatSession,
  getAgentChatSessions,
  sendAgentChatMessage,
  streamAgentChatEvents,
} from '../api/copilot';

interface CopilotDrawerProps {
  open: boolean;
  onClose: () => void;
}

const statusMeta: Record<string, { color: string; label: string }> = {
  active: { color: 'default', label: '待开始' },
  running: { color: 'processing', label: '执行中' },
  'waiting-approval': { color: 'warning', label: '等待审批' },
  completed: { color: 'success', label: '已完成' },
  failed: { color: 'error', label: '失败' },
  cancelled: { color: 'default', label: '已取消' },
};

const suggestPrompts = [
  '查一下当前库存',
  '低库存补货，起草请购',
  '分析交付风险',
  '看看销售线索',
];

export default function CopilotDrawer({ open, onClose }: CopilotDrawerProps) {
  const navigate = useNavigate();
  const [sessions, setSessions] = useState<AgentChatSession[]>([]);
  const [sessionId, setSessionId] = useState<string>();
  const [detail, setDetail] = useState<AgentChatSessionDetail | null>(null);
  const [draft, setDraft] = useState('');
  const [sending, setSending] = useState(false);
  const [loading, setLoading] = useState(false);
  const bottomRef = useRef<HTMLDivElement>(null);

  const contextual = useRef(false);
  useEffect(() => {
    const prefill = (event: Event) => {
      const prompt = (event as CustomEvent<string>).detail;
      if (!prompt) return;
      contextual.current = true;
      setSessionId(undefined);
      setDetail(null);
      setDraft(prompt);
    };
    window.addEventListener('erp:open-copilot', prefill);
    return () => window.removeEventListener('erp:open-copilot', prefill);
  }, []);

  const refreshSessions = useCallback(async () => {
    try {
      const list = await getAgentChatSessions();
      setSessions(list);
      if (!contextual.current) setSessionId((current) => current ?? list[0]?.id);
    } catch (error) {
      antdMessage.error(extractError(error));
    }
  }, []);

  useEffect(() => {
    if (open) {
      void refreshSessions();
    }
  }, [open, refreshSessions]);

  useEffect(() => {
    if (!open || !sessionId) {
      setDetail(null);
      return;
    }

    let cancelled = false;
    const controller = new AbortController();
    const appendMessage = (incoming: AgentChatMessage) => {
      setDetail((previous) => {
        if (!previous || previous.messages.some((entry) => entry.id === incoming.id)) return previous;
        return { ...previous, messages: [...previous.messages, incoming] };
      });
    };
    const reload = () => {
      void getAgentChatSession(sessionId)
        .then((fresh) => {
          if (!cancelled) setDetail(fresh);
        })
        .catch(() => undefined);
    };

    (async () => {
      setLoading(true);
      try {
        const initial = await getAgentChatSession(sessionId);
        if (!cancelled) setDetail(initial);
      } catch (error) {
        if (!cancelled) antdMessage.error(extractError(error));
      } finally {
        if (!cancelled) setLoading(false);
      }
      try {
        await streamAgentChatEvents(
          sessionId,
          (type, data) => {
            if (cancelled) return;
            if (type === 'message.added') {
              appendMessage(data as AgentChatMessage);
              return;
            }
            if (type === 'session.updated') {
              setDetail((previous) =>
                previous ? { ...previous, session: data as AgentChatSession } : previous,
              );
              return;
            }
            reload();
          },
          controller.signal,
        );
      } catch {
        // The stream closes on abort and reconnects on the next session selection.
      }
    })();

    return () => {
      cancelled = true;
      controller.abort();
    };
  }, [open, sessionId]);

  useEffect(() => {
    bottomRef.current?.scrollIntoView({ behavior: 'smooth' });
  }, [detail?.messages.length]);

  const createSession = async () => {
    try {
      const created = await createAgentChatSession('Copilot 会话');
      setSessions((previous) => [created, ...previous]);
      setSessionId(created.id);
      setDetail({ session: created, messages: [], run: null, approvals: [] });
    } catch (error) {
      antdMessage.error(extractError(error));
    }
  };

  const send = async (content: string) => {
    const text = content.trim();
    if (!text) return;
    let target = sessionId;
    setSending(true);
    try {
      if (!target) {
        const created = await createAgentChatSession(text.slice(0, 24));
        target = created.id;
        setSessionId(created.id);
        setSessions((previous) => [created, ...previous]);
      }
      const fresh = await sendAgentChatMessage(target, text);
      setDetail(fresh);
      setDraft('');
      void refreshSessions();
    } catch (error) {
      antdMessage.error(extractError(error));
    } finally {
      setSending(false);
    }
  };

  const cancel = async () => {
    if (!sessionId) return;
    try {
      setDetail(await cancelAgentChatRun(sessionId));
      void refreshSessions();
    } catch (error) {
      antdMessage.error(extractError(error));
    }
  };

  const session = detail?.session;
  const status = session ? statusMeta[session.status] ?? { color: 'default', label: session.status } : null;
  const busy = session?.status === 'running' || session?.status === 'waiting-approval';
  const pendingApprovals = (detail?.approvals ?? []).filter((approval: AgentChatApproval) => approval.status === 'pending');

  return (
    <Drawer
      title={
        <Space>
          <span>业务助手</span>
          {status ? <Tag color={status.color}>{status.label}</Tag> : null}
        </Space>
      }
      placement="right"
      width={520}
      open={open}
      onClose={onClose}
      styles={{ body: { display: 'flex', flexDirection: 'column', padding: 12 } }}
    >
      <Space.Compact style={{ width: '100%', marginBottom: 8 }}>
        <Select
          style={{ flex: 1 }}
          value={sessionId}
          placeholder="选择会话"
          onChange={(value) => setSessionId(value)}
          options={sessions.map((entry) => ({
            value: entry.id,
            label: `${entry.title} · ${statusMeta[entry.status]?.label ?? entry.status}`,
          }))}
        />
        <Button icon={<PlusOutlined />} onClick={createSession}>
          新建
        </Button>
        {busy ? (
          <Button danger icon={<StopOutlined />} onClick={cancel}>
            取消
          </Button>
        ) : null}
      </Space.Compact>

      {pendingApprovals.map((approval) => (
        <Alert
          key={approval.approvalId}
          style={{ marginBottom: 8 }}
          type="warning"
          showIcon
          message={`等待审批：${approval.toolName}`}
          description={
            <Space direction="vertical" size={4}>
              <span>{approval.summary}</span>
              <span>
                申请已送交审批人，批准后助手将继续处理。
              </span>
              <Button
                size="small"
                type="primary"
                onClick={() => { onClose(); navigate('/approvals?kind=agent'); }}
              >
                去审批中心
              </Button>
            </Space>
          }
        />
      ))}

      <div style={{ flex: 1, overflowY: 'auto', paddingRight: 4 }} data-testid="copilot-messages">
        {loading ? (
          <div style={{ textAlign: 'center', paddingTop: 40 }}>
            <Spin />
          </div>
        ) : (detail?.messages?.length ?? 0) === 0 ? (
          <div style={{ paddingTop: 24 }}>
            <Empty
              image={Empty.PRESENTED_IMAGE_SIMPLE}
              description="直接提问，或点一个示例开始"
            />
            <Space wrap style={{ width: '100%', justifyContent: 'center', marginTop: 8 }}>
              {suggestPrompts.map((prompt) => (
                <Button
                  key={prompt}
                  size="small"
                  disabled={sending || busy}
                  onClick={() => void send(prompt)}
                >
                  {prompt}
                </Button>
              ))}
            </Space>
            <Typography.Paragraph
              type="secondary"
              style={{ marginTop: 16, fontSize: 12, textAlign: 'center', marginBottom: 0 }}
            >
              请购和公告草稿需要审批。补货按安全库存计算，发送前请核对待收货和已有请购。
            </Typography.Paragraph>
          </div>
        ) : (
          detail?.messages.map((entry) => <MessageBubble key={entry.id} message={entry} />)
        )}
        <div ref={bottomRef} />
      </div>

      {detail?.run ? (
        <details><summary>执行记录</summary>
          运行 {detail.run.runId.slice(0, 8)} · {detail.run.status} · 剩余预算 模型
          {detail.run.remainingModelTokens} / 工具 {detail.run.remainingToolCalls}
        </details>
      ) : null}

      <Space.Compact style={{ width: '100%', marginTop: 8 }}>
        <Input.TextArea
          value={draft}
          onChange={(event) => setDraft(event.target.value)}
          placeholder="告诉 Copilot 你想做什么…"
          autoSize={{ minRows: 1, maxRows: 4 }}
          onPressEnter={(event) => {
            if (!event.shiftKey) {
              event.preventDefault();
              void send(draft);
            }
          }}
        />
        <Button type="primary" icon={<SendOutlined />} loading={sending} disabled={busy} onClick={() => void send(draft)}>
          发送
        </Button>
      </Space.Compact>
    </Drawer>
  );
}

function MessageBubble({ message }: { message: AgentChatMessage }) {
  if (message.role === 'tool') {
    return (
      <div style={{ margin: '6px 0' }}>
        <details><summary>查看数据来源</summary>{message.toolName}
        <pre
          style={{
            margin: '4px 0 0',
            padding: 8,
            background: '#f6f8fa',
            borderRadius: 6,
            fontSize: 12,
            maxHeight: 160,
            overflow: 'auto',
            whiteSpace: 'pre-wrap',
          }}
        >
          {prettyJson(message.content)}
        </pre></details>
      </div>
    );
  }

  if (message.role === 'system') {
    return (
      <div style={{ margin: '6px 0' }}>
        <Typography.Text type="secondary" italic>
          {message.content}
        </Typography.Text>
      </div>
    );
  }

  const isUser = message.role === 'user';
  return (
    <div style={{ display: 'flex', justifyContent: isUser ? 'flex-end' : 'flex-start', margin: '6px 0' }}>
      <div
        style={{
          maxWidth: '85%',
          padding: '8px 12px',
          borderRadius: 8,
          background: isUser ? '#1677ff' : '#f0f2f5',
          color: isUser ? '#fff' : 'rgba(0,0,0,0.88)',
          whiteSpace: 'pre-wrap',
        }}
      >
        {message.content}
      </div>
    </div>
  );
}

function prettyJson(content: string): string {
  try {
    return JSON.stringify(JSON.parse(content), null, 2);
  } catch {
    return content;
  }
}
