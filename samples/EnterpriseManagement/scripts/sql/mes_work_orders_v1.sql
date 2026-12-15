-- P2.1 / MES 工单 DDL（PalORM 路线，版本 v1）。
-- 列集合与 crest.4 外部映射（mes_work_orders）逐列对应；跨聚合完整性由应用层保证（无跨表 FK）。

CREATE TABLE IF NOT EXISTS mes_work_orders (
    id UUID PRIMARY KEY NOT NULL,
    tenant_id TEXT NOT NULL,
    production_order_id UUID NOT NULL,
    operation_code TEXT NOT NULL,
    operation_name TEXT NOT NULL,
    planned_quantity INTEGER NOT NULL,
    completed_quantity INTEGER NOT NULL,
    qualified_quantity INTEGER NOT NULL,
    status TEXT NOT NULL,
    started_at TIMESTAMPTZ NULL,
    completed_at TIMESTAMPTZ NULL,
    organization_id UUID NULL,
    concurrency_stamp TEXT NOT NULL,
    creation_time TIMESTAMPTZ NOT NULL,
    last_modification_time TIMESTAMPTZ NULL,
    creator_id UUID NULL,
    last_modifier_id UUID NULL
);

CREATE UNIQUE INDEX IF NOT EXISTS ux_mes_work_orders_tenant_order_operation
    ON mes_work_orders (tenant_id, production_order_id, operation_code);
CREATE INDEX IF NOT EXISTS ix_mes_work_orders_tenant_order
    ON mes_work_orders (tenant_id, production_order_id, operation_code, id);
