-- P5 D5/S5: asset.record-changed 消费效果回执（效果恰好一次的幂等锚点，版本 v1）。
-- 执行时机：宿主启动前由部署侧/金链脚本显式应用；启动期不执行生产 DDL（PORM-I08）。

CREATE TABLE IF NOT EXISTS asset_record_change_effects (
    message_id TEXT COLLATE "C" NOT NULL,
    tenant_id TEXT COLLATE "C" NOT NULL,
    asset_id UUID NOT NULL,
    recorded_at TIMESTAMPTZ NOT NULL,
    PRIMARY KEY (message_id)
);
