-- P2.2 / CRM 业务 DDL（PalORM 路线，版本 v1）。
-- 列集合与 crest.4 外部映射（crm_leads / crm_opportunities / crm_quotes / crm_contracts）逐列对应；
-- 跨聚合完整性由应用层保证（无跨表 FK）。decimal -> NUMERIC(18,2)，enum -> TEXT。

CREATE TABLE IF NOT EXISTS crm_leads (
    id UUID PRIMARY KEY NOT NULL,
    tenant_id TEXT NOT NULL,
    code TEXT NOT NULL,
    name TEXT NOT NULL,
    source TEXT NOT NULL,
    contact_name TEXT NOT NULL,
    contact_phone TEXT NULL,
    owner_user_id TEXT NULL,
    status TEXT NOT NULL,
    opportunity_id UUID NULL,
    organization_id UUID NULL,
    concurrency_stamp TEXT NOT NULL,
    creation_time TIMESTAMPTZ NOT NULL,
    last_modification_time TIMESTAMPTZ NULL,
    creator_id UUID NULL,
    last_modifier_id UUID NULL
);

CREATE UNIQUE INDEX IF NOT EXISTS ux_crm_leads_tenant_code
    ON crm_leads (tenant_id, code);

CREATE TABLE IF NOT EXISTS crm_opportunities (
    id UUID PRIMARY KEY NOT NULL,
    tenant_id TEXT NOT NULL,
    code TEXT NOT NULL,
    name TEXT NOT NULL,
    customer_id UUID NOT NULL,
    lead_id UUID NULL,
    estimated_amount NUMERIC(18,2) NOT NULL,
    owner_user_id TEXT NULL,
    status TEXT NOT NULL,
    organization_id UUID NULL,
    concurrency_stamp TEXT NOT NULL,
    creation_time TIMESTAMPTZ NOT NULL,
    last_modification_time TIMESTAMPTZ NULL,
    creator_id UUID NULL,
    last_modifier_id UUID NULL
);

CREATE UNIQUE INDEX IF NOT EXISTS ux_crm_opportunities_tenant_code
    ON crm_opportunities (tenant_id, code);
CREATE INDEX IF NOT EXISTS ix_crm_opportunities_tenant_customer
    ON crm_opportunities (tenant_id, customer_id, code, id);

CREATE TABLE IF NOT EXISTS crm_quotes (
    id UUID PRIMARY KEY NOT NULL,
    tenant_id TEXT NOT NULL,
    quote_number TEXT NOT NULL,
    opportunity_id UUID NOT NULL,
    amount NUMERIC(18,2) NOT NULL,
    valid_until TIMESTAMPTZ NOT NULL,
    status TEXT NOT NULL,
    organization_id UUID NULL,
    concurrency_stamp TEXT NOT NULL,
    creation_time TIMESTAMPTZ NOT NULL,
    last_modification_time TIMESTAMPTZ NULL,
    creator_id UUID NULL,
    last_modifier_id UUID NULL
);

CREATE UNIQUE INDEX IF NOT EXISTS ux_crm_quotes_tenant_number
    ON crm_quotes (tenant_id, quote_number);
CREATE INDEX IF NOT EXISTS ix_crm_quotes_tenant_opportunity
    ON crm_quotes (tenant_id, opportunity_id, quote_number, id);

CREATE TABLE IF NOT EXISTS crm_contracts (
    id UUID PRIMARY KEY NOT NULL,
    tenant_id TEXT NOT NULL,
    contract_number TEXT NOT NULL,
    opportunity_id UUID NOT NULL,
    quote_id UUID NOT NULL,
    amount NUMERIC(18,2) NOT NULL,
    signed_at TIMESTAMPTZ NULL,
    status TEXT NOT NULL,
    organization_id UUID NULL,
    concurrency_stamp TEXT NOT NULL,
    creation_time TIMESTAMPTZ NOT NULL,
    last_modification_time TIMESTAMPTZ NULL,
    creator_id UUID NULL,
    last_modifier_id UUID NULL
);

CREATE UNIQUE INDEX IF NOT EXISTS ux_crm_contracts_tenant_number
    ON crm_contracts (tenant_id, contract_number);
CREATE INDEX IF NOT EXISTS ix_crm_contracts_tenant_opportunity
    ON crm_contracts (tenant_id, opportunity_id, contract_number, id);
