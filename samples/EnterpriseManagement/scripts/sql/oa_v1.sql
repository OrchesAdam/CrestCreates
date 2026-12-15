-- P2.3 / OA 业务 DDL（PalORM 路线，版本 v1）。
-- 列集合与 crest.4 外部映射（oa_announcements / oa_leave_requests / oa_expense_claims）逐列对应；
-- 跨聚合完整性由应用层保证（无跨表 FK）。decimal -> NUMERIC(18,2)，enum -> TEXT。

CREATE TABLE IF NOT EXISTS oa_announcements (
    id UUID PRIMARY KEY NOT NULL,
    tenant_id TEXT NOT NULL,
    title TEXT NOT NULL,
    content TEXT NOT NULL,
    publisher_id TEXT NULL,
    published_at TIMESTAMPTZ NULL,
    status TEXT NOT NULL,
    organization_id UUID NULL,
    concurrency_stamp TEXT NOT NULL,
    creation_time TIMESTAMPTZ NOT NULL,
    last_modification_time TIMESTAMPTZ NULL,
    creator_id UUID NULL,
    last_modifier_id UUID NULL
);

CREATE INDEX IF NOT EXISTS ix_oa_announcements_tenant_status
    ON oa_announcements (tenant_id, status, creation_time);

CREATE TABLE IF NOT EXISTS oa_leave_requests (
    id UUID PRIMARY KEY NOT NULL,
    tenant_id TEXT NOT NULL,
    requester_id TEXT NOT NULL,
    leave_type TEXT NOT NULL,
    start_date TIMESTAMPTZ NOT NULL,
    end_date TIMESTAMPTZ NOT NULL,
    days NUMERIC(18,2) NOT NULL,
    reason TEXT NOT NULL,
    status TEXT NOT NULL,
    approver_id TEXT NULL,
    decision_comment TEXT NULL,
    decided_at TIMESTAMPTZ NULL,
    organization_id UUID NULL,
    concurrency_stamp TEXT NOT NULL,
    creation_time TIMESTAMPTZ NOT NULL,
    last_modification_time TIMESTAMPTZ NULL,
    creator_id UUID NULL,
    last_modifier_id UUID NULL
);

CREATE INDEX IF NOT EXISTS ix_oa_leave_requests_tenant_status
    ON oa_leave_requests (tenant_id, status, creation_time);

CREATE TABLE IF NOT EXISTS oa_expense_claims (
    id UUID PRIMARY KEY NOT NULL,
    tenant_id TEXT NOT NULL,
    claimant_id TEXT NOT NULL,
    title TEXT NOT NULL,
    amount NUMERIC(18,2) NOT NULL,
    notes TEXT NULL,
    status TEXT NOT NULL,
    approver_id TEXT NULL,
    decision_comment TEXT NULL,
    decided_at TIMESTAMPTZ NULL,
    organization_id UUID NULL,
    concurrency_stamp TEXT NOT NULL,
    creation_time TIMESTAMPTZ NOT NULL,
    last_modification_time TIMESTAMPTZ NULL,
    creator_id UUID NULL,
    last_modifier_id UUID NULL
);

CREATE INDEX IF NOT EXISTS ix_oa_expense_claims_tenant_status
    ON oa_expense_claims (tenant_id, status, creation_time);
