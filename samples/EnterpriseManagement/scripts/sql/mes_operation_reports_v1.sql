-- P2.1 / MES 报工流水 DDL（PalORM 路线，版本 v1）。
-- 插入型事实表：写入即生效，不提供更新/删除路径。

CREATE TABLE IF NOT EXISTS mes_operation_reports (
    id UUID PRIMARY KEY NOT NULL,
    tenant_id TEXT NOT NULL,
    work_order_id UUID NOT NULL,
    production_order_id UUID NOT NULL,
    quantity INTEGER NOT NULL,
    qualified_quantity INTEGER NOT NULL,
    note TEXT NULL,
    reported_by_user_id UUID NOT NULL,
    reported_at TIMESTAMPTZ NOT NULL,
    organization_id UUID NULL,
    concurrency_stamp TEXT NOT NULL,
    creation_time TIMESTAMPTZ NOT NULL,
    last_modification_time TIMESTAMPTZ NULL,
    creator_id UUID NULL,
    last_modifier_id UUID NULL
);

CREATE INDEX IF NOT EXISTS ix_mes_operation_reports_tenant_work_order
    ON mes_operation_reports (tenant_id, work_order_id, reported_at, id);
