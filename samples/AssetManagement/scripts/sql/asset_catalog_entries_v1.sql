-- P5 D2 / S2: AssetCatalogEntry 生成 CRUD 轨业务 DDL（PalORM 路线，版本 v1）。
-- 执行时机：宿主启动前由部署侧/金链脚本显式应用；启动期不执行生产 DDL（PORM-I08）。
-- 列集合与 CRUD 预编译模型 + PalORM 生成器 PostgreSQL 方言 DDL 逐列对应。

CREATE TABLE IF NOT EXISTS asset_catalog_entries (
    id UUID PRIMARY KEY NOT NULL,
    tenant_id TEXT NOT NULL,
    code TEXT NOT NULL,
    name TEXT NOT NULL,
    description TEXT NULL,
    sort_order INTEGER NOT NULL,
    is_active BOOLEAN NOT NULL,
    organization_id UUID NULL,
    concurrency_stamp TEXT NOT NULL,
    creator_id UUID NULL,
    creation_time TIMESTAMPTZ NOT NULL,
    last_modification_time TIMESTAMPTZ NULL,
    last_modifier_id UUID NULL
);

-- 参考数据的业务唯一键：租户内目目录编码唯一。
CREATE UNIQUE INDEX IF NOT EXISTS ux_asset_catalog_entries_tenant_code
    ON asset_catalog_entries (tenant_id, code);
CREATE INDEX IF NOT EXISTS ix_asset_catalog_entries_listing
    ON asset_catalog_entries (tenant_id, is_active, sort_order, code, id);
