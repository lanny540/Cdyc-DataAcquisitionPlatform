using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DAP.Infrastructure.DataAccess.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "audit_logs",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    user_name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    department_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    action_code = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    target_type = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    target_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    target_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    result = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    detail = table.Column<string>(type: "jsonb", nullable: true),
                    ip = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    user_agent = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_audit_logs", x => x.id);
                    table.CheckConstraint("ck_audit_logs_action_code_not_blank", "btrim(action_code) <> ''");
                    table.CheckConstraint("ck_audit_logs_result", "result IN ('success', 'failed')");
                });

            migrationBuilder.CreateTable(
                name: "business_domains",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    icon = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    sort_order = table.Column<int>(type: "integer", nullable: false),
                    is_system = table.Column<bool>(type: "boolean", nullable: false),
                    is_enabled = table.Column<bool>(type: "boolean", nullable: false),
                    visible_when_empty = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_business_domains", x => x.id);
                    table.CheckConstraint("ck_business_domains_code_not_blank", "btrim(code) <> ''");
                    table.CheckConstraint("ck_business_domains_name_not_blank", "btrim(name) <> ''");
                });

            migrationBuilder.CreateTable(
                name: "collection_alert_events",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    subject_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    subject_code = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    title = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    raised_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    acknowledged_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    acknowledged_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    closed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    close_reason = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    last_attempt_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    raised_notified_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    recovery_notified_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_collection_alert_events", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "departments",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    external_code = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    is_enabled = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_departments", x => x.id);
                    table.CheckConstraint("ck_departments_code_not_blank", "btrim(code) <> ''");
                    table.CheckConstraint("ck_departments_name_not_blank", "btrim(name) <> ''");
                });

            migrationBuilder.CreateTable(
                name: "directory_sync_issues",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    provider = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    issue_type = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    external_code = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    sample_user_name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    occurrences = table.Column<int>(type: "integer", nullable: false),
                    first_seen_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    last_seen_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    resolved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    resolved_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_directory_sync_issues", x => x.id);
                    table.CheckConstraint("ck_directory_sync_issues_external_code_not_blank", "btrim(external_code) <> ''");
                    table.CheckConstraint("ck_directory_sync_issues_occurrences", "occurrences >= 1");
                });

            migrationBuilder.CreateTable(
                name: "energy_media",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    name = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    unit = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    is_primary_energy = table.Column<bool>(type: "boolean", nullable: false),
                    coal_factor = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: true),
                    sort_order = table.Column<int>(type: "integer", nullable: false),
                    is_enabled = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_energy_media", x => x.id);
                    table.CheckConstraint("ck_energy_media_coal_factor", "coal_factor is null or coal_factor >= 0");
                    table.CheckConstraint("ck_energy_media_code_not_blank", "btrim(code) <> ''");
                    table.CheckConstraint("ck_energy_media_name_not_blank", "btrim(name) <> ''");
                    table.CheckConstraint("ck_energy_media_unit_not_blank", "btrim(unit) <> ''");
                });

            migrationBuilder.CreateTable(
                name: "energy_systems",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    name = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    sort_order = table.Column<int>(type: "integer", nullable: false),
                    is_system = table.Column<bool>(type: "boolean", nullable: false),
                    is_enabled = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_energy_systems", x => x.id);
                    table.CheckConstraint("ck_energy_systems_code_not_blank", "btrim(code) <> ''");
                    table.CheckConstraint("ck_energy_systems_name_not_blank", "btrim(name) <> ''");
                });

            migrationBuilder.CreateTable(
                name: "energy_usage_types",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    name = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    sort_order = table.Column<int>(type: "integer", nullable: false),
                    is_system = table.Column<bool>(type: "boolean", nullable: false),
                    is_enabled = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_energy_usage_types", x => x.id);
                    table.CheckConstraint("ck_energy_usage_types_code_not_blank", "btrim(code) <> ''");
                    table.CheckConstraint("ck_energy_usage_types_name_not_blank", "btrim(name) <> ''");
                });

            migrationBuilder.CreateTable(
                name: "permissions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    group_name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    sort_order = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_permissions", x => x.id);
                    table.CheckConstraint("ck_permissions_code_not_blank", "btrim(code) <> ''");
                    table.CheckConstraint("ck_permissions_code_prefix", "code LIKE 'action.%'");
                });

            migrationBuilder.CreateTable(
                name: "roles",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    page_level = table.Column<int>(type: "integer", nullable: false),
                    is_builtin = table.Column<bool>(type: "boolean", nullable: false),
                    is_enabled = table.Column<bool>(type: "boolean", nullable: false),
                    sort_order = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_roles", x => x.id);
                    table.CheckConstraint("ck_roles_code_not_blank", "btrim(code) <> ''");
                    table.CheckConstraint("ck_roles_name_not_blank", "btrim(name) <> ''");
                    table.CheckConstraint("ck_roles_page_level", "page_level >= 1");
                });

            migrationBuilder.CreateTable(
                name: "screen_hub_cards",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    title = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    description = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    route = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    icon_key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    accent = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    sort_order = table.Column<int>(type: "integer", nullable: false),
                    is_enabled = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_screen_hub_cards", x => x.id);
                    table.CheckConstraint("ck_screen_hub_cards_route_not_blank", "btrim(route) <> ''");
                    table.CheckConstraint("ck_screen_hub_cards_title_not_blank", "btrim(title) <> ''");
                });

            migrationBuilder.CreateTable(
                name: "server_connections",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    display_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    acquisition_type = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    address = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    description = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false, defaultValue: ""),
                    configuration_json = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'{}'::jsonb"),
                    is_enabled = table.Column<bool>(type: "boolean", nullable: false),
                    last_probe_status = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false, defaultValue: "未测试"),
                    last_probe_message = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    last_probed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_server_connections", x => x.id);
                    table.CheckConstraint("ck_server_connections_acquisition_type_not_blank", "btrim(acquisition_type) <> ''");
                    table.CheckConstraint("ck_server_connections_address_not_blank", "btrim(address) <> ''");
                    table.CheckConstraint("ck_server_connections_code_not_blank", "btrim(code) <> ''");
                    table.CheckConstraint("ck_server_connections_code_upper", "code = upper(code)");
                    table.CheckConstraint("ck_server_connections_display_name_not_blank", "btrim(display_name) <> ''");
                });

            migrationBuilder.CreateTable(
                name: "collection_points",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    last_successful_communication_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    protocol = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    endpoint = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    is_enabled = table.Column<bool>(type: "boolean", nullable: false),
                    communication_status = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    source = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    last_error = table.Column<string>(type: "text", nullable: true),
                    owner_domain_id = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_collection_points", x => x.id);
                    table.CheckConstraint("ck_collection_points_code_not_blank", "btrim(code) <> ''");
                    table.CheckConstraint("ck_collection_points_code_upper", "code = upper(code)");
                    table.CheckConstraint("ck_collection_points_communication_status", "communication_status IN ('在线', '离线', '停用', '未知')");
                    table.CheckConstraint("ck_collection_points_endpoint_not_blank", "btrim(endpoint) <> ''");
                    table.CheckConstraint("ck_collection_points_name_not_blank", "btrim(name) <> ''");
                    table.CheckConstraint("ck_collection_points_protocol_not_blank", "btrim(protocol) <> ''");
                    table.CheckConstraint("ck_collection_points_source", "source IN ('Server', 'Local')");
                    table.ForeignKey(
                        name: "fk_collection_points_business_domains",
                        column: x => x.owner_domain_id,
                        principalTable: "business_domains",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "domain_pages",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    page_key = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    domain_id = table.Column<Guid>(type: "uuid", nullable: false),
                    route = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    title = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    group_title = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    icon = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    accent = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    access_level = table.Column<int>(type: "integer", nullable: false),
                    sort_order = table.Column<int>(type: "integer", nullable: false),
                    is_enabled = table.Column<bool>(type: "boolean", nullable: false),
                    source = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    is_orphaned = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_domain_pages", x => x.id);
                    table.CheckConstraint("ck_domain_pages_access_level", "access_level IN (1, 2)");
                    table.CheckConstraint("ck_domain_pages_page_key_not_blank", "btrim(page_key) <> ''");
                    table.CheckConstraint("ck_domain_pages_route_not_blank", "btrim(route) <> ''");
                    table.CheckConstraint("ck_domain_pages_source", "source IN ('code', 'override')");
                    table.CheckConstraint("ck_domain_pages_title_not_blank", "btrim(title) <> ''");
                    table.ForeignKey(
                        name: "fk_domain_pages_business_domains",
                        column: x => x.domain_id,
                        principalTable: "business_domains",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "app_users",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    display_name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    department_id = table.Column<Guid>(type: "uuid", nullable: true),
                    email = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    is_enabled = table.Column<bool>(type: "boolean", nullable: false),
                    must_change_password = table.Column<bool>(type: "boolean", nullable: false),
                    password_hash = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    disabled_source = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    security_stamp = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    access_failed_count = table.Column<int>(type: "integer", nullable: false),
                    lockout_end_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_login_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_app_users", x => x.id);
                    table.CheckConstraint("ck_app_users_access_failed_count", "access_failed_count >= 0");
                    table.CheckConstraint("ck_app_users_disabled_source", "disabled_source is null or disabled_source in ('manual', 'directory')");
                    table.CheckConstraint("ck_app_users_display_name_not_blank", "btrim(display_name) <> ''");
                    table.CheckConstraint("ck_app_users_user_name_lower", "user_name = lower(user_name)");
                    table.CheckConstraint("ck_app_users_user_name_not_blank", "btrim(user_name) <> ''");
                    table.ForeignKey(
                        name: "fk_app_users_departments",
                        column: x => x.department_id,
                        principalTable: "departments",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "department_domain_grants",
                columns: table => new
                {
                    department_id = table.Column<Guid>(type: "uuid", nullable: false),
                    domain_id = table.Column<Guid>(type: "uuid", nullable: false),
                    granted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    granted_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_department_domain_grants", x => new { x.department_id, x.domain_id });
                    table.ForeignKey(
                        name: "fk_department_domain_grants_business_domains",
                        column: x => x.domain_id,
                        principalTable: "business_domains",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_department_domain_grants_departments",
                        column: x => x.department_id,
                        principalTable: "departments",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "energy_org_units",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    level = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    parent_id = table.Column<Guid>(type: "uuid", nullable: true),
                    department_id = table.Column<Guid>(type: "uuid", nullable: true),
                    sort_order = table.Column<int>(type: "integer", nullable: false),
                    is_enabled = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_energy_org_units", x => x.id);
                    table.CheckConstraint("ck_energy_org_units_code_not_blank", "btrim(code) <> ''");
                    table.CheckConstraint("ck_energy_org_units_level", "level in ('park', 'department', 'process')");
                    table.CheckConstraint("ck_energy_org_units_name_not_blank", "btrim(name) <> ''");
                    table.CheckConstraint("ck_energy_org_units_parent_by_level", "(level = 'park' and parent_id is null) or (level <> 'park' and parent_id is not null)");
                    table.ForeignKey(
                        name: "fk_energy_org_units_departments",
                        column: x => x.department_id,
                        principalTable: "departments",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_energy_org_units_parent",
                        column: x => x.parent_id,
                        principalTable: "energy_org_units",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "role_permissions",
                columns: table => new
                {
                    role_id = table.Column<Guid>(type: "uuid", nullable: false),
                    permission_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_role_permissions", x => new { x.role_id, x.permission_id });
                    table.ForeignKey(
                        name: "fk_role_permissions_permissions",
                        column: x => x.permission_id,
                        principalTable: "permissions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_role_permissions_roles",
                        column: x => x.role_id,
                        principalTable: "roles",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "collection_data_records",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    inserted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    collection_point_id = table.Column<Guid>(type: "uuid", nullable: false),
                    metric_name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    value = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    unit = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    collected_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_collection_data_records", x => x.id);
                    table.CheckConstraint("ck_collection_data_records_metric_name_not_blank", "btrim(metric_name) <> ''");
                    table.CheckConstraint("ck_collection_data_records_unit_not_blank", "btrim(unit) <> ''");
                    table.ForeignKey(
                        name: "collection_data_records_collection_point_id_fkey",
                        column: x => x.collection_point_id,
                        principalTable: "collection_points",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "collection_point_domain_shares",
                columns: table => new
                {
                    collection_point_id = table.Column<Guid>(type: "uuid", nullable: false),
                    domain_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_collection_point_domain_shares", x => new { x.collection_point_id, x.domain_id });
                    table.ForeignKey(
                        name: "FK_collection_point_domain_shares_collection_points_collection~",
                        column: x => x.collection_point_id,
                        principalTable: "collection_points",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_collection_point_domain_shares_business_domains",
                        column: x => x.domain_id,
                        principalTable: "business_domains",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "managed_data_definitions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    acquisition_type = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    connection_address = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    server_connection_id = table.Column<Guid>(type: "uuid", nullable: true),
                    collection_point_id = table.Column<Guid>(type: "uuid", nullable: true),
                    historian_read_through = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    identifier = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    department = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    process_code = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    data_category = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    unit = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false, defaultValue: ""),
                    description = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false, defaultValue: ""),
                    configuration_json = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'{}'::jsonb"),
                    business_tags_json = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'{}'::jsonb"),
                    collection_interval_seconds = table.Column<int>(type: "integer", nullable: false, defaultValue: 300),
                    is_enabled = table.Column<bool>(type: "boolean", nullable: false),
                    deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_managed_data_definitions", x => x.id);
                    table.CheckConstraint("ck_managed_data_definitions_acquisition_type_not_blank", "btrim(acquisition_type) <> ''");
                    table.CheckConstraint("ck_managed_data_definitions_code_not_blank", "btrim(code) <> ''");
                    table.CheckConstraint("ck_managed_data_definitions_code_upper", "code = upper(code)");
                    table.CheckConstraint("ck_managed_data_definitions_connection_address_not_blank", "btrim(connection_address) <> ''");
                    table.CheckConstraint("ck_managed_data_definitions_data_category_not_blank", "btrim(data_category) <> ''");
                    table.CheckConstraint("ck_managed_data_definitions_department_not_blank", "btrim(department) <> ''");
                    table.CheckConstraint("ck_managed_data_definitions_identifier_not_blank", "btrim(identifier) <> ''");
                    table.CheckConstraint("ck_managed_data_definitions_interval_seconds_positive", "collection_interval_seconds > 0");
                    table.CheckConstraint("ck_managed_data_definitions_name_not_blank", "btrim(name) <> ''");
                    table.CheckConstraint("ck_managed_data_definitions_process_code_not_blank", "btrim(process_code) <> ''");
                    table.ForeignKey(
                        name: "fk_managed_data_definitions_collection_points",
                        column: x => x.collection_point_id,
                        principalTable: "collection_points",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "managed_data_definitions_server_connection_id_fkey",
                        column: x => x.server_connection_id,
                        principalTable: "server_connections",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "external_identities",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    provider = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    external_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    employee_no = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    last_synced_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_external_identities", x => x.id);
                    table.ForeignKey(
                        name: "fk_external_identities_app_users",
                        column: x => x.user_id,
                        principalTable: "app_users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "user_roles",
                columns: table => new
                {
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    role_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_user_roles", x => new { x.user_id, x.role_id });
                    table.ForeignKey(
                        name: "fk_user_roles_app_users",
                        column: x => x.user_id,
                        principalTable: "app_users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_user_roles_roles",
                        column: x => x.role_id,
                        principalTable: "roles",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "energy_meters",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    medium_id = table.Column<Guid>(type: "uuid", nullable: false),
                    org_unit_id = table.Column<Guid>(type: "uuid", nullable: false),
                    usage_type_id = table.Column<Guid>(type: "uuid", nullable: false),
                    system_type_id = table.Column<Guid>(type: "uuid", nullable: false),
                    parent_meter_id = table.Column<Guid>(type: "uuid", nullable: true),
                    is_summary = table.Column<bool>(type: "boolean", nullable: false),
                    ratio = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    is_cumulative = table.Column<bool>(type: "boolean", nullable: false),
                    is_enabled = table.Column<bool>(type: "boolean", nullable: false),
                    remark = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_energy_meters", x => x.id);
                    table.CheckConstraint("ck_energy_meters_code_not_blank", "btrim(code) <> ''");
                    table.CheckConstraint("ck_energy_meters_name_not_blank", "btrim(name) <> ''");
                    table.CheckConstraint("ck_energy_meters_ratio_positive", "ratio > 0");
                    table.ForeignKey(
                        name: "fk_energy_meters_energy_media",
                        column: x => x.medium_id,
                        principalTable: "energy_media",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_energy_meters_energy_org_units",
                        column: x => x.org_unit_id,
                        principalTable: "energy_org_units",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_energy_meters_energy_systems",
                        column: x => x.system_type_id,
                        principalTable: "energy_systems",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_energy_meters_energy_usage_types",
                        column: x => x.usage_type_id,
                        principalTable: "energy_usage_types",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_energy_meters_parent",
                        column: x => x.parent_meter_id,
                        principalTable: "energy_meters",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "energy_readings",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    meter_id = table.Column<Guid>(type: "uuid", nullable: false),
                    read_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    value = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    source = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_energy_readings", x => x.id);
                    table.CheckConstraint("ck_energy_readings_source", "source in ('manual', 'collection', 'import')");
                    table.ForeignKey(
                        name: "fk_energy_readings_energy_meters",
                        column: x => x.meter_id,
                        principalTable: "energy_meters",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_app_users_department_id",
                table: "app_users",
                column: "department_id");

            migrationBuilder.CreateIndex(
                name: "ux_app_users_user_name",
                table: "app_users",
                column: "user_name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_audit_logs_occurred_at",
                table: "audit_logs",
                column: "occurred_at",
                descending: new bool[0]);

            migrationBuilder.CreateIndex(
                name: "ix_audit_logs_target",
                table: "audit_logs",
                columns: new[] { "target_type", "target_id" });

            migrationBuilder.CreateIndex(
                name: "ix_audit_logs_user_occurred_at",
                table: "audit_logs",
                columns: new[] { "user_id", "occurred_at" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "ix_business_domains_sort_order",
                table: "business_domains",
                column: "sort_order");

            migrationBuilder.CreateIndex(
                name: "ux_business_domains_code",
                table: "business_domains",
                column: "code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_collection_alert_events_raised_at",
                table: "collection_alert_events",
                column: "raised_at",
                descending: new bool[0]);

            migrationBuilder.CreateIndex(
                name: "ux_collection_alert_events_active",
                table: "collection_alert_events",
                columns: new[] { "subject_id", "kind" },
                unique: true,
                filter: "closed_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_collection_data_records_collected_at",
                table: "collection_data_records",
                column: "collected_at",
                descending: new bool[0]);

            migrationBuilder.CreateIndex(
                name: "ix_collection_data_records_collection_point_id",
                table: "collection_data_records",
                column: "collection_point_id");

            migrationBuilder.CreateIndex(
                name: "ix_collection_data_records_point_metric_collected_at",
                table: "collection_data_records",
                columns: new[] { "collection_point_id", "metric_name", "collected_at" },
                unique: true,
                descending: new[] { false, false, true });

            migrationBuilder.CreateIndex(
                name: "ix_collection_point_domain_shares_domain_id",
                table: "collection_point_domain_shares",
                column: "domain_id");

            migrationBuilder.CreateIndex(
                name: "ix_collection_points_owner_domain_id",
                table: "collection_points",
                column: "owner_domain_id");

            migrationBuilder.CreateIndex(
                name: "ix_collection_points_source_updated_at",
                table: "collection_points",
                columns: new[] { "source", "updated_at" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "ix_collection_points_status_updated_at",
                table: "collection_points",
                columns: new[] { "communication_status", "updated_at" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "ux_collection_points_code",
                table: "collection_points",
                column: "code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_department_domain_grants_domain_id",
                table: "department_domain_grants",
                column: "domain_id");

            migrationBuilder.CreateIndex(
                name: "ux_departments_code",
                table: "departments",
                column: "code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_departments_external_code",
                table: "departments",
                column: "external_code",
                unique: true,
                filter: "external_code IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_directory_sync_issues_last_seen_at",
                table: "directory_sync_issues",
                column: "last_seen_at");

            migrationBuilder.CreateIndex(
                name: "ux_directory_sync_issues_pending",
                table: "directory_sync_issues",
                columns: new[] { "provider", "issue_type", "external_code" },
                unique: true,
                filter: "resolved_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_domain_pages_domain_sort_order",
                table: "domain_pages",
                columns: new[] { "domain_id", "sort_order" });

            migrationBuilder.CreateIndex(
                name: "ix_domain_pages_route",
                table: "domain_pages",
                column: "route");

            migrationBuilder.CreateIndex(
                name: "ux_domain_pages_page_key",
                table: "domain_pages",
                column: "page_key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_energy_media_code",
                table: "energy_media",
                column: "code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_energy_meters_medium_id",
                table: "energy_meters",
                column: "medium_id");

            migrationBuilder.CreateIndex(
                name: "ix_energy_meters_org_unit_id",
                table: "energy_meters",
                column: "org_unit_id");

            migrationBuilder.CreateIndex(
                name: "ix_energy_meters_parent_meter_id",
                table: "energy_meters",
                column: "parent_meter_id");

            migrationBuilder.CreateIndex(
                name: "ix_energy_meters_system_type_id",
                table: "energy_meters",
                column: "system_type_id");

            migrationBuilder.CreateIndex(
                name: "ix_energy_meters_usage_type_id",
                table: "energy_meters",
                column: "usage_type_id");

            migrationBuilder.CreateIndex(
                name: "ux_energy_meters_code",
                table: "energy_meters",
                column: "code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_energy_org_units_department_id",
                table: "energy_org_units",
                column: "department_id");

            migrationBuilder.CreateIndex(
                name: "ix_energy_org_units_parent_id",
                table: "energy_org_units",
                column: "parent_id");

            migrationBuilder.CreateIndex(
                name: "ux_energy_org_units_code",
                table: "energy_org_units",
                column: "code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_energy_readings_meter_read_at",
                table: "energy_readings",
                columns: new[] { "meter_id", "read_at" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_energy_systems_code",
                table: "energy_systems",
                column: "code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_energy_usage_types_code",
                table: "energy_usage_types",
                column: "code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_external_identities_employee_no",
                table: "external_identities",
                column: "employee_no");

            migrationBuilder.CreateIndex(
                name: "IX_external_identities_user_id",
                table: "external_identities",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "ux_external_identities_provider_external_id",
                table: "external_identities",
                columns: new[] { "provider", "external_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_managed_data_definitions_department_process_code",
                table: "managed_data_definitions",
                columns: new[] { "department", "process_code" });

            migrationBuilder.CreateIndex(
                name: "ix_managed_data_definitions_server_connection_id",
                table: "managed_data_definitions",
                column: "server_connection_id");

            migrationBuilder.CreateIndex(
                name: "ix_managed_data_definitions_type_enabled_updated_at",
                table: "managed_data_definitions",
                columns: new[] { "acquisition_type", "is_enabled", "updated_at" });

            migrationBuilder.CreateIndex(
                name: "ux_managed_data_definitions_code",
                table: "managed_data_definitions",
                column: "code",
                unique: true,
                filter: "deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ux_managed_data_definitions_collection_point_id",
                table: "managed_data_definitions",
                column: "collection_point_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_permissions_code",
                table: "permissions",
                column: "code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_role_permissions_permission_id",
                table: "role_permissions",
                column: "permission_id");

            migrationBuilder.CreateIndex(
                name: "ux_roles_code",
                table: "roles",
                column: "code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_screen_hub_cards_sort_order",
                table: "screen_hub_cards",
                column: "sort_order");

            migrationBuilder.CreateIndex(
                name: "ix_server_connections_type_enabled_updated_at",
                table: "server_connections",
                columns: new[] { "acquisition_type", "is_enabled", "updated_at" },
                descending: new[] { false, false, true });

            migrationBuilder.CreateIndex(
                name: "ux_server_connections_code",
                table: "server_connections",
                column: "code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_server_connections_type_address",
                table: "server_connections",
                columns: new[] { "acquisition_type", "address" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_user_roles_role_id",
                table: "user_roles",
                column: "role_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "audit_logs");

            migrationBuilder.DropTable(
                name: "collection_alert_events");

            migrationBuilder.DropTable(
                name: "collection_data_records");

            migrationBuilder.DropTable(
                name: "collection_point_domain_shares");

            migrationBuilder.DropTable(
                name: "department_domain_grants");

            migrationBuilder.DropTable(
                name: "directory_sync_issues");

            migrationBuilder.DropTable(
                name: "domain_pages");

            migrationBuilder.DropTable(
                name: "energy_readings");

            migrationBuilder.DropTable(
                name: "external_identities");

            migrationBuilder.DropTable(
                name: "managed_data_definitions");

            migrationBuilder.DropTable(
                name: "role_permissions");

            migrationBuilder.DropTable(
                name: "screen_hub_cards");

            migrationBuilder.DropTable(
                name: "user_roles");

            migrationBuilder.DropTable(
                name: "energy_meters");

            migrationBuilder.DropTable(
                name: "collection_points");

            migrationBuilder.DropTable(
                name: "server_connections");

            migrationBuilder.DropTable(
                name: "permissions");

            migrationBuilder.DropTable(
                name: "app_users");

            migrationBuilder.DropTable(
                name: "roles");

            migrationBuilder.DropTable(
                name: "energy_media");

            migrationBuilder.DropTable(
                name: "energy_org_units");

            migrationBuilder.DropTable(
                name: "energy_systems");

            migrationBuilder.DropTable(
                name: "energy_usage_types");

            migrationBuilder.DropTable(
                name: "business_domains");

            migrationBuilder.DropTable(
                name: "departments");
        }
    }
}
