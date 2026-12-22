using System.Text.Json;
using DAP.Core.Domain.Entities;
using DAP.Core.Shared.Catalog;
using DAP.Core.Shared.Contracts;
using DAP.Infrastructure.DataAccess.Persistence;
using DAP.Presentation.BlazorWeb.Security.Auditing;
using DAP.Presentation.BlazorWeb.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace DAP.Presentation.BlazorWeb.Security.Directory;

/// <summary>
/// 目录同步。
///
/// 两条铁律在这里落地：
/// <list type="number">
/// <item>**幂等 upsert、只改可同步字段**：姓名、邮箱、部门、启停。角色一行都不碰——
/// 每次同步都覆盖角色，等于把管理员手工配的权限每小时冲一次。</item>
/// <item>**账号保留优先于删除**：目录里消失的账号只置 <c>is_enabled = false</c>，不物理删除，
/// 否则历史审计里的账号名会变成悬空引用。</item>
/// </list>
///
/// 另有一条防护：**目录返回 0 个账号时整轮作废**。目录挂了、BindDn 权限被回收、
/// 同步过滤器写错，表现都是「返回 0 个」，如果照常执行，下一步就是把全平台账号停用。
/// </summary>
public sealed class DirectorySyncService(
    DataAcquisitionPlatformDbContext db,
    ILdapDirectory directory,
    IOptions<PlatformAuthOptions> options,
    TimeProvider timeProvider,
    AuditLogWriter auditWriter,
    PlatformAdvisoryLock advisoryLock,
    UserSessionValidator sessionValidator,
    ILogger<DirectorySyncService> logger)
{
    /// <summary>
    /// 审计动作编码。
    /// </summary>
    public const string SyncActionCode = "directory.sync";

    /// <summary>
    /// 待处理项处理完成的审计动作编码。
    /// </summary>
    public const string ResolveIssueActionCode = "directory.issue.resolve";

    /// <summary>
    /// LDAP 身份提供方标识。
    /// </summary>
    public const string LdapProvider = "ldap";

    private readonly PlatformAuthOptions _options = options.Value;

    /// <summary>
    /// 执行一次全量同步。
    /// </summary>
    /// <param name="actor">触发者；定时任务触发时为 null。</param>
    /// <param name="trigger">触发来源，写入审计：schedule 或 manual。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>同步结果。</returns>
    public async Task<DirectorySyncRunDto> RunAsync(
        CurrentUser? actor,
        string trigger,
        CancellationToken cancellationToken = default)
    {
        LdapOptions ldap = _options.Ldap;
        DateTimeOffset startedAt = timeProvider.GetUtcNow();

        if (!ldap.Enabled)
        {
            return new DirectorySyncRunDto(false, "目录认证未启用，未执行同步。", 0, 0, 0, 0, 0);
        }

        // 跨实例互斥：定时任务与手工触发都可能同时发生（两台实例同一分钟各跑一次，
        // 或两名管理员同时点「立即同步」）。不互斥的后果是唯一索引冲突、审计记录翻倍。
        // 锁必须覆盖整个同步过程，因此只能留在编排方法里，不能下沉到阶段方法。
        await using IAsyncDisposable? lockHandle =
            await advisoryLock.TryAcquireAsync("directory-sync", cancellationToken);

        if (lockHandle is null)
        {
            logger.LogInformation("目录同步跳过：另一实例（或另一请求）正在同步中（触发方式 {Trigger}）。", trigger);

            return new DirectorySyncRunDto(
                false,
                "已有同步任务正在执行，请稍后刷新查看结果。",
                0,
                0,
                0,
                0,
                0);
        }

        (DirectorySyncRunDto? abort, IReadOnlyList<LdapDirectoryUser> records) =
            await TryFetchDirectoryUsersAsync(actor, trigger, cancellationToken);

        if (abort is not null)
        {
            return abort;
        }

        SyncLoadContext context = await PrepareSyncContextAsync(cancellationToken);
        SyncCounters counters = new();
        HashSet<string> seenExternalIds = new(StringComparer.Ordinal);

        foreach (LdapDirectoryUser record in records)
        {
            seenExternalIds.Add(record.ExternalId);
            Guid? mappedDepartmentId = ResolveDepartment(record, context);

            if (context.UserByExternalId.TryGetValue(record.ExternalId, out AppUser? user))
            {
                SynchronizeKnownUser(user, record, mappedDepartmentId, context.Now, counters);
            }
            else
            {
                TryCreateDirectoryUser(record, mappedDepartmentId, context, counters);
            }
        }

        counters.Disabled += DisableMissingUsers(context.Users, seenExternalIds, context.Now);

        int issueCount = await PersistIssuesAsync(context.Issues, context.Now, cancellationToken);

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception)
        {
            // 与登录建号并发撞上唯一索引：整批回滚，下一轮重来即可。
            // 不在这里逐条重试——同步是幂等的，整轮重跑比半途修补更容易推理。
            logger.LogError(exception, "目录同步写库失败（可能与登录建号并发），本轮未生效，将在下一周期重试。");

            await auditWriter.RecordAsync(
                actor,
                SyncActionCode,
                "directory",
                null,
                "LDAP 目录",
                false,
                new { trigger, stage = "write", summary = "写库冲突，本轮未生效。" },
                cancellationToken);

            return new DirectorySyncRunDto(
                false,
                "同步过程中出现并发写入冲突，本轮未生效，请稍后重试。",
                counters.Created,
                counters.Updated,
                counters.Disabled,
                counters.Unchanged,
                issueCount,
                counters.KeptManualDisable);
        }

        return await CompleteAsync(actor, trigger, startedAt, counters, issueCount, cancellationToken);
    }

    /// <summary>
    /// 读取目录账号；读取失败或目录返回空时返回应中止本轮的结果（<c>Abort</c> 非空）。
    ///
    /// 「目录返回 0 个账号」在这里整轮作废：目录挂了、BindDn 权限被回收、同步过滤器写错，
    /// 表现都是「返回 0 个」，照常执行的下一步就是把全平台账号停用。
    /// </summary>
    private async Task<(DirectorySyncRunDto? Abort, IReadOnlyList<LdapDirectoryUser> Records)>
        TryFetchDirectoryUsersAsync(
            CurrentUser? actor,
            string trigger,
            CancellationToken cancellationToken)
    {
        IReadOnlyList<LdapDirectoryUser> records;

        try
        {
            records = await directory.ListUsersAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "目录同步失败：读取目录账号时出错（触发方式 {Trigger}）。", trigger);

            const string message = "无法连接目录服务，本次同步已取消，账号保持原状。";

            await auditWriter.RecordAsync(
                actor,
                SyncActionCode,
                "directory",
                null,
                "LDAP 目录",
                false,
                new { trigger, stage = "fetch", summary = message },
                cancellationToken);

            return (new DirectorySyncRunDto(false, message, 0, 0, 0, 0, 0), []);
        }

        if (records.Count == 0)
        {
            const string message = "目录未返回任何账号，已跳过停用阶段，账号保持原状。";

            logger.LogWarning("目录同步中止：{Message}（触发方式 {Trigger}）", message, trigger);

            await auditWriter.RecordAsync(
                actor,
                SyncActionCode,
                "directory",
                null,
                "LDAP 目录",
                false,
                new { trigger, stage = "fetch", summary = message },
                cancellationToken);

            return (new DirectorySyncRunDto(false, message, 0, 0, 0, 0, 0), []);
        }

        return (null, records);
    }

    /// <summary>
    /// 装载本轮同步所需的全量数据：平台用户与索引、部门编码映射、默认角色。
    /// </summary>
    private async Task<SyncLoadContext> PrepareSyncContextAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();

        List<AppUser> users = await db.AppUsers
            .Include(user => user.ExternalIdentities)
            .Include(user => user.UserRoles)
            .ThenInclude(link => link.Role)
            .AsSplitQuery()
            .ToListAsync(cancellationToken);

        Dictionary<string, AppUser> userByExternalId = BuildIdentityIndex(users);
        Dictionary<string, AppUser> userByUserName = users
            .GroupBy(user => user.UserName, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);

        Dictionary<string, Guid> departmentByCode = await LoadDepartmentIndexAsync(cancellationToken);

        Role? defaultRole = await db.Roles
            .FirstOrDefaultAsync(role => role.Code == _options.Ldap.DefaultRoleCode, cancellationToken);

        if (defaultRole is null)
        {
            logger.LogWarning(
                "目录同步：默认角色 {RoleCode} 不存在，新建的账号将没有任何角色。",
                _options.Ldap.DefaultRoleCode);
        }

        return new SyncLoadContext(
            users, userByExternalId, userByUserName, departmentByCode, defaultRole, now, new IssueCollector());
    }

    /// <summary>
    /// 解析目录账号的部门映射；目录部门编码在平台无对应部门时记待处理项。
    ///
    /// 不自动建部门：目录里的脏数据会让组织树膨胀，且新部门没有任何域授权，
    /// 建出来只是把「账号看不到数据」从显式问题变成隐式问题。
    /// </summary>
    private Guid? ResolveDepartment(LdapDirectoryUser record, SyncLoadContext context)
    {
        if (string.IsNullOrWhiteSpace(record.DepartmentExternalCode))
        {
            return null;
        }

        if (context.DepartmentByCode.TryGetValue(record.DepartmentExternalCode, out Guid departmentId))
        {
            return departmentId;
        }

        context.Issues.Add(DirectorySyncIssue.DepartmentUnmatched, record.DepartmentExternalCode, record.UserName);
        return null;
    }

    /// <summary>
    /// 同步一个已绑定目录的既有账号：按 <see cref="DirectorySyncPlanner"/> 的决策写回可同步字段，
    /// 或因无变化跳过。手工停用保持原状只计数与记日志。
    /// </summary>
    private void SynchronizeKnownUser(
        AppUser user,
        LdapDirectoryUser record,
        Guid? mappedDepartmentId,
        DateTimeOffset now,
        SyncCounters counters)
    {
        ExternalIdentity? identity = user.ExternalIdentities
            .FirstOrDefault(item => item.Provider == LdapProvider
                                    && string.Equals(item.ExternalId, record.ExternalId,
                                        StringComparison.Ordinal));

        DirectorySyncDecision decision =
            DirectorySyncPlanner.Decide(record, Snapshot(user), mappedDepartmentId);

        if (!decision.RequiresWrite)
        {
            counters.Unchanged++;

            if (decision.KeptManualDisable)
            {
                counters.KeptManualDisable++;

                logger.LogInformation(
                    "目录同步：账号 {UserName} 由管理员手工停用，目录中仍存在，保持停用（需人工恢复）。",
                    user.UserName);
            }

            if (identity is not null)
            {
                identity.LastSyncedAt = now;
            }

            return;
        }

        user.DisplayName = decision.DisplayName;
        user.Email = decision.Email;
        user.DepartmentId = decision.DepartmentId;
        user.IsEnabled = decision.IsEnabled;
        // 停用来源随状态改写：同步停用标记为 directory，重新启用则清空。
        // 不清空的话，下次目录再禁用此人时会被误判成手工停用而不再自动停用。
        user.DisabledSource = decision.IsEnabled ? null : UserDisableSources.Directory;
        user.UpdatedAt = now;

        if (identity is not null)
        {
            identity.EmployeeNo = record.EmployeeNo ?? identity.EmployeeNo;
            identity.LastSyncedAt = now;
            identity.UpdatedAt = now;
        }

        if (decision.Action == DirectorySyncAction.Disable)
        {
            // 目录停用同样要立刻踢掉会话：否则「人在目录里被停用了」这件事
            // 要等最长 12 小时才反映到他那台已经登录的电脑上。
            sessionValidator.RenewSecurityStamp(user);
            counters.Disabled++;
            logger.LogInformation("目录同步：账号 {UserName} 在目录中已停用，平台账号同步停用。", user.UserName);
        }
        else
        {
            counters.Updated++;
        }
    }

    /// <summary>
    /// 为目录里出现、平台还没有的账号建号并绑定目录身份；同名冲突时记待处理项并跳过。
    /// </summary>
    private void TryCreateDirectoryUser(
        LdapDirectoryUser record,
        Guid? mappedDepartmentId,
        SyncLoadContext context,
        SyncCounters counters)
    {
        string derivedUserName = DirectoryUserFactory.DeriveUserName(record);

        if (context.UserByUserName.TryGetValue(derivedUserName, out AppUser? occupied)
            && !HasIdentity(occupied, LdapProvider, record.ExternalId))
        {
            // 同名但没绑定目录的本地账号：不能直接并号，否则域账号可能挂到本地管理员身上。
            context.Issues.Add(DirectorySyncIssue.UserNameConflict, derivedUserName, record.UserName);
            return;
        }

        AppUser createdUser = DirectoryUserFactory.CreateUser(record, mappedDepartmentId, context.Now);
        db.AppUsers.Add(createdUser);

        ExternalIdentity createdIdentity =
            DirectoryUserFactory.CreateIdentity(createdUser.Id, record, LdapProvider, context.Now);
        db.ExternalIdentities.Add(createdIdentity);

        if (context.DefaultRole is { IsEnabled: true })
        {
            db.UserRoles.Add(new UserRole { UserId = createdUser.Id, RoleId = context.DefaultRole.Id });
        }

        context.UserByExternalId[record.ExternalId] = createdUser;
        context.UserByUserName[createdUser.UserName] = createdUser;
        counters.Created++;
    }

    /// <summary>
    /// 停用「目录中已消失」的平台账号：只停用不删除，历史审计里的账号名不能变悬空引用。
    /// 超管例外：唯一超管被目录移除时保持启用并告警，交人工确认。
    /// </summary>
    private int DisableMissingUsers(List<AppUser> users, HashSet<string> seenExternalIds, DateTimeOffset now)
    {
        int disabled = 0;

        foreach (AppUser user in users)
        {
            if (user.IsEnabled is false)
            {
                continue;
            }

            List<ExternalIdentity> identities = user.ExternalIdentities
                .Where(item => item.Provider == LdapProvider)
                .ToList();

            if (identities.Count == 0 || identities.Any(item => seenExternalIds.Contains(item.ExternalId)))
            {
                continue;
            }

            if (IsSuperAdmin(user))
            {
                logger.LogWarning(
                    "目录同步：超级管理员 {UserName} 已不在目录中，出于唯一性约束保持启用，请人工确认。",
                    user.UserName);
                continue;
            }

            user.IsEnabled = false;
            user.DisabledSource = UserDisableSources.Directory;
            sessionValidator.RenewSecurityStamp(user);
            user.UpdatedAt = now;
            disabled++;

            foreach (ExternalIdentity identity in identities)
            {
                identity.LastSyncedAt = now;
                identity.UpdatedAt = now;
            }

            logger.LogInformation("目录同步：账号 {UserName} 已不在目录中，平台账号标记停用（不删除）。", user.UserName);
        }

        return disabled;
    }

    /// <summary>
    /// 收尾：拼摘要文案、记成功审计并返回同步结果。
    /// </summary>
    private async Task<DirectorySyncRunDto> CompleteAsync(
        CurrentUser? actor,
        string trigger,
        DateTimeOffset startedAt,
        SyncCounters counters,
        int issueCount,
        CancellationToken cancellationToken)
    {
        TimeSpan elapsed = timeProvider.GetUtcNow() - startedAt;

        string summary = counters.KeptManualDisable > 0
            ? $"同步完成：新建 {counters.Created}，更新 {counters.Updated}，停用 {counters.Disabled}，无变化 {counters.Unchanged}，"
              + $"手工停用保持 {counters.KeptManualDisable}，待处理 {issueCount}。"
            : $"同步完成：新建 {counters.Created}，更新 {counters.Updated}，停用 {counters.Disabled}，无变化 {counters.Unchanged}，待处理 {issueCount}。";

        logger.LogInformation(
            "目录同步完成（触发方式 {Trigger}）：新建 {Created}，更新 {Updated}，停用 {Disabled}，无变化 {Unchanged}，手工停用保持 {KeptManual}，待处理 {Issues}，耗时 {Elapsed}。",
            trigger,
            counters.Created,
            counters.Updated,
            counters.Disabled,
            counters.Unchanged,
            counters.KeptManualDisable,
            issueCount,
            elapsed);

        await auditWriter.RecordAsync(
            actor,
            SyncActionCode,
            "directory",
            null,
            "LDAP 目录",
            true,
            new
            {
                trigger,
                summary,
                created = counters.Created,
                updated = counters.Updated,
                disabled = counters.Disabled,
                unchanged = counters.Unchanged,
                keptManualDisable = counters.KeptManualDisable,
                issues = issueCount
            },
            cancellationToken);

        return new DirectorySyncRunDto(
            true, summary, counters.Created, counters.Updated, counters.Disabled, counters.Unchanged, issueCount,
            counters.KeptManualDisable);
    }

    /// <summary>
    /// 一轮同步装载的数据快照与索引。
    /// </summary>
    /// <param name="Users">全量平台用户（含目录身份与角色导航）。</param>
    /// <param name="UserByExternalId">目录外部标识到用户的索引。</param>
    /// <param name="UserByUserName">用户名到用户的索引。</param>
    /// <param name="DepartmentByCode">目录部门外部编码到平台部门的索引。</param>
    /// <param name="DefaultRole">目录账号建号时的默认角色；缺失时为 null。</param>
    /// <param name="Now">本轮同步统一时间戳。</param>
    /// <param name="Issues">本轮待处理项收集器。</param>
    private sealed record SyncLoadContext(
        List<AppUser> Users,
        Dictionary<string, AppUser> UserByExternalId,
        Dictionary<string, AppUser> UserByUserName,
        Dictionary<string, Guid> DepartmentByCode,
        Role? DefaultRole,
        DateTimeOffset Now,
        IssueCollector Issues);

    /// <summary>
    /// 一轮同步的各动作计数。
    /// </summary>
    private sealed class SyncCounters
    {
        public int Created;
        public int Updated;
        public int Disabled;
        public int Unchanged;
        public int KeptManualDisable;
    }

    /// <summary>
    /// 查询同步状态与未处理的待处理项。
    /// </summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>同步状态。</returns>
    public async Task<DirectorySyncStatusDto> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        AuditLog? last = await db.AuditLogs
            .AsNoTracking()
            .Where(log => log.ActionCode == SyncActionCode)
            .OrderByDescending(log => log.OccurredAt)
            .FirstOrDefaultAsync(cancellationToken);

        List<DirectorySyncIssue> issues = await db.DirectorySyncIssues
            .AsNoTracking()
            .Where(issue => issue.Provider == LdapProvider && issue.ResolvedAt == null)
            .OrderByDescending(issue => issue.LastSeenAt)
            .ToListAsync(cancellationToken);

        return new DirectorySyncStatusDto(
            _options.Ldap.Enabled,
            last?.OccurredAt,
            last?.Result,
            ReadSummary(last?.Detail),
            issues.Select(ToDto).ToList());
    }

    /// <summary>
    /// 把一条待处理项标记为已处理。不删除记录：处理痕迹本身是运维证据。
    /// </summary>
    /// <param name="issueId">待处理项标识。</param>
    /// <param name="actor">操作者。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>操作结果。</returns>
    public async Task<AuthOperationResultDto> ResolveIssueAsync(
        Guid issueId,
        CurrentUser? actor,
        CancellationToken cancellationToken = default)
    {
        DirectorySyncIssue? issue = await db.DirectorySyncIssues
            .FirstOrDefaultAsync(item => item.Id == issueId, cancellationToken);

        if (issue is null)
        {
            return new AuthOperationResultDto(false, "待处理项不存在或已处理。");
        }

        if (issue.ResolvedAt is not null)
        {
            return new AuthOperationResultDto(true, null);
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        issue.ResolvedAt = now;
        issue.ResolvedBy = actor?.UserId;
        await db.SaveChangesAsync(cancellationToken);

        await auditWriter.RecordAsync(
            actor,
            ResolveIssueActionCode,
            "directory-issue",
            issue.Id.ToString(),
            issue.ExternalCode,
            true,
            new { issueType = issue.IssueType, externalCode = issue.ExternalCode },
            cancellationToken);

        return new AuthOperationResultDto(true, null);
    }

    private static DirectorySyncIssueDto ToDto(DirectorySyncIssue issue)
    {
        return new DirectorySyncIssueDto(
            issue.Id,
            issue.IssueType,
            issue.ExternalCode,
            issue.SampleUserName,
            issue.Occurrences,
            issue.FirstSeenAt,
            issue.LastSeenAt);
    }

    private static string? ReadSummary(string? detail)
    {
        if (string.IsNullOrWhiteSpace(detail))
        {
            return null;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(detail);

            return document.RootElement.TryGetProperty("summary", out JsonElement value)
                ? value.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static DirectoryAccountSnapshot Snapshot(AppUser user)
    {
        return new DirectoryAccountSnapshot(
            user.Id,
            user.UserName,
            user.DisplayName,
            user.Email,
            user.DepartmentId,
            user.IsEnabled,
            IsSuperAdmin(user),
            user.DisabledSource);
    }

    private static bool IsSuperAdmin(AppUser user)
    {
        return user.UserRoles.Any(link =>
            string.Equals(link.Role?.Code, AuthorizationCatalog.SuperAdminRole, StringComparison.Ordinal));
    }

    private static bool HasIdentity(AppUser user, string provider, string externalId)
    {
        return user.ExternalIdentities.Any(item =>
            string.Equals(item.Provider, provider, StringComparison.Ordinal)
            && string.Equals(item.ExternalId, externalId, StringComparison.Ordinal));
    }

    private static Dictionary<string, AppUser> BuildIdentityIndex(IEnumerable<AppUser> users)
    {
        Dictionary<string, AppUser> index = new(StringComparer.Ordinal);

        foreach (AppUser user in users)
        foreach (ExternalIdentity identity in user.ExternalIdentities)
        {
            if (string.Equals(identity.Provider, LdapProvider, StringComparison.Ordinal))
            {
                index[identity.ExternalId] = user;
            }
        }

        return index;
    }

    private async Task<Dictionary<string, Guid>> LoadDepartmentIndexAsync(CancellationToken cancellationToken)
    {
        List<Department> departments = await db.Departments.AsNoTracking().ToListAsync(cancellationToken);
        Dictionary<string, Guid> index = new(StringComparer.OrdinalIgnoreCase);

        foreach (Department department in departments)
        {
            if (!string.IsNullOrWhiteSpace(department.ExternalCode))
            {
                index[department.ExternalCode.Trim()] = department.Id;
            }
        }

        return index;
    }

    private async Task<int> PersistIssuesAsync(IssueCollector collector, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (collector.Items.Count == 0)
        {
            return 0;
        }

        List<DirectorySyncIssue> pending = await db.DirectorySyncIssues
            .Where(issue => issue.Provider == LdapProvider && issue.ResolvedAt == null)
            .ToListAsync(cancellationToken);

        foreach (CollectedIssue item in collector.Items.Values)
        {
            DirectorySyncIssue? existing = pending.FirstOrDefault(issue =>
                string.Equals(issue.IssueType, item.IssueType, StringComparison.Ordinal)
                && string.Equals(issue.ExternalCode, item.ExternalCode, StringComparison.OrdinalIgnoreCase));

            if (existing is null)
            {
                db.DirectorySyncIssues.Add(new DirectorySyncIssue
                {
                    Id = Guid.NewGuid(),
                    Provider = LdapProvider,
                    IssueType = item.IssueType,
                    ExternalCode = item.ExternalCode,
                    SampleUserName = item.SampleUserName,
                    Occurrences = 1,
                    FirstSeenAt = now,
                    LastSeenAt = now
                });

                continue;
            }

            existing.Occurrences++;
            existing.LastSeenAt = now;
            existing.SampleUserName = item.SampleUserName ?? existing.SampleUserName;
        }

        return collector.Items.Count;
    }

    /// <summary>
    /// 收集本轮命中的待处理项，按「类型 + 外部标识」去重。
    /// </summary>
    private sealed class IssueCollector
    {
        public Dictionary<string, CollectedIssue> Items { get; } = new(StringComparer.OrdinalIgnoreCase);

        public void Add(string issueType, string externalCode, string? sampleUserName)
        {
            string key = $"{issueType}|{externalCode}";

            if (Items.TryGetValue(key, out CollectedIssue? existing))
            {
                Items[key] = existing with { SampleUserName = sampleUserName ?? existing.SampleUserName };
                return;
            }

            Items[key] = new CollectedIssue(issueType, externalCode, sampleUserName);
        }
    }

    private sealed record CollectedIssue(string IssueType, string ExternalCode, string? SampleUserName);
}
