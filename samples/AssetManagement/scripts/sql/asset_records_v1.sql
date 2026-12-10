-- P5 D2 / S1: AssetManagement 金链业务 DDL（PalORM 路线，版本 v1）。
-- 执行时机：宿主启动前由部署侧显式应用；启动期不执行生产 DDL（PORM-I08）。
-- 列集合与 Crest 预编译链发射的 crest.4 外部映射（asset_records）逐列对应；
-- 类型采用 PalORM 生成器 PostgreSQL 方言映射：string -> TEXT，Guid -> UUID，
-- DateTime -> TIMESTAMPTZ，bool -> BOOLEAN，enum（默认 TEXT 存储）-> TEXT。

CREATE TABLE IF NOT EXISTS asset_records (
    id UUID PRIMARY KEY NOT NULL,
    tenant_id TEXT NOT NULL,
    asset_tag TEXT NOT NULL,
    name TEXT NOT NULL,
    description TEXT NOT NULL,
    category TEXT NOT NULL,
    organization_id UUID NULL,
    location TEXT NULL,
    status TEXT NOT NULL,
    assigned_user_id TEXT NULL,
    active_assignment_id UUID NULL,
    maintenance_workflow_instance_id TEXT NULL,
    concurrency_stamp TEXT NOT NULL,
    creation_time TIMESTAMPTZ NOT NULL,
    last_modification_time TIMESTAMPTZ NULL,
    creator_id UUID NULL,
    last_modifier_id UUID NULL
);

-- 与 SqliteAssetStore 契约一致的业务唯一键：租户内资产标签唯一。
CREATE UNIQUE INDEX IF NOT EXISTS ux_asset_records_tenant_tag
    ON asset_records (tenant_id, asset_tag);
CREATE INDEX IF NOT EXISTS ix_asset_records_tenant_organization
    ON asset_records (tenant_id, organization_id, asset_tag, id);

CREATE TABLE IF NOT EXISTS asset_assignments (
    id UUID PRIMARY KEY NOT NULL,
    tenant_id TEXT NOT NULL,
    asset_id UUID NOT NULL,
    user_id TEXT NOT NULL,
    organization_id UUID NOT NULL,
    assigned_at TIMESTAMPTZ NOT NULL,
    returned_at TIMESTAMPTZ NULL,
    FOREIGN KEY (asset_id) REFERENCES asset_records (id)
);
CREATE INDEX IF NOT EXISTS ix_asset_assignments_active
    ON asset_assignments (tenant_id, asset_id, returned_at);

CREATE TABLE IF NOT EXISTS maintenance_records (
    id UUID PRIMARY KEY NOT NULL,
    tenant_id TEXT NOT NULL,
    asset_id UUID NOT NULL,
    organization_id UUID NULL,
    workflow_instance_id TEXT NOT NULL,
    requested_by TEXT NOT NULL,
    completed_by TEXT NOT NULL,
    note TEXT NOT NULL,
    approved BOOLEAN NOT NULL,
    completed_at TIMESTAMPTZ NOT NULL,
    FOREIGN KEY (asset_id) REFERENCES asset_records (id)
);
