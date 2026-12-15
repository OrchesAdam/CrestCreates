import { api, getAccessToken, getTenantId, unwrap } from './client';

export interface AgentChatSession {
  id: string;
  title: string;
  agentId: string;
  status: string;
  currentRunId?: string | null;
  messageCount: number;
  createdAt: string;
  updatedAt: string;
}

export interface AgentChatMessage {
  id: string;
  role: 'user' | 'assistant' | 'tool' | 'system';
  content: string;
  toolName?: string | null;
  runId?: string | null;
  createdAt: string;
}

export interface AgentChatRun {
  runId: string;
  status: string;
  task: string;
  resultCode?: string | null;
  outputId?: string | null;
  remainingModelTokens: number;
  remainingToolCalls: number;
}

export interface AgentChatApproval {
  approvalId: string;
  sessionId: string;
  runId: string;
  title: string;
  summary: string;
  toolName: string;
  argumentsJson?: string | null;
  status: string;
  requesterId: string;
  decidedBy?: string | null;
  comment?: string | null;
  createdAt: string;
  decidedAt?: string | null;
}

export interface AgentChatSessionDetail {
  session: AgentChatSession;
  messages: AgentChatMessage[];
  run?: AgentChatRun | null;
  approvals: AgentChatApproval[];
}

export async function getAgentChatSessions(): Promise<AgentChatSession[]> {
  const response = await api.get('/api/agent-sessions');
  return unwrap<AgentChatSession[]>(response.data) ?? [];
}

export async function createAgentChatSession(title?: string): Promise<AgentChatSession> {
  const response = await api.post('/api/agent-sessions', { title });
  return unwrap<AgentChatSession>(response.data);
}

export async function getAgentChatSession(sessionId: string): Promise<AgentChatSessionDetail> {
  const response = await api.get(`/api/agent-sessions/${sessionId}`);
  return unwrap<AgentChatSessionDetail>(response.data);
}

export async function sendAgentChatMessage(
  sessionId: string,
  content: string,
): Promise<AgentChatSessionDetail> {
  const response = await api.post(`/api/agent-sessions/${sessionId}/messages`, { content });
  return unwrap<AgentChatSessionDetail>(response.data);
}

export async function cancelAgentChatRun(sessionId: string): Promise<AgentChatSessionDetail> {
  const response = await api.post(`/api/agent-sessions/${sessionId}/cancel`);
  return unwrap<AgentChatSessionDetail>(response.data);
}

export async function getPendingAgentApprovals(): Promise<AgentChatApproval[]> {
  const response = await api.get('/api/agent-approvals');
  return unwrap<AgentChatApproval[]>(response.data) ?? [];
}

export async function decideAgentApproval(
  approvalId: string,
  approved: boolean,
  comment?: string,
): Promise<AgentChatApproval> {
  const response = await api.post(`/api/agent-approvals/${approvalId}/decide`, { approved, comment });
  return unwrap<AgentChatApproval>(response.data);
}

/** Streams one session's SSE events with bearer auth (EventSource cannot carry headers). */
export async function streamAgentChatEvents(
  sessionId: string,
  onEvent: (type: string, data: unknown) => void,
  signal: AbortSignal,
): Promise<void> {
  const response = await fetch(`/api/agent-sessions/${sessionId}/events`, {
    headers: {
      Authorization: `Bearer ${getAccessToken() ?? ''}`,
      'X-Tenant-Id': getTenantId(),
    },
    signal,
  });
  if (!response.ok || !response.body) {
    throw new Error(`事件流连接失败（HTTP ${response.status}）`);
  }

  const reader = response.body.getReader();
  const decoder = new TextDecoder();
  let buffer = '';
  for (;;) {
    const { done, value } = await reader.read();
    if (done) return;
    buffer += decoder.decode(value, { stream: true });
    let boundary = buffer.indexOf('\n\n');
    while (boundary >= 0) {
      const raw = buffer.slice(0, boundary);
      buffer = buffer.slice(boundary + 2);
      boundary = buffer.indexOf('\n\n');
      let type = 'message';
      let data = '';
      for (const line of raw.split('\n')) {
        if (line.startsWith('event: ')) type = line.slice(7).trim();
        else if (line.startsWith('data: ')) data += line.slice(6);
      }
      if (data) {
        try {
          onEvent(type, JSON.parse(data));
        } catch {
          // Ignore malformed frames; the next full refresh reconciles state.
        }
      }
    }
  }
}
