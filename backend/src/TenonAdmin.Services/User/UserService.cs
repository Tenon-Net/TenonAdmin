using System.Security.Cryptography;
using SqlSugar;
using TenonAdmin.Core;
using TenonAdmin.SqlSugar;

namespace TenonAdmin.Services;

/// <summary>
/// <see cref="IUserService"/> 默认实现。角色分配复用 <see cref="IRbacService"/>(单一出口,顺带失效权限缓存)。
/// 守住三条安全不变量:密码哈希不出接口(出参用不含 Password 的 <see cref="UserItem"/>)、
/// 接口不建/不改超管标志(<c>IsSuperAdmin</c> 恒 false,不从入参取)、超管不可删/停/降权(防自锁死、防提权面被破坏)。
/// 用户+角色成对写入包事务(半写不留无角色幽灵用户)。
/// </summary>
public class UserService(
    IRepository<SysUser> users,
    IRepository<SysOrg> orgs,
    IRepository<SysPosition> positions,
    IPasswordHasher hasher,
    IRbacService rbac,
    ISessionService sessions,
    ILoginLockService loginLock,
    ISecurityPolicyProvider policy,
    AdminSecurityOptions security,
    // 可选参数:默认 DI 注入;消费者子类省略也能编译(§5.3)。externalBindings 保留为构造参数(消费者子类可能依赖它);
    // 软删不再清绑定(QA23),真正清理由回收站 Purge 经 DI 取 ISysUserExternalService 完成。
    IPasswordHistoryService? passwordHistory = null,
#pragma warning disable CS9113
    ISysUserExternalService? externalBindings = null,
#pragma warning restore CS9113
    // 统一时间源(§1.11):尾随可选参数,DI 正常注入;消费者子类省略也能编译(§5.3)
    TimeProvider? time = null,
    // 导出行数上限(excel-ledger §6.1);可选尾参,未注入时用默认 50000
    AdminExcelOptions? excel = null,
    // QA25.3:头像 URL 校验(默认只放行 null/空白或本地签名直链);未注入(纯 Services 宿主)时跳过校验
    IAvatarUrlValidator? avatarValidator = null,
    // QA08:数据范围(非超管只能管理范围内机构的用户)+ 当前用户上下文
    IDataScopeContext? dataScope = null,
    ICurrentUser? currentUser = null,
    // 敏感字段脱敏与按需查看权限校验:尾随可选参数,消费者子类省略也能编译
    ISensitiveFieldMasker? sensitiveMasker = null,
    IPermissionProvider? permissionProvider = null) : IUserService
{
    private readonly IEnumerable<IUserAccessRevocationHandler> accessRevocationHandlers = [];

    /// <summary>注入扩展授权撤销处理器，保留原构造函数供消费者继续使用。</summary>
    public UserService(
        IEnumerable<IUserAccessRevocationHandler> accessRevocationHandlers,
        IRepository<SysUser> users,
        IRepository<SysOrg> orgs,
        IRepository<SysPosition> positions,
        IPasswordHasher hasher,
        IRbacService rbac,
        ISessionService sessions,
        ILoginLockService loginLock,
        ISecurityPolicyProvider policy,
        AdminSecurityOptions security,
        IPasswordHistoryService? passwordHistory = null,
        ISysUserExternalService? externalBindings = null,
        TimeProvider? time = null,
        AdminExcelOptions? excel = null,
        IAvatarUrlValidator? avatarValidator = null,
        IDataScopeContext? dataScope = null,
        ICurrentUser? currentUser = null,
        ISensitiveFieldMasker? sensitiveMasker = null,
        IPermissionProvider? permissionProvider = null) : this(
            users, orgs, positions, hasher, rbac, sessions, loginLock, policy, security, passwordHistory,
            externalBindings, time, excel, avatarValidator, dataScope, currentUser, sensitiveMasker, permissionProvider)
    {
        this.accessRevocationHandlers = accessRevocationHandlers;
    }

    /// <summary>查看用户明文联系方式所需权限码。</summary>
    public const string REVEAL_SENSITIVE_PERMISSION = "GET:/api/v1/sys/user/{id}/sensitive";

    // 按机构筛选分页/导出时短暂透传该机构的兼职成员 Id 给 BuildListQuery，既保留消费者对 BuildListQuery 的覆写链，也不破坏其签名。
    private static readonly AsyncLocal<List<long>?> CurrentSecondaryOrgMembers = new();

    // 生成随机初始口令的字符集:去掉易混字符(0/O、1/l/I),含大小写+数字+符号。
    private const string PASSWORD_CHARS = "ABCDEFGHJKMNPQRSTUVWXYZabcdefghijkmnpqrstuvwxyz23456789!@#$%^&*";

    // LastPasswordChangeTime 是与审计字段同类的持久化业务时间戳,走本地时钟(与 SqlSugarSetup 的 GetLocalNow 审计口径一致)
    private DateTime Now => (time ?? TimeProvider.System).GetLocalNow().DateTime;
    private DateTime UtcNow => (time ?? TimeProvider.System).GetUtcNow().UtcDateTime;

    private AdminExcelOptions Excel => excel ?? new AdminExcelOptions();
    private ISensitiveFieldMasker Masker => sensitiveMasker ?? DefaultSensitiveFieldMasker.Instance;

    /// <summary>
    /// 当前调用方是否允许直接读取用户明文敏感字段（详情/导出/编辑覆盖判别）。
    /// 未登录上下文（纯服务单测）与超管放行；已登录非超管需显式持有揭敏权限码（无提供者时 fail-closed）。
    /// </summary>
    protected virtual async Task<bool> CanViewSensitiveAsync()
    {
        if (currentUser is null || !currentUser.IsAuthenticated || currentUser.IsSuperAdmin)
            return true;
        if (permissionProvider is null || currentUser.UserId is not long uid)
            return false;
        var codes = await permissionProvider.GetPermissionCodesAsync(uid);
        return codes.Contains(REVEAL_SENSITIVE_PERMISSION, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>对列表/导出行中的手机号和邮箱按默认规则脱敏。</summary>
    protected virtual UserItem MaskUserItem(UserItem item) => item with
    {
        Phone = Masker.Mask(item.Phone, SensitiveMaskKind.Phone),
        Email = Masker.Mask(item.Email, SensitiveMaskKind.Email),
    };

    /// <summary>
    /// 解析初始口令:显式给定 → 用之;否则用配置的默认口令;都没有 → 密码学随机强口令(安全默认,不落公开常量)。
    /// </summary>
    protected virtual string ResolveInitialPassword(string? provided) =>
        !string.IsNullOrEmpty(provided) ? provided
        : !string.IsNullOrEmpty(security.DefaultInitialPassword) ? security.DefaultInitialPassword!
        : RandomNumberGenerator.GetString(PASSWORD_CHARS, 16);

    /// <inheritdoc />
    // ponytail(P2-19): .Contains 生成参数化 LIKE(无注入风险),但未转义 LIKE 元字符 % _——
    //   搜 "%"/"_" 会被当通配、命中面偏大。属功能精确性,后台搜索普遍接受此行为;要精确字面匹配
    //   再引 EscapeLike + ESCAPE 子句。全部 Page 方法同此约定。
    public virtual async Task<PagedList<UserItem>> PageAsync(UserPageInput input)
    {
        var holders = await ResolveRoleHolderIdsAsync(input.RoleId);
        // 该角色一个人都没有:空 IN 列表在各方言下行为不一,显式短路,别把它交给 SQL
        if (holders is { Count: 0 })
            return new PagedList<UserItem> { Current = input.Current, Size = input.Size, Total = 0, Items = [] };

        var orgMembers = await ResolveSecondaryOrgMemberIdsAsync(input.OrgId);
        PagedList<UserItem> page;
        var prevSec = CurrentSecondaryOrgMembers.Value;
        CurrentSecondaryOrgMembers.Value = orgMembers;
        try
        {
            page = await BuildListQuery(input, holders).ToPagedListAsync(input.Current, input.Size);
        }
        finally
        {
            CurrentSecondaryOrgMembers.Value = prevSec;
        }
        var filled = await FillOrgPositionNamesAsync(page.Items);
        // 列表默认一律返回脱敏手机号与邮箱（含超管），防批量截屏/拖库；需要查看单人明文走审计端点 GetSensitiveAsync。
        return new PagedList<UserItem>
        {
            Current = page.Current,
            Size = page.Size,
            Total = page.Total,
            Items = filled.Select(MaskUserItem).ToList(),
        };
    }

    /// <inheritdoc />
    // 坑 1:不得走 PageAsync/ToPagedListAsync——MAX_SIZE=200 会静默截断导出。
    // 与 PageAsync 共用 BuildListQuery,保证导出筛选与列表一致。
    public virtual async Task<IReadOnlyList<UserItem>> ExportAsync(UserPageInput input)
    {
        var holders = await ResolveRoleHolderIdsAsync(input.RoleId);
        if (holders is { Count: 0 }) return [];

        var max = Excel.MaxExportRows;
        var orgMembers = await ResolveSecondaryOrgMemberIdsAsync(input.OrgId);
        List<UserItem> items;
        var prevSec = CurrentSecondaryOrgMembers.Value;
        CurrentSecondaryOrgMembers.Value = orgMembers;
        try
        {
            items = await BuildListQuery(input, holders).Take(max + 1).ToListAsync();
        }
        finally
        {
            CurrentSecondaryOrgMembers.Value = prevSec;
        }
        AdminException.ThrowIf(items.Count > max, ErrorCode.ExportRowLimitExceeded);
        var filled = await FillOrgPositionNamesAsync(items);
        var canViewSensitive = await CanViewSensitiveAsync();
        return canViewSensitive ? filled : filled.Select(MaskUserItem).ToList();
    }

    /// <summary>
    /// 按机构筛选时同时命中的兼职成员用户 Id 列表（未按机构筛选时返回 null）。
    /// 数据范围权限仍严格锚定主属 <c>SysUser.OrgId</c>，避免分支管理员反向越权修改总部兼职高管。
    /// </summary>
    protected virtual async Task<List<long>?> ResolveSecondaryOrgMemberIdsAsync(long? orgId)
    {
        if (!orgId.HasValue) return null;
        return await users.Db.Queryable<SysUserOrg>()
            .Where(x => x.OrgId == orgId.Value)
            .Select(x => x.UserId)
            .Distinct()
            .ToListAsync();
    }

    /// <summary>
    /// 用户列表/导出共用的查询骨架(过滤 + 排序 + 投影)。
    /// 抽出来是为了 PageAsync 与 ExportAsync 不复制过滤条件(坑 1:两条链漂移 = 导出数据范围与列表不一致)。
    /// <b>不改</b> <see cref="PageAsync"/> 的 public 签名(它是 virtual,消费者可能已覆写)。
    /// </summary>
    protected virtual ISugarQueryable<UserItem> BuildListQuery(UserPageInput input, List<long>? holders)
    {
        var scope = dataScope?.Current;
        var isSuperAdmin = currentUser?.IsSuperAdmin == true;
        var scopeOrgIds = scope is not null && !scope.IsUnrestricted && !isSuperAdmin
            ? scope.OrgIds.ToList() : null;
        var selfId = currentUser?.UserId ?? 0;
        var includeSelf = scope?.IncludeSelf == true;
        var secondaryOrgMembers = CurrentSecondaryOrgMembers.Value;
        var hasSecondaryOrgMembers = secondaryOrgMembers is { Count: > 0 };

        return users.AsQueryable()
            .WhereIF(!string.IsNullOrEmpty(input.Account), u => u.Account.Contains(input.Account!))
            .WhereIF(!string.IsNullOrEmpty(input.Name), u => u.Name.Contains(input.Name!))
            .WhereIF(input.OrgId.HasValue && !hasSecondaryOrgMembers, u => u.OrgId == input.OrgId)
            .WhereIF(input.OrgId.HasValue && hasSecondaryOrgMembers, u =>
                u.OrgId == input.OrgId || secondaryOrgMembers!.Contains(u.Id))
            .WhereIF(holders != null, u => holders!.Contains(u.Id))
            .WhereIF(input.Enabled.HasValue, u => u.Enabled == input.Enabled!.Value)
            // QA08: non-superadmin sees only users in their org scope (+ self if IncludeSelf)
            // 布尔标记写成 `== true` 而非裸布尔:SqlServer 的谓词上下文不接受裸标量(裸 1/0 →
            // "非布尔类型的表达式"),必须渲染成比较式。同 SqlSugarSetup 的全局数据范围过滤器。
            .WhereIF(scopeOrgIds != null, u =>
                (u.OrgId != null && scopeOrgIds!.Contains(u.OrgId.Value))
                || (includeSelf == true && u.Id == selfId))
            // 客户端排序(按 SysUser 实体列安全校验)优先,否则默认按 Id;必须在 Select 投影前,按实体列排序
            .OrderBySafe(input, q => q.OrderBy(u => u.Id))
            // 投影到 UserItem:SQL 层就不取 Password 列,哈希从不进内存/出接口
            .Select(u => new UserItem
            {
                Id = u.Id,
                Account = u.Account,
                Name = u.Name,
                Nickname = u.Nickname,
                Phone = u.Phone,
                Email = u.Email,
                Gender = u.Gender,
                Avatar = u.Avatar,
                OrgId = u.OrgId,
                PositionId = u.PositionId,
                DirectorId = u.DirectorId,
                Enabled = u.Enabled,
                Remark = u.Remark,
                IsSuperAdmin = u.IsSuperAdmin,
                ForceTotp = u.ForceTotp,
                TotpEnabled = u.TotpEnabled,
                CreateTime = u.CreateTime,
            });
    }

    /// <summary>
    /// 角色 → 持有者 Id 列表(未按角色筛选时返回 null,调用方据此跳过该条件)。
    /// <para>刻意用"预取 Id + Contains"而不是 SqlFunc 子查询(EXISTS):内核对外承诺支持 4 种数据库,
    /// 而 CI 只跑 SQLite / MySQL 两条腿,SqlServer 与 PostgreSQL 上的表达式翻译无人验证;
    /// 这里只用到最朴素的 Where/Select,四方言必然可移植(同 <see cref="FillOrgPositionNamesAsync"/> 的跨表套路)。
    /// 走 <c>users.Db</c> 逃生舱口而非注入 <c>IRepository&lt;SysUserRole&gt;</c>:给本类主构造器加参数
    /// 对继承它的消费者是源码破坏性变更(替换性契约由 ReplaceabilityTests 守住)。</para>
    /// ponytail: 持有者多时 IN 列表会很长;真撞上再换 EXISTS 子查询并补齐四方言测试。
    /// </summary>
    protected virtual async Task<List<long>?> ResolveRoleHolderIdsAsync(long? roleId)
    {
        if (!roleId.HasValue) return null;
        var nowUtc = UtcNow;
        return await users.Db.Queryable<SysUserRole>()
            .Where(x => x.RoleId == roleId.Value && (x.ExpiresAt == null || x.ExpiresAt > nowUtc))
            .Select(x => x.UserId)
            .ToListAsync();
    }

    /// <summary>按本页出现的机构/职位/主管 Id 及兼职机构关联各去重批量查一次名称回填(避免逐行 N+1)。已删/未分配则名称留 null。</summary>
    protected virtual async Task<IReadOnlyList<UserItem>> FillOrgPositionNamesAsync(IReadOnlyList<UserItem> items)
    {
        var userIds = items.Select(x => x.Id).Distinct().ToList();
        var secondaryRows = userIds.Count == 0
            ? []
            : await users.Db.Queryable<SysUserOrg>()
                .Where(uo => userIds.Contains(uo.UserId))
                .OrderBy(uo => uo.Id)
                .ToListAsync();

        var orgIds = items.Where(x => x.OrgId.HasValue).Select(x => x.OrgId!.Value)
            .Concat(secondaryRows.Select(x => x.OrgId))
            .Distinct()
            .ToList();
        var posIds = items.Where(x => x.PositionId.HasValue).Select(x => x.PositionId!.Value)
            .Concat(secondaryRows.Where(x => x.PositionId.HasValue).Select(x => x.PositionId!.Value))
            .Distinct()
            .ToList();
        var dirIds = items.Where(x => x.DirectorId.HasValue).Select(x => x.DirectorId!.Value).Distinct().ToList();
        var orgName = (orgIds.Count == 0
            ? []
            : await orgs.AsQueryable().Where(o => orgIds.Contains(o.Id)).Select(o => new { o.Id, o.Name }).ToListAsync())
            .ToDictionary(o => o.Id, o => o.Name);
        var posName = (posIds.Count == 0
            ? []
            : await positions.AsQueryable().Where(p => posIds.Contains(p.Id)).Select(p => new { p.Id, p.Name }).ToListAsync())
            .ToDictionary(p => p.Id, p => p.Name);
        // 主管也是 sys_user 行:同表按 Id 批量取姓名(全局软删过滤器已排除已删主管 → 名称留 null)
        var dirName = (dirIds.Count == 0
            ? []
            : await users.AsQueryable().Where(u => dirIds.Contains(u.Id)).Select(u => new { u.Id, u.Name }).ToListAsync())
            .ToDictionary(u => u.Id, u => u.Name);
        var secondaryByUser = secondaryRows
            .GroupBy(x => x.UserId)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlyList<UserSecondaryOrg>)g.Select(x => new UserSecondaryOrg
                {
                    OrgId = x.OrgId,
                    OrgName = orgName.GetValueOrDefault(x.OrgId),
                    PositionId = x.PositionId,
                    PositionName = x.PositionId is { } spid ? posName.GetValueOrDefault(spid) : null,
                }).ToList());
        return items.Select(u => u with
        {
            OrgName = u.OrgId is { } oid && orgName.TryGetValue(oid, out var on) ? on : null,
            PositionName = u.PositionId is { } pid && posName.TryGetValue(pid, out var pn) ? pn : null,
            DirectorName = u.DirectorId is { } did && dirName.TryGetValue(did, out var dn) ? dn : null,
            SecondaryOrgs = secondaryByUser.GetValueOrDefault(u.Id) ?? [],
        }).ToList();
    }

    /// <inheritdoc />
    public virtual async Task<UserDetail> GetAsync(long id)
    {
        var u = await users.GetByIdAsync(id);
        AdminException.ThrowIf(u is null, ErrorCode.UserNotFound);
        ValidateUserInScope(u!);
        // 保留 GetUserRoleIdsAsync 的权威性（消费方仅继承覆写该方法返回外部角色时仍生效），再用明细补齐 ExpiresAt
        var roleIds = (await rbac.GetUserRoleIdsAsync(id)).ToList();
        var expiryByRole = (await rbac.GetUserRoleAssignmentsAsync(id))
            .ToDictionary(a => a.RoleId, a => a.ExpiresAt);
        // 若角色在 GetUserRoleIdsAsync 与 GetUserRoleAssignmentsAsync 两次读取之间刚过期，
        // 本地库仍存在已到期记录，必须剔除而非经 GetValueOrDefault 当作永久角色返回。
        var missingIds = roleIds.Where(rid => !expiryByRole.ContainsKey(rid)).Distinct().ToList();
        var expiredMissing = missingIds.Count == 0
            ? []
            : (await users.Db.Queryable<SysUserRole>()
                .Where(ur => ur.UserId == id && missingIds.Contains(ur.RoleId) && ur.ExpiresAt != null && ur.ExpiresAt <= UtcNow)
                .Select(ur => ur.RoleId)
                .ToListAsync())
                .ToHashSet();
        var effectiveRoleIds = expiredMissing.Count == 0
            ? roleIds
            : roleIds.Where(rid => !expiredMissing.Contains(rid)).ToList();
        var assignments = effectiveRoleIds
            .Select(rid => new UserRoleAssignment
            {
                RoleId = rid,
                ExpiresAt = expiryByRole.GetValueOrDefault(rid),
            })
            .ToList();
        var secRows = await users.Db.Queryable<SysUserOrg>()
            .Where(uo => uo.UserId == id)
            .OrderBy(uo => uo.Id)
            .ToListAsync();
        var secOrgIds = secRows.Select(x => x.OrgId).Distinct().ToList();
        var secPosIds = secRows.Where(x => x.PositionId.HasValue).Select(x => x.PositionId!.Value).Distinct().ToList();
        var secOrgName = (secOrgIds.Count == 0
            ? []
            : await orgs.AsQueryable().Where(o => secOrgIds.Contains(o.Id)).Select(o => new { o.Id, o.Name }).ToListAsync())
            .ToDictionary(o => o.Id, o => o.Name);
        var secPosName = (secPosIds.Count == 0
            ? []
            : await positions.AsQueryable().Where(p => secPosIds.Contains(p.Id)).Select(p => new { p.Id, p.Name }).ToListAsync())
            .ToDictionary(p => p.Id, p => p.Name);
        var secondaryOrgs = secRows.Select(x => new UserSecondaryOrg
        {
            OrgId = x.OrgId,
            OrgName = secOrgName.GetValueOrDefault(x.OrgId),
            PositionId = x.PositionId,
            PositionName = x.PositionId is { } spid ? secPosName.GetValueOrDefault(spid) : null,
        }).ToList();

        var canViewSensitive = await CanViewSensitiveAsync();
        return new UserDetail
        {
            Id = u!.Id,
            Account = u.Account,
            Name = u.Name,
            Nickname = u.Nickname,
            Phone = canViewSensitive ? u.Phone : Masker.Mask(u.Phone, SensitiveMaskKind.Phone),
            Tel = canViewSensitive ? u.Tel : Masker.Mask(u.Tel, SensitiveMaskKind.Phone),
            Email = canViewSensitive ? u.Email : Masker.Mask(u.Email, SensitiveMaskKind.Email),
            Gender = u.Gender,
            Avatar = u.Avatar,
            OrgId = u.OrgId,
            PositionId = u.PositionId,
            DirectorId = u.DirectorId,
            Enabled = u.Enabled,
            Remark = u.Remark,
            IsSuperAdmin = u.IsSuperAdmin,
            ForceTotp = u.ForceTotp,
            TotpEnabled = u.TotpEnabled,
            CreateTime = u.CreateTime,
            SecondaryOrgs = secondaryOrgs,
            RoleIds = effectiveRoleIds,
            RoleAssignments = assignments,
            SensitiveMasked = !canViewSensitive,
        };
    }

    /// <inheritdoc />
    public virtual async Task<UserSensitiveOutput> GetSensitiveAsync(long id)
    {
        var u = await users.GetByIdAsync(id);
        AdminException.ThrowIf(u is null, ErrorCode.UserNotFound);
        ValidateUserInScope(u!);
        return new UserSensitiveOutput
        {
            Id = u!.Id,
            Phone = u.Phone,
            Tel = u.Tel,
            Email = u.Email,
        };
    }

    /// <inheritdoc />
    public virtual async Task<AddUserOutput> AddAsync(AddUserInput input)
    {
        // QA08: non-superadmin cannot add user to out-of-scope org
        ValidateOrgInScope(input.OrgId);
        var normalizedSecondaryOrgs = NormalizeSecondaryOrgs(input.SecondaryOrgs, input.OrgId);
        foreach (var sec in normalizedSecondaryOrgs) ValidateOrgInScope(sec.OrgId);
        await ValidateSecondaryOrgsExistAsync(normalizedSecondaryOrgs);

        // 查重把软删行也纳入:软删行仍占着唯一索引里的 Account,漏检会撞库唯一约束抛原生 500(P1-10)
        AdminException.ThrowIf(
            await users.AsQueryable().ClearFilter<ISoftDelete>().AnyAsync(u => u.Account == input.Account),
            ErrorCode.AccountExists);
        AdminException.ThrowIf(
            avatarValidator is not null && !avatarValidator.IsValid(input.Avatar),
            ErrorCode.AvatarUrlInvalid);
        var tel = NormalizeTel(input.Tel);
        var remark = NormalizeRemark(input.Remark);

        // 仅校验管理员显式提供的口令;未提供时走随机/默认强口令,不套策略(生成的随机口令无特殊字符,避免误伤)
        if (!string.IsNullOrEmpty(input.Password)) await policy.ValidatePasswordAsync(input.Password);

        // 先算出明文再哈希:留空时这是一个随机口令,不回传给管理员就没人知道它 → 建出来即死号
        var initialPassword = ResolveInitialPassword(input.Password);

        var user = new SysUser
        {
            Account = input.Account,
            Password = hasher.Hash(initialPassword),
            Name = input.Name,
            Nickname = input.Nickname,
            Phone = input.Phone,
            Tel = tel,
            Email = input.Email,
            Gender = input.Gender,
            Avatar = input.Avatar,
            OrgId = input.OrgId,
            PositionId = input.PositionId,
            DirectorId = input.DirectorId,
            Enabled = input.Enabled,
            Remark = remark,
            ForceTotp = input.ForceTotp,
            IsSuperAdmin = false,       // 接口永不建超管(防提权);超管只能种子/手工建
            MustChangePassword = true,  // 管理员建号:初始口令由管理员/系统设定,强制用户首登改密(§14)
            LastPasswordChangeTime = Now,   // 密码过期窗口从建号起算
        };
        // 用户 + 角色 + 兼职机构成对写入包事务:任一步失败整体回滚,不留"已提交但无角色/半写兼职机构"的幽灵用户(P2-18)
        await InTransactionAsync(async () =>
        {
            await users.InsertAsync(user);  // 插入后 AOP 已把雪花 Id 回填到 user.Id
            await ApplyUserRolesAsync(user.Id, input.RoleIds, input.RoleAssignments, isNewUser: true);
            await ReplaceSecondaryOrgsAsync(user.Id, normalizedSecondaryOrgs);
        });
        await (passwordHistory?.AppendAsync(user.Id, user.Password) ?? Task.CompletedTask);   // 记录初始口令(建号只记录不校验;策略关/未注入时空操作)
        return new AddUserOutput { Id = user.Id, InitialPassword = initialPassword };
    }

    /// <inheritdoc />
    public virtual async Task UpdateAsync(long id, UpdateUserInput input)
    {
        var user = await users.GetByIdAsync(id);
        AdminException.ThrowIf(user is null, ErrorCode.UserNotFound);
        ValidateUserInScope(user!);
        // 超管护栏(与 SetEnabledAsync/DeleteAsync 同源):不可经普通更新面停用/降权超管——
        // 否则被授予用户更新权限码的下位者(或超管误操作)可把 Enabled 置 false + 清空角色,把最高账号锁死(P1-8)。
        AdminException.ThrowIf(user!.IsSuperAdmin && !input.Enabled, ErrorCode.SuperAdminProtected);
        // QA10: cannot update self (prevent admin from accidentally disabling/modifying own account)
        AdminException.ThrowIf(currentUser?.UserId == id, ErrorCode.CannotOperateSelf);
        // QA08: non-superadmin cannot move user to out-of-scope org
        ValidateOrgInScope(input.OrgId);
        List<UserSecondaryOrgInput>? normalizedSecondaryOrgs = null;
        if (input.SecondaryOrgs is not null)
        {
            normalizedSecondaryOrgs = NormalizeSecondaryOrgs(input.SecondaryOrgs, input.OrgId);
            var existingSec = await users.Db.Queryable<SysUserOrg>()
                .Where(uo => uo.UserId == id)
                .ToListAsync();
            var changed = ValidateSecondaryOrgDiffInScope(existingSec, normalizedSecondaryOrgs);
            await ValidateSecondaryOrgsExistAsync(changed);
        }
        AdminException.ThrowIf(
            avatarValidator is not null && !avatarValidator.IsValid(input.Avatar),
            ErrorCode.AvatarUrlInvalid);

        var canViewSensitive = await CanViewSensitiveAsync();
        var updateTel = input.HasTel && !input.PreserveSensitiveFields;
        var tel = updateTel ? NormalizeTel(PreserveMaskedEcho(user.Tel, input.Tel, SensitiveMaskKind.Phone, canViewSensitive)) : null;
        var remark = input.HasRemark ? NormalizeRemark(input.Remark) : user.Remark;
        // 只改资料字段;Account/Password/IsSuperAdmin 原样保留(整行更新时未改动即不变)
        // 若显式标记 PreserveSensitiveFields（脱敏只读编辑态）则始终保留原联系方式，即使编辑期间目标号码或权限发生变化也不会误覆盖；
        // 对未传该标记但缺少揭敏权的 API 调用，仍按当前值脱敏回显比对兜底保留。
        user.Name = input.Name;
        user.Nickname = input.Nickname;
        if (!input.PreserveSensitiveFields)
        {
            user.Phone = PreserveMaskedEcho(user.Phone, input.Phone, SensitiveMaskKind.Phone, canViewSensitive);
            user.Email = PreserveMaskedEcho(user.Email, input.Email, SensitiveMaskKind.Email, canViewSensitive);
        }
        user.Gender = input.Gender;
        user.Avatar = input.Avatar;
        user.OrgId = input.OrgId;
        user.PositionId = input.PositionId;
        user.DirectorId = input.DirectorId;
        user.Enabled = input.Enabled;
        user.Remark = remark;
        user.ForceTotp = input.ForceTotp;
        await InTransactionAsync(async () =>
        {
            await users.UpdateAsync(user);
            if (updateTel && tel != user.Tel)
                await UpdateTelAsync(id, tel);
            if (normalizedSecondaryOrgs is not null)
                await ReplaceSecondaryOrgsAsync(id, normalizedSecondaryOrgs);
            else if (input.OrgId is long newPrimaryOrgId)
                // 未传 SecondaryOrgs 时保留原兼职记录，但若主属机构改到原兼职机构则清除重复行。
                await users.Db.Deleteable<SysUserOrg>()
                    .Where(uo => uo.UserId == id && uo.OrgId == newPrimaryOrgId)
                    .ExecuteCommandAsync();
            // ApplyUserRolesAsync 内部调用 SetUserRolesAsync/SetUserRoleAssignmentsAsync，会在最外层事务提交后统一失效权限与数据范围缓存。
            await ApplyUserRolesAsync(id, input.RoleIds, input.RoleAssignments, isNewUser: false);
            if (!input.Enabled) await RevokeUserAccessAsync(id);
        });
    }

    /// <inheritdoc />
    public virtual async Task DeleteAsync(long id)
    {
        var user = await users.GetByIdAsync(id);
        AdminException.ThrowIf(user is null, ErrorCode.UserNotFound);
        ValidateUserInScope(user!);
        AdminException.ThrowIf(user!.IsSuperAdmin, ErrorCode.SuperAdminProtected);
        // QA10: cannot delete self
        AdminException.ThrowIf(currentUser?.UserId == id, ErrorCode.CannotOperateSelf);

        await InTransactionAsync(async () =>
        {
            // 软删不清角色/外部绑定:关联保留,恢复即可用;真正清理在回收站 Purge(QA23)
            await users.DeleteAsync(id);
            await RevokeUserAccessAsync(id);
        });
    }

    /// <inheritdoc />
    public virtual async Task DeleteBatchAsync(IReadOnlyCollection<long> ids)
    {
        if (ids.Count == 0) return;
        var idList = ids.ToList();
        var targets = await users.AsQueryable().Where(u => idList.Contains(u.Id)).ToListAsync();
        // 整批先校验当前归属，避免混入范围外用户时已经删除了前面的合法目标。
        foreach (var target in targets) ValidateUserInScope(target);
        // 超管护栏先于自操作护栏:批次含超管时返回更具体的 SuperAdminProtected(与单删同源语义)。
        AdminException.ThrowIf(targets.Any(u => u.IsSuperAdmin), ErrorCode.SuperAdminProtected);
        // QA10: cannot delete self via batch
        AdminException.ThrowIf(currentUser?.UserId is long self && ids.Contains(self), ErrorCode.CannotOperateSelf);

        // 整批包一个事务:任一步失败全回滚。软删不清角色/外部绑定(QA23:关联保留,恢复即可用;真正清理在 Purge)。
        await InTransactionAsync(async () =>
        {
            foreach (var u in targets)
            {
                await users.DeleteAsync(u.Id);
                await RevokeUserAccessAsync(u.Id);
            }
        });
    }

    /// <inheritdoc />
    public virtual async Task<string> ResetPasswordAsync(long id, string? newPassword)
    {
        var user = await users.GetByIdAsync(id);
        AdminException.ThrowIf(user is null, ErrorCode.UserNotFound);
        ValidateUserInScope(user!);

        // 仅校验显式提供的口令;未提供时走随机/默认强口令(同 AddAsync 约定)
        if (!string.IsNullOrEmpty(newPassword)) await policy.ValidatePasswordAsync(newPassword);

        var password = ResolveInitialPassword(newPassword);
        user!.Password = hasher.Hash(password);
        user.MustChangePassword = true;   // 管理员重置:强制用户下次登录后改密(§14)
        user.LastPasswordChangeTime = Now;   // 密码过期窗口从本次重置重新起算
        users.Db.EnsureAfterCommitSupported();
        await users.Db.ExecuteInTransactionAsync(async () =>
        {
            await users.UpdateAsync(user);
            await (passwordHistory?.AppendAsync(id, user.Password) ?? Task.CompletedTask);   // 记录重置口令(策略关/未注入时空操作),使用户不能改回此口令

            // 重置密码的语义是"这个账号我不再信任现有持有者"——旧口令派生出的会话必须在同一事务内作废,
            // 否则盗号者手里的 access/refresh 纹丝不动(refresh 不校验密码版本且滑动续期 → 可无限续命);
            // 吊销数据库写入失败则整体回滚用户变更；一旦物理事务提交（口令已落库且会话已吊销），
            // 清缓存/实时通知/解除登录锁定均作为尽力提交后副作用独立执行，无论独立调用还是嵌套在外层事务中均交付明文新口令。
            await users.Db.RunWithBestEffortAfterCommitAsync(async () =>
            {
                await RevokeUserAccessAsync(id);
                // 顺带解除登录失败锁定(登记在同一事务提交后回调中，即使缓存清理或实时通知失败也会独立执行)：
                // 锁定判定在账密校验之前(锁定期正确口令也进不来),不清计数则管理员重置后用户仍登不上。
                await users.Db.RunAfterCommitAsync(() => loginLock.ResetAsync(user.Account));
            });
        });

        return password;   // 返回明文仅供管理员当场转达;不落日志(调用方注意脱敏)
    }

    /// <inheritdoc />
    public virtual async Task SetEnabledAsync(long id, bool enabled)
    {
        var user = await users.GetByIdAsync(id);
        AdminException.ThrowIf(user is null, ErrorCode.UserNotFound);
        ValidateUserInScope(user!);
        AdminException.ThrowIf(!enabled && user!.IsSuperAdmin, ErrorCode.SuperAdminProtected);
        // QA10: cannot enable/disable self
        AdminException.ThrowIf(currentUser?.UserId == id, ErrorCode.CannotOperateSelf);

        user!.Enabled = enabled;
        if (!enabled)
            users.Db.EnsureAfterCommitSupported();
        await InTransactionAsync(async () =>
        {
            await users.UpdateAsync(user);
            if (!enabled) await RevokeUserAccessAsync(id);
        });
    }

    /// <summary>在停用、删除用户或管理员重置密码的同一事务中撤销会话与扩展授权。</summary>
    protected virtual async Task RevokeUserAccessAsync(long userId)
    {
        await sessions.RevokeAllForUserAsync(userId);
        foreach (var handler in accessRevocationHandlers)
            await handler.RevokeAsync(userId);
    }

    /// <summary>
    /// 按目标用户当前归属校验可见性，与列表一致；受限范围不能操作未归属机构的其他用户。
    /// IncludeSelf 只补充本人可见性，删除/停用等自操作护栏仍由对应操作检查。
    /// </summary>
    protected virtual void ValidateUserInScope(SysUser user)
    {
        if (currentUser?.IsSuperAdmin == true) return;
        var scope = dataScope?.Current;
        if (scope is null || scope.IsUnrestricted) return;
        if (scope.IncludeSelf && currentUser?.UserId == user.Id) return;
        AdminException.ThrowIf(user.OrgId is not long orgId || !scope.OrgIds.Contains(orgId), ErrorCode.OrgOutOfScope);
    }

    /// <summary>
    /// 校验新增/更新的目标机构；受限范围不能创建或移入未分配机构的用户。
    /// 更新已有用户时必须先通过 <see cref="ValidateUserInScope"/> 校验当前归属。
    /// </summary>
    protected virtual void ValidateOrgInScope(long? orgId)
    {
        if (currentUser?.IsSuperAdmin == true) return;
        var scope = dataScope?.Current;
        if (scope is null || scope.IsUnrestricted) return;
        AdminException.ThrowIf(orgId is null || !scope.OrgIds.Contains(orgId.Value), ErrorCode.OrgOutOfScope);
    }

    /// <summary>
    /// 在数据库事务内执行成对写入(用户行 + 角色关联)。所有仓储共享同一 SqlSugarScope 单例,
    /// 内层 <see cref="IRbacService.SetUserRolesAsync"/> 的写随本事务提交或整体回滚；
    /// 权限/数据范围缓存失效通过 <c>RunAfterCommitAsync</c> 延后至最外层事务提交后执行，回滚时不触发，避免并发读回填旧授权。
    /// </summary>
    protected virtual async Task ApplyUserRolesAsync(
        long userId,
        IReadOnlyCollection<long> roleIds,
        IReadOnlyCollection<UserRoleAssignment>? roleAssignments,
        bool isNewUser)
    {
        if (roleAssignments is null)
        {
            if (!isNewUser || roleIds.Count > 0)
                await rbac.SetUserRolesAsync(userId, roleIds);
            return;
        }

        var valid = roleAssignments.Where(a => a is not null).ToList();
        if (isNewUser && valid.Count == 0) return;

        // 纯永久分配且不涉及将已有临时授权清回永久或重授已过期角色时，优先走旧扩展点 SetUserRolesAsync，
        // 以保留消费方仅继承覆写 SetUserRolesAsync 的逻辑（如外部校验/同步）。
        if (!valid.Any(a => a.ExpiresAt is not null))
        {
            var targetRoleIds = valid.Select(a => a.RoleId).Distinct().ToList();
            if (isNewUser)
            {
                await rbac.SetUserRolesAsync(userId, targetRoleIds);
                return;
            }

            var active = await rbac.GetUserRoleAssignmentsAsync(userId);
            var clearingActiveExpiry = active.Any(a => a.ExpiresAt is not null && targetRoleIds.Contains(a.RoleId));
            var hasExpiredTarget = targetRoleIds.Count > 0 && await users.Db.Queryable<SysUserRole>()
                .Where(ur => ur.UserId == userId && targetRoleIds.Contains(ur.RoleId) && ur.ExpiresAt != null && ur.ExpiresAt <= UtcNow)
                .AnyAsync();
            if (!clearingActiveExpiry && !hasExpiredTarget)
            {
                await rbac.SetUserRolesAsync(userId, targetRoleIds);
                return;
            }
        }

        await rbac.SetUserRoleAssignmentsAsync(userId, valid);
    }

    private static string? NormalizeTel(string? value)
    {
        var tel = value?.Trim();
        AdminException.ThrowIf(tel is { Length: > SysUser.TelMaxLength }, ErrorCode.UserTelTooLong);
        return string.IsNullOrEmpty(tel) ? null : tel;
    }

    private static string? NormalizeRemark(string? value)
    {
        var remark = value?.Trim();
        AdminException.ThrowIf(remark is { Length: > SysUser.RemarkMaxLength }, ErrorCode.UserRemarkTooLong);
        return string.IsNullOrEmpty(remark) ? null : remark;
    }

    /// <summary>在用户更新事务内单独写入座机，绕过实体整行更新的列排除规则。</summary>
    protected virtual Task UpdateTelAsync(long id, string? tel)
    {
        var db = users.Db;
        var entity = db.EntityMaintenance.GetEntityInfo<SysUser>();
        var sql = db.Queryable<SysUser>().SqlBuilder;
        string Column(string name) => sql.GetTranslationColumnName(entity.Columns.Single(c => c.PropertyName == name).DbColumnName);

        return db.Ado.ExecuteCommandAsync(
            $"UPDATE {sql.GetTranslationTableName(entity.DbTableName)} SET {Column(nameof(SysUser.Tel))} = @tel " +
            $"WHERE {Column(nameof(SysUser.Id))} = @id AND {Column(nameof(SysUser.IsDelete))} = @isDeleted",
            new SugarParameter("@tel", tel) { DbType = System.Data.DbType.String },
            new SugarParameter("@id", id),
            new SugarParameter("@isDeleted", false));
    }

    private string? PreserveMaskedEcho(
        string? existing,
        string? incoming,
        SensitiveMaskKind kind,
        bool canViewSensitive)
    {
        if (!canViewSensitive && !string.IsNullOrEmpty(existing))
        {
            var masked = Masker.Mask(existing, kind);
            if (string.Equals(incoming, masked, StringComparison.Ordinal))
                return existing;
        }
        return incoming;
    }

    private static List<UserSecondaryOrgInput> NormalizeSecondaryOrgs(
        IReadOnlyCollection<UserSecondaryOrgInput>? raw,
        long? primaryOrgId)
    {
        if (raw is null || raw.Count == 0) return [];
        var seen = new HashSet<long>();
        var list = new List<UserSecondaryOrgInput>(raw.Count);
        foreach (var item in raw)
        {
            if (item is null || item.OrgId <= 0) continue;
            if (primaryOrgId.HasValue && item.OrgId == primaryOrgId.Value) continue;
            if (!seen.Add(item.OrgId)) continue;
            list.Add(new UserSecondaryOrgInput
            {
                OrgId = item.OrgId,
                PositionId = item.PositionId is > 0 ? item.PositionId : null,
            });
        }
        return list;
    }

    private List<UserSecondaryOrgInput> ValidateSecondaryOrgDiffInScope(
        IReadOnlyList<SysUserOrg> existing,
        IReadOnlyList<UserSecondaryOrgInput> target)
    {
        var oldByOrg = existing.ToDictionary(x => x.OrgId, x => x.PositionId);
        var newByOrg = target.ToDictionary(x => x.OrgId, x => x.PositionId);

        foreach (var oid in oldByOrg.Keys.Union(newByOrg.Keys))
        {
            var inOld = oldByOrg.TryGetValue(oid, out var oldPos);
            var inNew = newByOrg.TryGetValue(oid, out var newPos);
            if (!inOld || !inNew || oldPos != newPos)
                ValidateOrgInScope(oid);
        }

        // 只校验新增或变更岗位的兼职机构/职位存在性，保留未改动的存量分配。
        return target
            .Where(item => !oldByOrg.TryGetValue(item.OrgId, out var oldPos) || oldPos != item.PositionId)
            .ToList();
    }

    private async Task ValidateSecondaryOrgsExistAsync(IReadOnlyCollection<UserSecondaryOrgInput> items)
    {
        if (items.Count == 0) return;
        var orgIds = items.Select(x => x.OrgId).Distinct().ToList();
        var existingOrgs = (await orgs.AsQueryable()
            .Where(o => orgIds.Contains(o.Id))
            .Select(o => o.Id)
            .ToListAsync())
            .ToHashSet();
        AdminException.ThrowIf(orgIds.Any(id => !existingOrgs.Contains(id)), ErrorCode.OrgNotFound);

        var posIds = items.Where(x => x.PositionId.HasValue).Select(x => x.PositionId!.Value).Distinct().ToList();
        if (posIds.Count > 0)
        {
            var existingPos = (await positions.AsQueryable()
                .Where(p => posIds.Contains(p.Id))
                .Select(p => p.Id)
                .ToListAsync())
                .ToHashSet();
            AdminException.ThrowIf(posIds.Any(id => !existingPos.Contains(id)), ErrorCode.PositionNotFound);
        }
    }

    private async Task ReplaceSecondaryOrgsAsync(long userId, IReadOnlyCollection<UserSecondaryOrgInput> items)
    {
        await users.Db.Deleteable<SysUserOrg>().Where(uo => uo.UserId == userId).ExecuteCommandAsync();
        if (items.Count == 0) return;

        var rows = items.Select(item => new SysUserOrg
        {
            UserId = userId,
            OrgId = item.OrgId,
            PositionId = item.PositionId,
        }).ToList();
        await users.Db.Insertable(rows).ExecuteCommandAsync();
    }

    protected virtual Task InTransactionAsync(Func<Task> work)
    {
        users.Db.EnsureAfterCommitSupported();
        return users.Db.ExecuteInTransactionAsync(work);
    }
}
