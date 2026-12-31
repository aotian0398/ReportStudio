-- ============================================================
-- 电商数据分析练习库（PostgreSQL）
-- 覆盖：留存 / 漏斗 / 复购 / 连续登录 / 每组 TopN /
--       行转列 / GMV·退款率·客单价 / 规则命中率(电商治理)
-- 数据窗口：2026-11-01 ~ 2026-12-30
-- 规模：1000 用户 / 20 店铺 / 200 SKU / 6000 订单 /
--       约 3.4 万行为事件 / 数百个连续登录段 / 8 条治理规则
--
-- 用法：
--   psql -U postgres -d reportstudio_practice -f docs/sql/seed_ecommerce.sql
-- 要求 PostgreSQL 13+。脚本为确定性造数（不使用 random()），
-- 在单个事务中执行，任一步失败会整体回滚。
-- ============================================================

BEGIN;

DROP TABLE IF EXISTS
    rule_hits, rule_scans, rules,
    refunds, events, login_log,
    order_items, orders, skus, shops, users
CASCADE;

-- ------------------------------------------------------------
-- 1. 表结构
-- ------------------------------------------------------------

CREATE TABLE users (
    user_id       int PRIMARY KEY,
    register_time timestamp NOT NULL,
    channel       varchar(16) NOT NULL,          -- app / mini / web
    city          varchar(16) NOT NULL
);

CREATE TABLE shops (
    shop_id   int PRIMARY KEY,
    shop_name varchar(50) NOT NULL,
    category  varchar(30) NOT NULL              -- 女装 / 数码 / 食品 / 美妆 / 家居
);

CREATE TABLE skus (
    sku_id   int PRIMARY KEY,
    sku_name varchar(50) NOT NULL,
    shop_id  int NOT NULL REFERENCES shops(shop_id),
    category varchar(30) NOT NULL,
    price    numeric(10,2) NOT NULL
);

CREATE TABLE orders (
    order_id      int PRIMARY KEY,
    user_id       int NOT NULL REFERENCES users(user_id),
    shop_id       int NOT NULL REFERENCES shops(shop_id),
    channel       varchar(16) NOT NULL,
    amount        numeric(12,2) NOT NULL DEFAULT 0,   -- 由 order_items 汇总回填
    status        varchar(10) NOT NULL,               -- paid / cancelled / unpaid
    create_time   timestamp NOT NULL,
    pay_time      timestamp,                          -- 未支付为 NULL
    dt            date NOT NULL,                      -- 下单日期
    refund_amount numeric(12,2) NOT NULL DEFAULT 0    -- 累计退款金额，由 refunds 回填
);

CREATE TABLE order_items (
    order_id int NOT NULL REFERENCES orders(order_id),
    sku_id   int NOT NULL REFERENCES skus(sku_id),
    qty      int NOT NULL,
    price    numeric(10,2) NOT NULL,
    PRIMARY KEY (order_id, sku_id)
);

CREATE TABLE events (
    event_id   bigserial PRIMARY KEY,
    user_id    int NOT NULL,
    event_type varchar(16) NOT NULL,   -- view / cart / submit_order / pay
    item_id    int,
    order_id   int,
    event_time timestamp NOT NULL,
    dt         date NOT NULL
);

CREATE TABLE login_log (
    login_id   bigserial PRIMARY KEY,
    user_id    int NOT NULL,
    login_time timestamp NOT NULL
);

CREATE TABLE refunds (
    refund_id     bigserial PRIMARY KEY,
    order_id      int NOT NULL REFERENCES orders(order_id),
    refund_amount numeric(12,2) NOT NULL,
    refund_time   timestamp NOT NULL
);

CREATE TABLE rules (
    rule_id   int PRIMARY KEY,
    rule_name varchar(60) NOT NULL,
    rule_type varchar(30) NOT NULL
);

CREATE TABLE rule_scans (
    scan_id     bigserial PRIMARY KEY,
    rule_id     int NOT NULL REFERENCES rules(rule_id),
    target_type varchar(10) NOT NULL,        -- shop / order / product
    target_id   int NOT NULL,
    scan_time   timestamp NOT NULL,
    dt          date NOT NULL,
    UNIQUE (rule_id, target_type, target_id, dt)   -- 每条规则每天对每个目标只扫一次
);

CREATE TABLE rule_hits (
    hit_id        bigserial PRIMARY KEY,
    rule_id       int NOT NULL REFERENCES rules(rule_id),
    target_type   varchar(10) NOT NULL,
    target_id     int NOT NULL,
    hit_time      timestamp NOT NULL,
    dt            date NOT NULL,
    hit_score     numeric(5,2) NOT NULL,     -- 规则打分 40~99
    confirmed     smallint NOT NULL DEFAULT 0,   -- 1=最终确认违规，0=未确认(可能是误伤)
    appeal_result varchar(10),               -- NULL / success / rejected
    handled       boolean NOT NULL DEFAULT false
);

-- ------------------------------------------------------------
-- 2. 造数：用户 / 店铺 / 商品
-- ------------------------------------------------------------

INSERT INTO users (user_id, register_time, channel, city)
SELECT i,
       DATE '2026-11-01'
         + ((i * 37) % 60) * INTERVAL '1 day'
         + ((i * 7) % 24) * INTERVAL '1 hour'
         + ((i * 13) % 60) * INTERVAL '1 minute',
       (ARRAY['app','mini','web'])[1 + i % 3],
       (ARRAY['上海','北京','广州','深圳','杭州','成都'])[1 + (i * 5) % 6]
FROM generate_series(1, 1000) AS g(i);

INSERT INTO shops (shop_id, shop_name, category)
SELECT i,
       '店铺' || lpad(i::text, 2, '0'),
       (ARRAY['女装','数码','食品','美妆','家居'])[1 + (i - 1) % 5]
FROM generate_series(1, 20) AS g(i);

INSERT INTO skus (sku_id, sku_name, shop_id, category, price)
SELECT s.i,
       'SKU' || lpad(s.i::text, 3, '0'),
       sh.shop_id,
       sh.category,
       (10 + ((s.i * 17) % 490))::numeric(10,2)
FROM generate_series(1, 200) AS s(i)
JOIN shops sh ON sh.shop_id = 1 + ((s.i - 1) / 10);   -- 每个店铺 10 个 SKU

-- ------------------------------------------------------------
-- 3. 订单（6000 单）与订单明细
--    每个用户分到 6 单；下单时间不早于注册时间
-- ------------------------------------------------------------

INSERT INTO orders (order_id, user_id, shop_id, channel, status, create_time, pay_time, dt)
SELECT g.g,
       u.user_id,
       1 + ((g.g * 7) % 20),
       (ARRAY['app','mini','web'])[1 + g.g % 3],
       CASE WHEN g.g % 10 <= 6 THEN 'paid'
            WHEN g.g % 10 <= 8 THEN 'cancelled'
            ELSE 'unpaid' END,
       o.ts,
       CASE WHEN g.g % 10 <= 6
            THEN o.ts + ((5 + (g.g % 50)) * INTERVAL '1 minute') END,
       o.ts::date
FROM generate_series(1, 6000) AS g(g)
JOIN users u ON u.user_id = 1 + ((g.g * 131) % 1000)
CROSS JOIN LATERAL (
    SELECT GREATEST(
        u.register_time,
        (u.register_time::date
          + (((g.g * 29 + u.user_id * 7)
              % ((DATE '2026-12-30' - u.register_time::date) + 1)) * INTERVAL '1 day'))
          + (((g.g * 13) % 24) * INTERVAL '1 hour')
          + (((g.g * 17) % 60) * INTERVAL '1 minute')
    ) AS ts
) o;

-- 每个订单 1~3 个同店铺 SKU
INSERT INTO order_items (order_id, sku_id, qty, price)
SELECT o.order_id,
       (o.shop_id - 1) * 10 + (1 + ((o.order_id * 3 + k.n * 7) % 10)),
       1 + ((o.order_id + k.n) % 3),
       s.price
FROM orders o
JOIN generate_series(1, 3) AS k(n)
  ON k.n <= 1 + (o.order_id % 3)
JOIN skus s
  ON s.sku_id = (o.shop_id - 1) * 10 + (1 + ((o.order_id * 3 + k.n * 7) % 10));

-- 回填订单金额 = 明细合计
UPDATE orders o
SET amount = x.total
FROM (
    SELECT order_id, SUM(qty * price) AS total
    FROM order_items
    GROUP BY order_id
) x
WHERE o.order_id = x.order_id;

-- 让约 40% 的用户只保留 1 笔已支付订单，复购率才有区分度
UPDATE orders o
SET status = 'cancelled',
    pay_time = NULL
WHERE o.status = 'paid'
  AND o.user_id % 5 < 2
  AND o.order_id <> (
      SELECT MIN(x.order_id)
      FROM orders x
      WHERE x.user_id = o.user_id AND x.status = 'paid'
  );

-- ------------------------------------------------------------
-- 4. 退款（含部分退款 / 全额退款 / 同一订单多次退款）
-- ------------------------------------------------------------

INSERT INTO refunds (order_id, refund_amount, refund_time)
SELECT o.order_id,
       CASE WHEN o.order_id % 37 = 0 THEN round(o.amount * 0.25, 2)
            WHEN o.order_id % 3  = 0 THEN o.amount
            ELSE round(o.amount * 0.30, 2) END,
       o.pay_time + ((1 + o.order_id % 7) * INTERVAL '1 day')
FROM orders o
WHERE o.status = 'paid'
  AND o.order_id % 10 IN (0, 1, 2);

-- 少量订单发生第二次退款（验证“先按订单聚合再 JOIN”，否则金额会被放大）
INSERT INTO refunds (order_id, refund_amount, refund_time)
SELECT o.order_id,
       round(o.amount * 0.20, 2),
       o.pay_time + (10 * INTERVAL '1 day')
FROM orders o
WHERE o.status = 'paid'
  AND o.order_id % 37 = 0
  AND o.order_id % 10 IN (0, 1, 2);

-- 回填订单累计退款金额
UPDATE orders o
SET refund_amount = COALESCE(r.total, 0)
FROM (
    SELECT order_id, SUM(refund_amount) AS total
    FROM refunds
    GROUP BY order_id
) r
WHERE o.order_id = r.order_id;

-- ------------------------------------------------------------
-- 5. 用户行为事件（留存 + 漏斗）
--    每个用户注册后 0~20 天，按确定性规则活跃并产生漏斗事件：
--    view ⊇ cart ⊇ submit_order ⊇ pay
-- ------------------------------------------------------------

INSERT INTO events (user_id, event_type, item_id, order_id, event_time, dt)
SELECT u.user_id,
       e.event_type,
       CASE WHEN e.event_type <> 'view'
            THEN 1 + ((u.user_id * 3 + k.k + e.step) % 200) END,
       NULL,
       (u.register_time::date + k.k * INTERVAL '1 day')
         + (9 * INTERVAL '1 hour')
         + (e.step * INTERVAL '15 minutes')
         + ((u.user_id % 50) * INTERVAL '1 minute'),
       u.register_time::date + k.k
FROM users u
JOIN generate_series(0, 20) AS k(k) ON true
CROSS JOIN LATERAL (
    VALUES (1, 'view'), (2, 'cart'), (3, 'submit_order'), (4, 'pay')
) AS e(step, event_type)
WHERE (u.user_id / 4 + k.k * 3) % 4 <> 0
  AND u.register_time::date + k.k <= DATE '2026-12-30'
  AND CASE e.step
        WHEN 1 THEN true
        WHEN 2 THEN (u.user_id + k.k) % 7 <> 0
        WHEN 3 THEN (u.user_id + k.k) % 7 <> 0
                AND (u.user_id * 2 + k.k * 3) % 7 <> 0
        ELSE        (u.user_id + k.k) % 7 <> 0
                AND (u.user_id * 2 + k.k * 3) % 7 <> 0
                AND (u.user_id * 3 + k.k * 2) % 11 = 0
      END;

-- ------------------------------------------------------------
-- 6. 登录日志（连续登录）
--    前 300 个用户，每人 1~2 段登录，每段连续 1~6 天，两段间隔 8~16 天
-- ------------------------------------------------------------

WITH params AS (
    SELECT u.user_id,
           1 + (u.user_id % 2) AS run_count,
           (DATE '2026-11-01' + ((u.user_id * 11) % 30) * INTERVAL '1 day')::date AS base_date,
           8 + (u.user_id % 9) AS gap_days
    FROM users u
    WHERE u.user_id <= 300
)
INSERT INTO login_log (user_id, login_time)
SELECT p.user_id,
       (p.base_date
         + (r.run_no * p.gap_days + d.n) * INTERVAL '1 day'
         + ((7 + (d.n % 12)) * INTERVAL '1 hour'))::timestamp
FROM params p
CROSS JOIN LATERAL generate_series(0, p.run_count - 1) AS r(run_no)
CROSS JOIN LATERAL generate_series(0, 1 + ((p.user_id + r.run_no * 5) % 6)) AS d(n)
WHERE p.base_date + (r.run_no * p.gap_days + d.n) * INTERVAL '1 day' <= DATE '2026-12-30';

-- ------------------------------------------------------------
-- 7. 治理规则 / 扫描 / 命中
--    12 月 1 日 ~ 12 月 30 日；命中由扫描按确定性比例产生，
--    hit_score 高更容易 confirmed，低分且满足条件记为申诉成功（误伤）
-- ------------------------------------------------------------

INSERT INTO rules (rule_id, rule_name, rule_type) VALUES
    (1, '虚假交易-高频下单',     'trade'),
    (2, '虚假交易-同设备多账号', 'trade'),
    (3, '刷单-金额异常',         'order'),
    (4, '刷单-物流异常',         'order'),
    (5, '违禁词-商品标题',       'product'),
    (6, '低价引流',              'product'),
    (7, '黄牛-抢购频次',         'order'),
    (8, '劣质商品-差评率',       'product');

-- 店铺类规则：每天扫描全部 20 家店铺
INSERT INTO rule_scans (rule_id, target_type, target_id, scan_time, dt)
SELECT r.rule_id, 'shop', s.shop_id,
       (DATE '2026-12-01' + d.n)::timestamp + INTERVAL '2 hours',
       DATE '2026-12-01' + d.n
FROM rules r
JOIN shops s ON true
JOIN generate_series(0, 29) AS d(n) ON true
WHERE r.rule_id IN (1, 2);

-- 订单类规则：扫描约 30% 的订单
INSERT INTO rule_scans (rule_id, target_type, target_id, scan_time, dt)
SELECT r.rule_id, 'order', o.order_id,
       o.create_time + INTERVAL '3 hours',
       o.dt
FROM rules r
JOIN orders o ON o.order_id % 10 < 3
WHERE r.rule_id IN (3, 4, 7);

-- 商品类规则：每天扫描 1~60 号商品
INSERT INTO rule_scans (rule_id, target_type, target_id, scan_time, dt)
SELECT r.rule_id, 'product', p.sku_id,
       (DATE '2026-12-01' + d.n)::timestamp + INTERVAL '4 hours',
       DATE '2026-12-01' + d.n
FROM rules r
JOIN skus p ON p.sku_id <= 60
JOIN generate_series(0, 29) AS d(n) ON true
WHERE r.rule_id IN (5, 6, 8);

-- 命中：按规则不同命中率从扫描中抽取；命中分 40~99
INSERT INTO rule_hits
    (rule_id, target_type, target_id, hit_time, dt, hit_score, confirmed, appeal_result, handled)
SELECT s.rule_id, s.target_type, s.target_id,
       s.scan_time + INTERVAL '10 minutes',
       s.dt,
       c.score,
       CASE WHEN c.score >= c.cutoff THEN 1 ELSE 0 END,
       CASE WHEN c.score < c.cutoff AND (s.target_id + s.rule_id) % 3 = 0 THEN 'success'
            WHEN c.score >= c.cutoff AND (s.target_id * 7 + s.rule_id) % 5 = 0 THEN 'rejected'
            ELSE NULL END,
       CASE WHEN c.score >= c.cutoff THEN true ELSE false END
FROM rule_scans s
CROSS JOIN LATERAL (
    SELECT 40 + ((s.target_id * 13 + s.rule_id * 7) % 60)::numeric AS score,
           CASE s.rule_id
               WHEN 1 THEN 65 WHEN 2 THEN 70 WHEN 3 THEN 60 WHEN 4 THEN 75
               WHEN 5 THEN 55 WHEN 6 THEN 60 WHEN 7 THEN 70 ELSE 58
           END AS cutoff
) c
WHERE (s.target_id * 37 + s.rule_id * 17) % 100 <
      CASE s.rule_id
          WHEN 1 THEN 25 WHEN 2 THEN 15 WHEN 3 THEN 20 WHEN 4 THEN 10
          WHEN 5 THEN 30 WHEN 6 THEN 25 WHEN 7 THEN 18 ELSE 22
      END
  AND (s.target_id + (s.dt - DATE '2026-12-01')) % 7 <> 0;

-- ------------------------------------------------------------
-- 8. 索引与统计信息
-- ------------------------------------------------------------

CREATE INDEX idx_orders_user_pay      ON orders (user_id, pay_time);
CREATE INDEX idx_orders_dt_status     ON orders (dt, status);
CREATE INDEX idx_orders_shop          ON orders (shop_id);
CREATE INDEX idx_events_user_time     ON events (user_id, event_time);
CREATE INDEX idx_events_dt_type       ON events (dt, event_type);
CREATE INDEX idx_login_user_time      ON login_log (user_id, login_time);
CREATE INDEX idx_order_items_sku      ON order_items (sku_id);
CREATE INDEX idx_refunds_order        ON refunds (order_id);
CREATE INDEX idx_rule_scans_rule_dt   ON rule_scans (rule_id, dt);
CREATE INDEX idx_rule_hits_rule_dt    ON rule_hits (rule_id, dt);
CREATE INDEX idx_rule_hits_target     ON rule_hits (target_type, target_id);

ANALYZE;

COMMIT;

-- ============================================================
-- 可选：验证数据量
-- ============================================================
-- SELECT 'users' AS tbl, count(*) FROM users
-- UNION ALL SELECT 'shops', count(*) FROM shops
-- UNION ALL SELECT 'skus', count(*) FROM skus
-- UNION ALL SELECT 'orders', count(*) FROM orders
-- UNION ALL SELECT 'order_items', count(*) FROM order_items
-- UNION ALL SELECT 'events', count(*) FROM events
-- UNION ALL SELECT 'login_log', count(*) FROM login_log
-- UNION ALL SELECT 'refunds', count(*) FROM refunds
-- UNION ALL SELECT 'rule_scans', count(*) FROM rule_scans
-- UNION ALL SELECT 'rule_hits', count(*) FROM rule_hits;
