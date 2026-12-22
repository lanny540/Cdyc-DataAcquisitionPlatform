\echo '=== 1. 迁移版本（2026-12-22 压缩后期望 1 行：20261222064510_InitialCreate；若多于 1 行说明该库仍在旧迁移链，先按 README 对齐历史表）==='
SELECT "MigrationId", "ProductVersion"
FROM "__EFMigrationsHistory"
ORDER BY "MigrationId";

\echo '=== 2. 业务表完整性（期望 26 张全部为 t）==='
SELECT tbl AS "表名", (to_regclass('public.' || tbl) IS NOT NULL) AS "已存在"
FROM unnest(ARRAY[
    'collection_points',
    'collection_alert_events',
    'collection_point_domain_shares',
    'collection_data_records',
    'managed_data_definitions',
    'server_connections',
    'audit_logs',
    'business_domains',
    'departments',
    'permissions',
    'roles',
    'domain_pages',
    'app_users',
    'department_domain_grants',
    'role_permissions',
    'external_identities',
    'user_roles',
    'directory_sync_issues',
    'energy_media',
    'energy_org_units',
    'energy_systems',
    'energy_usage_types',
    'energy_meters',
    'energy_readings',
    'shift_schedule_snapshot',
    'screen_hub_cards'
]) AS x(tbl)
ORDER BY tbl;

\echo '=== 3. 基础字典行数（期望：域4 权限点5 角色4 角色权限3 介质5 用途5 系统5）==='
SELECT 'business_domains' AS "表", count(*) AS "行数" FROM business_domains
UNION ALL SELECT 'permissions',   count(*) FROM permissions
UNION ALL SELECT 'roles',         count(*) FROM roles
UNION ALL SELECT 'role_permissions', count(*) FROM role_permissions
UNION ALL SELECT 'energy_media',       count(*) FROM energy_media
UNION ALL SELECT 'energy_usage_types', count(*) FROM energy_usage_types
UNION ALL SELECT 'energy_systems',     count(*) FROM energy_systems
ORDER BY 1;

\echo '=== 4. 角色与权限点对应关系 ==='
SELECT r.code AS "角色", r.page_level AS "页面等级", r.is_enabled AS "启用",
       coalesce(string_agg(p.code, ', ' ORDER BY p.code), '(无)') AS "权限点"
FROM roles r
LEFT JOIN role_permissions rp ON rp.role_id = r.id
LEFT JOIN permissions p ON p.id = rp.permission_id
GROUP BY r.code, r.page_level, r.is_enabled
ORDER BY r.code;

\echo '=== 5. 超级管理员检查（期望 1 个；为 0 时应用首次启动会自动创建）==='
SELECT u.user_name AS "账号", u.display_name AS "姓名",
       u.is_enabled AS "启用", u.must_change_password AS "首登改密", u.created_at AS "创建时间"
FROM app_users u
JOIN user_roles ur ON ur.user_id = u.id
JOIN roles r ON r.id = ur.role_id
WHERE r.code = 'super-admin';

\echo '=== 6. 页面归属（首次启动后才有数据，期望 20 行、is_orphaned 全为 f）==='
SELECT count(*) AS "页面数",
       count(*) FILTER (WHERE is_orphaned) AS "已下线",
       count(*) FILTER (WHERE access_level = 2) AS "配置类"
FROM domain_pages;

\echo '=== 7. 外键悬空检查（四组期望均为 0）==='
SELECT 'collection_data_records 指向不存在的采集点' AS "检查项", count(*) AS "悬空行数"
FROM collection_data_records d
LEFT JOIN collection_points p ON p.id = d.collection_point_id
WHERE p.id IS NULL
UNION ALL
SELECT 'domain_pages 指向不存在的域', count(*)
FROM domain_pages pg
LEFT JOIN business_domains bd ON bd.id = pg.domain_id
WHERE bd.id IS NULL
UNION ALL
SELECT 'energy_meters 指向不存在的介质', count(*)
FROM energy_meters m
LEFT JOIN energy_media md ON md.id = m.medium_id
WHERE md.id IS NULL
UNION ALL
SELECT 'energy_readings 指向不存在的表计', count(*)
FROM energy_readings rd
LEFT JOIN energy_meters m ON m.id = rd.meter_id
WHERE m.id IS NULL;

\echo '=== 8. 排班快照表约束（单行表：id 必须恒为 1）==='
SELECT conname AS "约束名", pg_get_constraintdef(oid) AS "定义"
FROM pg_constraint
WHERE conrelid = 'shift_schedule_snapshot'::regclass;

\echo '=== 9. 大屏导航卡（应用首次启动后自动补入默认卡，期望 3 行且全部启用；管理员后续增删改属正常）==='
SELECT count(*) AS "卡片数",
       count(*) FILTER (WHERE is_enabled) AS "启用数",
       count(*) FILTER (WHERE btrim(title) = '') AS "空标题行数"
FROM screen_hub_cards;

\echo '=== 10. 采集保护约束（期望样本索引唯一，两个点位外键均为 RESTRICT）==='
SELECT indexname AS "对象", indexdef AS "定义"
FROM pg_indexes
WHERE schemaname = 'public' AND indexname = 'ix_collection_data_records_point_metric_collected_at'
UNION ALL
SELECT conname, pg_get_constraintdef(oid)
FROM pg_constraint
WHERE conname IN ('collection_data_records_collection_point_id_fkey',
                  'fk_managed_data_definitions_collection_points');

\echo '=== 11. 采集进度与时间列（期望三列全部存在）==='
SELECT table_name AS "表名", column_name AS "列名"
FROM information_schema.columns
WHERE table_schema = 'public' AND (table_name, column_name) IN (
    ('managed_data_definitions', 'historian_read_through'),
    ('collection_points', 'last_successful_communication_at'),
    ('collection_data_records', 'inserted_at'))
ORDER BY table_name, column_name;
