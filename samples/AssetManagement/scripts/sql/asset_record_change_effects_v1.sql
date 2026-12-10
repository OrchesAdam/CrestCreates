-- P5 D5/S5: asset.record-changed 消费效果回执（效果恰好一次的幂等锚点，版本 v1）。
-- 执行时机：宿主启动前由部署侧/金链脚本显式应用；启动期不执行生产 DDL（PORM-I08）。
-- 回执效果身份 = (message_id, tenant_id, asset_id)：同号同身份重复投递 → Duplicate；
-- 同号但身份不同 → Conflict。载荷内容完整性由 Runtime Outbox Writer 写入期保证。

CREATE TABLE IF NOT EXISTS asset_record_change_effects (
    message_id TEXT COLLATE "C" NOT NULL,
    tenant_id TEXT COLLATE "C" NOT NULL,
    asset_id UUID NOT NULL,
    recorded_at TIMESTAMPTZ NOT NULL,
    PRIMARY KEY (message_id)
);
