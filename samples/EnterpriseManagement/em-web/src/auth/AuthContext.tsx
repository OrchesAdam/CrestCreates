import React, { createContext, useCallback, useContext, useEffect, useMemo, useState } from 'react';
import { api, clearTokens, getAccessToken, getTenantId, parseJwt, setTenantId, unwrap } from '../api/client';
import { login as loginRequest } from '../api/auth';

interface OperationIdentity {
  userId: string;
  tenantId: string | null;
}

interface AuthState {
  operationIdentity: OperationIdentity | null;
  isAuthenticated: boolean;
  userName: string;
  userId: string;
  tenantId: string;
  permissions: string[];
  loading: boolean;
  login: (username: string, password: string) => Promise<void>;
  logout: () => void;
  hasPermission: (permission: string) => boolean;
  switchTenant: (tenantId: string) => void;
  reloadPermissions: () => Promise<void>;
}

const AuthContext = createContext<AuthState>(null!);

export function AuthProvider({ children }: { children: React.ReactNode }) {
  const [operationIdentity, setOperationIdentity] = useState<OperationIdentity | null>(null);
  const [userName, setUserName] = useState('');
  const [userId, setUserId] = useState('');
  const [tenantId, setTenantIdState] = useState('');
  const [permissions, setPermissions] = useState<string[]>([]);
  const [salesManager, setSalesManager] = useState(false);
  const [isSuperAdmin, setIsSuperAdmin] = useState(false);
  const [loading, setLoading] = useState(true);
  const [isAuthenticated, setIsAuthenticated] = useState(!!getAccessToken());

  const loadIdentity = useCallback(async () => {
    setOperationIdentity(null);
    const token = getAccessToken();
    if (!token) {
      setIsAuthenticated(false);
      setLoading(false);
      return;
    }
    const claims = parseJwt(token);
    const name = claims['unique_name'] ?? claims['name'] ?? claims['preferred_username'] ?? '';
    const id = claims['sub'] ?? claims['nameidentifier'] ?? '';
    setUserName(name);
    setUserId(id);
    setTenantIdState(claims['tenantid'] ?? '');
    const roles = claims.role ?? claims.roles ?? claims['http://schemas.microsoft.com/ws/2008/06/identity/claims/role'];
    setSalesManager([roles].flat().some(role => String(role).toLowerCase() === 'sales-manager'));
    setIsSuperAdmin(claims['is_super_admin'] === 'true' || claims['is_super_admin'] === 'True');
    setIsAuthenticated(true);
    if (id) {
      try {
        const resp = await api.get('/api/permission-grants/me');
        const payload = unwrap<{ userId?: string; tenantId?: string | null; permissions?: string[] }>(resp.data);
        setPermissions(payload?.permissions ?? []);
        if (payload?.userId === id) {
          setOperationIdentity({ userId: id, tenantId: payload.tenantId || null });
        }
      } catch {
        setPermissions([]);
      }
    }
    setLoading(false);
  }, []);

  useEffect(() => {
    loadIdentity();
  }, [loadIdentity]);

  const login = useCallback(async (username: string, password: string) => {
    await loginRequest(username, password);
    await loadIdentity();
  }, [loadIdentity]);

  const logout = useCallback(() => {
    clearTokens();
    setOperationIdentity(null);
    setIsAuthenticated(false);
    setUserName('');
    setUserId('');
    setPermissions([]);
  }, []);

  const hasPermission = useCallback(
    (permission: string) => {
      // Sales approval checks membership even for a super administrator.
      if (permission.startsWith('SalesApproval.')) return isSuperAdmin ? salesManager : permissions.includes(permission);
      return isSuperAdmin || permissions.includes(permission);
    },
    [isSuperAdmin, permissions, salesManager],
  );

  const switchTenant = useCallback((tenantId: string) => {
    setTenantId(tenantId);
    window.location.reload();
  }, []);

  const value = useMemo<AuthState>(
    () => ({
      operationIdentity,
      isAuthenticated,
      userName,
      userId,
      tenantId,
      permissions,
      loading,
      login,
      logout,
      hasPermission,
      switchTenant,
      reloadPermissions: loadIdentity,
    }),
    [operationIdentity, isAuthenticated, userName, userId, tenantId, permissions, loading, login, logout, hasPermission, switchTenant, loadIdentity],
  );

  return <AuthContext.Provider value={value}>{children}</AuthContext.Provider>;
}

export function useAuth(): AuthState {
  return useContext(AuthContext);
}

export { getTenantId };