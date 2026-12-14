-- P1.6 / MES 版本化业务 DDL（PalORM 路线，版本 v1）。
-- 执行时机：部署侧显式应用（Mes:ApplySchema=true 时由示例宿主代为应用，幂等）；
-- 列集合与 Crest 预编译链发射的 crest.4 外部映射（mes_production_orders）逐列对应。
-- 类型采用 PalORM 生成器 PostgreSQL 方言映射：string -> TEXT，Guid -> UUID，
-- DateTime -> TIMESTAMPTZ，int -> INTEGER，enum（默认 TEXT 存储）-> TEXT。

CREATE TABLE IF NOT EXISTS mes_production_orders (
    id UUID PRIMARY KEY NOT NULL,
    tenant_id TEXT NOT NULL,
    order_number TEXT NOT NULL,
    material_code TEXT NOT NULL,
    quantity INTEGER NOT NULL,
    status TEXT NOT NULL,
    planned_start_date TIMESTAMPTZ NOT NULL,
    organization_id UUID NULL,
    concurrency_stamp TEXT NOT NULL,
    creation_time TIMESTAMPTZ NOT NULL,
    last_modification_time TIMESTAMPTZ NULL,
    creator_id UUID NULL,
    last_modifier_id UUID NULL
);

-- 租户内生产订单号唯一（领域不变量）。
CREATE UNIQUE INDEX IF NOT EXISTS ux_mes_production_orders_tenant_number
    ON mes_production_orders (tenant_id, order_number);
CREATE INDEX IF NOT EXISTS ix_mes_production_orders_tenant_start
    ON mes_production_orders (tenant_id, planned_start_date, order_number);
