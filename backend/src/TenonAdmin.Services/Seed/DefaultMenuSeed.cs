using TenonAdmin.SqlSugar;

namespace TenonAdmin.Services;

/// <summary>
/// 基础菜单种子(设计 §16,T1)。只播<b>当前后端真实存在的受保护接口</b>对应的节点,
/// 不预埋尚不存在页面的菜单(避免种子超前于实现)。后续模块落地时同批增补自己的菜单节点。
/// <para>权限码必须与 <c>[RolePermission]</c> 授权管道算出的规范化路由一字不差
/// (大写 Method + 冒号 + 小写路由模板),否则授了也匹配不上。</para>
/// <para>菜单树顶级节点:system 模块下工作台(根级页面)+ 组织管理 / 系统运维 / 日志审计 / 文件管理四个目录;
/// 另有示例 business 模块下一条工作台(ModuleId 仅顶级节点设)。节点 Id 手工分配、无分配器,新增节点接着当前
/// 最大值往后取(现已用到 164:权限视图与角色矩阵批量授权),避免覆盖历史 Id。</para>
/// <para>层级约定:目录 → 页面 → 按钮。<b>按钮挂在它所属的页面下</b>(而非目录),这样菜单管理页里
/// 每个页面的权限按钮一目了然。唯一例外是无对应页面的权限码锚点(如 Id=2 探针),挂在目录下。</para>
/// <para><b>Id 登记</b>:菜单种子的固定 Id 历史散布在 2–164(不连续),<b>新增行一律取当前最大号 +1(现为 165)</b>,
/// 不要回填空洞——空洞可能是被挪走/删除的历史号,复用会撞上老库存量行。撞号/越界会被启动检查
/// (<c>DatabaseInitializer</c>)与 <c>SeedIdRangeTests</c> 当场拒绝,不会静默吞掉。</para>
/// </summary>
internal sealed class DefaultMenuSeed : ISeedData<SysMenu>
{
    /// <summary>菜单树是内核拥有的结构:内核升级时把已有节点刷回种子值(挪挂载点、改图标/路由都靠这个到老库)。
    /// 代价是用户对<b>内置</b>菜单的界面改动会在升级时丢失——自建菜单不受影响。见 <see cref="ISeedData{T}.SyncOnUpgrade"/>。</summary>
    public bool SyncOnUpgrade => true;

    public IEnumerable<SysMenu> HasData() =>
    [
        // ═══ 工作台 ═════════════════════════════════════════════════
        // 每个应用有自己的首页:工作台是一条普通菜单(根级 Menu 节点,故可挂 ModuleId),不是全局静态页。
        // Sort=0 → 排在所有目录前,也让它成为菜单树首个叶子(前端 homePath() 的兜底落点)。
        // 该页不打任何后端接口,故 Permission 为空。
        new SysMenu { Id = 108, ParentId = 0, Type = MenuType.Menu, Title = "工作台", Permission = "", Path = "/workbench", Component = "dashboard/workbench", Icon = "ph:squares-four-duotone", Sort = 0, Enabled = true, Visible = true, ModuleId = DefaultModuleSeed.BUILTIN_MODULE_ID },

        // ═══ 组织管理 ═══════════════════════════════════════════════
        new SysMenu { Id = 10, ParentId = 0, Type = MenuType.Catalog, Title = "组织管理", Permission = "", Icon = "ph:buildings-duotone", Sort = 1, Enabled = true, ModuleId = DefaultModuleSeed.BUILTIN_MODULE_ID },

        // 机构管理页(R9:OrgController 树 CRUD)。列表码 13、写端点码 71-73;详情 GET org/{id} 不放按钮(编辑用行数据)。
        new SysMenu { Id = 70, ParentId = 10, Type = MenuType.Menu, Title = "机构管理", Permission = "", Path = "/system/org", Component = "system/org/index", Icon = "ph:tree-structure-duotone", Sort = 1, Enabled = true, Visible = true },
        new SysMenu { Id = 13, ParentId = 70, Type = MenuType.Button, Title = "机构-列表", Permission = "GET:/api/v1/sys/org/list", Sort = 1, Enabled = true },
        new SysMenu { Id = 71, ParentId = 70, Type = MenuType.Button, Title = "机构-新增", Permission = "POST:/api/v1/sys/org/add", Sort = 2, Enabled = true },
        new SysMenu { Id = 72, ParentId = 70, Type = MenuType.Button, Title = "机构-更新", Permission = "PUT:/api/v1/sys/org/{id}", Sort = 3, Enabled = true },
        new SysMenu { Id = 73, ParentId = 70, Type = MenuType.Button, Title = "机构-删除", Permission = "DELETE:/api/v1/sys/org/{id}", Sort = 4, Enabled = true },
        new SysMenu { Id = 98, ParentId = 70, Type = MenuType.Button, Title = "机构-复制", Permission = "POST:/api/v1/sys/org/{id}/copy", Sort = 29, Enabled = true },

        // 岗位管理页(R6:PositionController 普通 CRUD)。分页码 14、写端点码 75-77;详情 GET position/{id} 不放按钮。
        new SysMenu { Id = 74, ParentId = 10, Type = MenuType.Menu, Title = "岗位管理", Permission = "", Path = "/system/position", Component = "system/position/index", Icon = "ph:identification-badge-duotone", Sort = 2, Enabled = true, Visible = true },
        new SysMenu { Id = 14, ParentId = 74, Type = MenuType.Button, Title = "职位-分页", Permission = "GET:/api/v1/sys/position/page", Sort = 5, Enabled = true },
        new SysMenu { Id = 75, ParentId = 74, Type = MenuType.Button, Title = "岗位-新增", Permission = "POST:/api/v1/sys/position/add", Sort = 6, Enabled = true },
        new SysMenu { Id = 76, ParentId = 74, Type = MenuType.Button, Title = "岗位-更新", Permission = "PUT:/api/v1/sys/position/{id}", Sort = 7, Enabled = true },
        new SysMenu { Id = 77, ParentId = 74, Type = MenuType.Button, Title = "岗位-删除", Permission = "DELETE:/api/v1/sys/position/{id}", Sort = 8, Enabled = true },

        // 用户管理页(R4:UserController)。分页码 11、新增 12;写侧码 50-54。
        new SysMenu { Id = 15, ParentId = 10, Type = MenuType.Menu, Title = "用户管理", Permission = "", Path = "/system/user", Component = "system/user/index", Icon = "ph:users-duotone", Sort = 3, Enabled = true, Visible = true },
        new SysMenu { Id = 11, ParentId = 15, Type = MenuType.Button, Title = "用户-分页", Permission = "GET:/api/v1/sys/user/page", Sort = 9, Enabled = true },
        new SysMenu { Id = 12, ParentId = 15, Type = MenuType.Button, Title = "用户-新增", Permission = "POST:/api/v1/sys/user", Sort = 10, Enabled = true },
        new SysMenu { Id = 50, ParentId = 15, Type = MenuType.Button, Title = "用户-详情", Permission = "GET:/api/v1/sys/user/{id}", Sort = 11, Enabled = true },
        new SysMenu { Id = 51, ParentId = 15, Type = MenuType.Button, Title = "用户-更新", Permission = "PUT:/api/v1/sys/user/{id}", Sort = 12, Enabled = true },
        new SysMenu { Id = 52, ParentId = 15, Type = MenuType.Button, Title = "用户-删除", Permission = "DELETE:/api/v1/sys/user/{id}", Sort = 13, Enabled = true },
        new SysMenu { Id = 83, ParentId = 15, Type = MenuType.Button, Title = "用户-批量删除", Permission = "POST:/api/v1/sys/user/batch-delete", Sort = 16, Enabled = true },
        new SysMenu { Id = 53, ParentId = 15, Type = MenuType.Button, Title = "用户-重置密码", Permission = "PUT:/api/v1/sys/user/{id}/password", Sort = 14, Enabled = true },
        new SysMenu { Id = 54, ParentId = 15, Type = MenuType.Button, Title = "用户-启停", Permission = "PUT:/api/v1/sys/user/{id}/enabled", Sort = 15, Enabled = true },
        // 用户导入导出(ParentId=15 用户管理页)。template 走 [ActiveSession] 无需权限节点(见 excel-ledger §5.3)。
        new SysMenu { Id = 126, ParentId = 15, Type = MenuType.Button, Title = "用户-导入预览",   Permission = "POST:/api/v1/sys/user/import/preview",      Sort = 17, Enabled = true },
        new SysMenu { Id = 127, ParentId = 15, Type = MenuType.Button, Title = "用户-导入重验",   Permission = "POST:/api/v1/sys/user/import/validate",     Sort = 18, Enabled = true },
        new SysMenu { Id = 128, ParentId = 15, Type = MenuType.Button, Title = "用户-导入错误报告", Permission = "POST:/api/v1/sys/user/import/error-report", Sort = 19, Enabled = true },
        new SysMenu { Id = 129, ParentId = 15, Type = MenuType.Button, Title = "用户-导入提交",   Permission = "POST:/api/v1/sys/user/import/commit",       Sort = 20, Enabled = true },
        new SysMenu { Id = 130, ParentId = 15, Type = MenuType.Button, Title = "用户-导出",       Permission = "GET:/api/v1/sys/user/export",               Sort = 21, Enabled = true },
        new SysMenu { Id = 167, ParentId = 15, Type = MenuType.Button, Title = "用户-查看敏感信息", Permission = "GET:/api/v1/sys/user/{id}/sensitive", Sort = 22, Enabled = true },

        // 角色管理页(SysRoleController:CRUD + 授菜单权限 + 配数据范围)。
        // 授权抽屉读菜单树复用菜单管理页的「菜单-树」锚点(Id=41);授菜单/数据范围锚点 Id 3/4 归此页。
        new SysMenu { Id = 87, ParentId = 10, Type = MenuType.Menu, Title = "角色管理", Permission = "", Path = "/system/role", Component = "system/role/index", Icon = "ph:shield-check-duotone", Sort = 4, Enabled = true, Visible = true },
        new SysMenu { Id = 88, ParentId = 87, Type = MenuType.Button, Title = "角色-分页", Permission = "GET:/api/v1/sys/role/page", Sort = 17, Enabled = true },
        new SysMenu { Id = 89, ParentId = 87, Type = MenuType.Button, Title = "角色-详情", Permission = "GET:/api/v1/sys/role/{id}", Sort = 18, Enabled = true },
        new SysMenu { Id = 91, ParentId = 87, Type = MenuType.Button, Title = "角色-新增", Permission = "POST:/api/v1/sys/role/add", Sort = 19, Enabled = true },
        new SysMenu { Id = 92, ParentId = 87, Type = MenuType.Button, Title = "角色-更新", Permission = "PUT:/api/v1/sys/role/{id}", Sort = 20, Enabled = true },
        new SysMenu { Id = 93, ParentId = 87, Type = MenuType.Button, Title = "角色-删除", Permission = "DELETE:/api/v1/sys/role/{id}", Sort = 21, Enabled = true },
        new SysMenu { Id = 94, ParentId = 87, Type = MenuType.Button, Title = "角色-批量删除", Permission = "POST:/api/v1/sys/role/batch-delete", Sort = 22, Enabled = true },
        new SysMenu { Id = 95, ParentId = 87, Type = MenuType.Button, Title = "角色-取菜单", Permission = "GET:/api/v1/sys/role/{id}/menus", Sort = 23, Enabled = true },
        new SysMenu { Id = 96, ParentId = 87, Type = MenuType.Button, Title = "角色-取数据范围", Permission = "GET:/api/v1/sys/role/{id}/datascope", Sort = 24, Enabled = true },
        new SysMenu { Id = 3, ParentId = 87, Type = MenuType.Button, Title = "角色-授权菜单", Permission = "PUT:/api/v1/sys/role/menu", Sort = 25, Enabled = true },
        new SysMenu { Id = 4, ParentId = 87, Type = MenuType.Button, Title = "角色-数据范围", Permission = "PUT:/api/v1/sys/role/datascope", Sort = 26, Enabled = true },
        new SysMenu { Id = 114, ParentId = 87, Type = MenuType.Button, Title = "角色-取用户", Permission = "GET:/api/v1/sys/role/{id}/users", Sort = 27, Enabled = true },
        new SysMenu { Id = 115, ParentId = 87, Type = MenuType.Button, Title = "角色-授权用户", Permission = "PUT:/api/v1/sys/role/users", Sort = 28, Enabled = true },
        new SysMenu { Id = 164, ParentId = 87, Type = MenuType.Button, Title = "角色-矩阵批量授权", Permission = "PUT:/api/v1/sys/role/menus/batch", Sort = 29, Enabled = true },
        new SysMenu { Id = 166, ParentId = 87, Type = MenuType.Button, Title = "角色-复制", Permission = "POST:/api/v1/sys/role/{id}/copy", Sort = 30, Enabled = true },

        // 权限视图页(PermissionInsightController:用户/角色/菜单权限关系与反查)。
        new SysMenu { Id = 158, ParentId = 10, Type = MenuType.Menu, Title = "权限视图", Permission = "", Path = "/system/permission-insight", Component = "system/permission-insight/index", Icon = "ph:list-magnifying-glass-duotone", Sort = 5, Enabled = true, Visible = true },
        new SysMenu { Id = 159, ParentId = 158, Type = MenuType.Button, Title = "权限视图-总览", Permission = "GET:/api/v1/sys/rbac/insight/overview", Sort = 1, Enabled = true },
        new SysMenu { Id = 160, ParentId = 158, Type = MenuType.Button, Title = "权限视图-用户检索", Permission = "GET:/api/v1/sys/rbac/insight/users", Sort = 2, Enabled = true },
        new SysMenu { Id = 161, ParentId = 158, Type = MenuType.Button, Title = "权限视图-用户查看", Permission = "GET:/api/v1/sys/rbac/insight/user/{id}", Sort = 3, Enabled = true },
        new SysMenu { Id = 162, ParentId = 158, Type = MenuType.Button, Title = "权限视图-角色反查", Permission = "GET:/api/v1/sys/rbac/insight/role/{id}", Sort = 4, Enabled = true },
        new SysMenu { Id = 163, ParentId = 158, Type = MenuType.Button, Title = "权限视图-菜单反查", Permission = "GET:/api/v1/sys/rbac/insight/menu/{id}", Sort = 5, Enabled = true },

        // ═══ 系统运维 ═══════════════════════════════════════════════
        new SysMenu { Id = 20, ParentId = 0, Type = MenuType.Catalog, Title = "系统运维", Permission = "", Icon = "ph:wrench-duotone", Sort = 2, Enabled = true, ModuleId = DefaultModuleSeed.BUILTIN_MODULE_ID },

        // 系统配置页(R1:ConfigController CRUD)。分页码 24、取值 25;写端点码 57-59;详情 GET config/{id} 不放按钮。
        new SysMenu { Id = 55, ParentId = 20, Type = MenuType.Menu, Title = "系统配置", Permission = "", Path = "/system/config", Component = "system/config/index", Icon = "ph:sliders-horizontal-duotone", Sort = 1, Enabled = true, Visible = true },
        new SysMenu { Id = 24, ParentId = 55, Type = MenuType.Button, Title = "配置-分页", Permission = "GET:/api/v1/sys/config/page", Sort = 1, Enabled = true },
        new SysMenu { Id = 25, ParentId = 55, Type = MenuType.Button, Title = "配置-取值", Permission = "GET:/api/v1/sys/config/value/{key}", Sort = 2, Enabled = true },
        new SysMenu { Id = 57, ParentId = 55, Type = MenuType.Button, Title = "配置-新增", Permission = "POST:/api/v1/sys/config", Sort = 3, Enabled = true },
        new SysMenu { Id = 58, ParentId = 55, Type = MenuType.Button, Title = "配置-更新", Permission = "PUT:/api/v1/sys/config/{id}", Sort = 4, Enabled = true },
        new SysMenu { Id = 59, ParentId = 55, Type = MenuType.Button, Title = "配置-删除", Permission = "DELETE:/api/v1/sys/config/{id}", Sort = 5, Enabled = true },
        new SysMenu { Id = 97, ParentId = 55, Type = MenuType.Button, Title = "配置-批量存值", Permission = "PUT:/api/v1/sys/config/batch", Sort = 28, Enabled = true },
        // 第三方登录配置 Tab:列出已注册 provider + 启停(与公开 providers 不同,含已禁用)
        new SysMenu { Id = 157, ParentId = 55, Type = MenuType.Button, Title = "外部登录-全部方式", Permission = "GET:/api/v1/auth/external/providers/all", Sort = 30, Enabled = true },
        // 可选安全:高敏权限 + MFA 清除;预检/基线菜单默认禁用(ADR 0006 非测评产品)。
        // 148–150 曾为 MFA 邀请/紧急重置(已拆除);号段保留勿复用。
        new SysMenu { Id = 151, ParentId = 55, Type = MenuType.Button, Title = "高敏权限-查看", Permission = "GET:/api/v1/sys/mfa/high-sensitivity", Sort = 32, Enabled = true },
        new SysMenu { Id = 152, ParentId = 55, Type = MenuType.Button, Title = "高敏权限-追加", Permission = "POST:/api/v1/sys/mfa/high-sensitivity", Sort = 33, Enabled = true },
        new SysMenu { Id = 153, ParentId = 55, Type = MenuType.Button, Title = "高敏权限-删除", Permission = "DELETE:/api/v1/sys/mfa/high-sensitivity/{id:long}", Sort = 34, Enabled = true },
        // 154–155 诊断端点权限锚点:Enabled=false,不进入默认角色可见菜单;运维可手动启用
        new SysMenu { Id = 154, ParentId = 55, Type = MenuType.Button, Title = "安全诊断-基线(可选)", Permission = "GET:/api/v1/sys/security/baseline", Sort = 35, Enabled = false, Visible = false },
        new SysMenu { Id = 155, ParentId = 55, Type = MenuType.Button, Title = "安全诊断-预检(历史路径)", Permission = "GET:/api/v1/sys/level3/precheck", Sort = 36, Enabled = false, Visible = false },
        new SysMenu { Id = 156, ParentId = 55, Type = MenuType.Button, Title = "MFA-清除用户二因子", Permission = "POST:/api/v1/sys/mfa/clear", Sort = 29, Enabled = true },

        // 字典管理页(R5:DictController 主从 CRUD)。类型分页 21、项新增 23;写端点码 61-65;82 管理端项分页。
        // 22("字典项-查询" GET items/{typecode})已在 QA12 改 [ActiveSession](任何登录用户可读,不占权限码),
        // 号段保留勿复用——不再种子化(否则会撞 PermissionCodeConsistencyTests:种子码找不到对应 [RolePermission] 端点)。
        new SysMenu { Id = 60, ParentId = 20, Type = MenuType.Menu, Title = "字典管理", Permission = "", Path = "/system/dict", Component = "system/dict/index", Icon = "ph:book-open-text-duotone", Sort = 2, Enabled = true, Visible = true },
        new SysMenu { Id = 21, ParentId = 60, Type = MenuType.Button, Title = "字典类型-分页", Permission = "GET:/api/v1/sys/dict/type/page", Sort = 6, Enabled = true },
        new SysMenu { Id = 23, ParentId = 60, Type = MenuType.Button, Title = "字典项-新增", Permission = "POST:/api/v1/sys/dict/item", Sort = 8, Enabled = true },
        new SysMenu { Id = 61, ParentId = 60, Type = MenuType.Button, Title = "字典类型-新增", Permission = "POST:/api/v1/sys/dict/type", Sort = 9, Enabled = true },
        new SysMenu { Id = 62, ParentId = 60, Type = MenuType.Button, Title = "字典类型-更新", Permission = "PUT:/api/v1/sys/dict/type/{id}", Sort = 10, Enabled = true },
        new SysMenu { Id = 63, ParentId = 60, Type = MenuType.Button, Title = "字典类型-删除", Permission = "DELETE:/api/v1/sys/dict/type/{id}", Sort = 11, Enabled = true },
        new SysMenu { Id = 64, ParentId = 60, Type = MenuType.Button, Title = "字典项-更新", Permission = "PUT:/api/v1/sys/dict/item/{id}", Sort = 12, Enabled = true },
        new SysMenu { Id = 65, ParentId = 60, Type = MenuType.Button, Title = "字典项-删除", Permission = "DELETE:/api/v1/sys/dict/item/{id}", Sort = 13, Enabled = true },
        new SysMenu { Id = 82, ParentId = 60, Type = MenuType.Button, Title = "字典项-分页", Permission = "GET:/api/v1/sys/dict/item/page", Sort = 14, Enabled = true },
        new SysMenu { Id = 84, ParentId = 60, Type = MenuType.Button, Title = "字典类型-批量删除", Permission = "POST:/api/v1/sys/dict/type/batch-delete", Sort = 26, Enabled = true },
        new SysMenu { Id = 85, ParentId = 60, Type = MenuType.Button, Title = "字典项-批量删除", Permission = "POST:/api/v1/sys/dict/item/batch-delete", Sort = 27, Enabled = true },

        // 菜单管理页(M2:MenuController CRUD)。
        new SysMenu { Id = 40, ParentId = 20, Type = MenuType.Menu, Title = "菜单管理", Permission = "", Path = "/system/menu", Component = "system/menu/index", Icon = "ph:list-dashes-duotone", Sort = 3, Enabled = true, Visible = true },
        new SysMenu { Id = 41, ParentId = 40, Type = MenuType.Button, Title = "菜单-树", Permission = "GET:/api/v1/sys/menu/tree", Sort = 15, Enabled = true },
        new SysMenu { Id = 42, ParentId = 40, Type = MenuType.Button, Title = "菜单-新增", Permission = "POST:/api/v1/sys/menu/add", Sort = 16, Enabled = true },
        new SysMenu { Id = 43, ParentId = 40, Type = MenuType.Button, Title = "菜单-更新", Permission = "PUT:/api/v1/sys/menu/{id}", Sort = 17, Enabled = true },
        new SysMenu { Id = 44, ParentId = 40, Type = MenuType.Button, Title = "菜单-删除", Permission = "DELETE:/api/v1/sys/menu/{id}", Sort = 18, Enabled = true },
        // 路由清单:菜单表单里"权限码"下拉的数据源(不给它就只能手敲权限码,错一个字符即静默 403)。
        new SysMenu { Id = 107, ParentId = 40, Type = MenuType.Button, Title = "菜单-路由清单", Permission = "GET:/api/v1/sys/menu/routes", Sort = 19, Enabled = true },
        new SysMenu { Id = 165, ParentId = 40, Type = MenuType.Button, Title = "菜单-批量新增", Permission = "POST:/api/v1/sys/menu/batch-add", Sort = 20, Enabled = true },

        // 模块管理页(M2:ModuleController CRUD)。
        new SysMenu { Id = 45, ParentId = 20, Type = MenuType.Menu, Title = "模块管理", Permission = "", Path = "/system/module", Component = "system/module/index", Icon = "ph:squares-four-duotone", Sort = 4, Enabled = true, Visible = true },
        new SysMenu { Id = 46, ParentId = 45, Type = MenuType.Button, Title = "模块-列表", Permission = "GET:/api/v1/sys/module/list", Sort = 19, Enabled = true },
        new SysMenu { Id = 47, ParentId = 45, Type = MenuType.Button, Title = "模块-新增", Permission = "POST:/api/v1/sys/module/add", Sort = 20, Enabled = true },
        new SysMenu { Id = 48, ParentId = 45, Type = MenuType.Button, Title = "模块-更新", Permission = "PUT:/api/v1/sys/module/{id}", Sort = 21, Enabled = true },
        new SysMenu { Id = 49, ParentId = 45, Type = MenuType.Button, Title = "模块-删除", Permission = "DELETE:/api/v1/sys/module/{id}", Sort = 22, Enabled = true },

        // 消息通知页(NoticeController:管理端发布/列表/删除)。用户端(我的/未读数/标记已读)走 [ActiveSession] 无需权限码,故不设按钮。
        new SysMenu { Id = 100, ParentId = 20, Type = MenuType.Menu, Title = "消息通知", Permission = "", Path = "/system/notice", Component = "system/notice/index", Icon = "ph:bell-duotone", Sort = 5, Enabled = true, Visible = true },
        new SysMenu { Id = 101, ParentId = 100, Type = MenuType.Button, Title = "通知-发布", Permission = "POST:/api/v1/sys/notice", Sort = 30, Enabled = true },
        new SysMenu { Id = 102, ParentId = 100, Type = MenuType.Button, Title = "通知-分页", Permission = "GET:/api/v1/sys/notice/page", Sort = 31, Enabled = true },
        new SysMenu { Id = 103, ParentId = 100, Type = MenuType.Button, Title = "通知-删除", Permission = "DELETE:/api/v1/sys/notice/{id}", Sort = 32, Enabled = true },

        // 权限码锚点(暂无独立页面):探针。挂靠系统运维目录,仅承载权限码。
        // (角色授权/数据范围锚点 Id 3/4 已挪到组织管理的角色管理页组,见上。)
        new SysMenu { Id = 2, ParentId = 20, Type = MenuType.Button, Title = "连通性探针", Permission = "GET:/api/v1/ping", Sort = 23, Enabled = true },

        // ═══ 日志审计 ═══════════════════════════════════════════════
        new SysMenu { Id = 90, ParentId = 0, Type = MenuType.Catalog, Title = "日志审计", Permission = "", Icon = "ph:clipboard-text-duotone", Sort = 4, Enabled = true, ModuleId = DefaultModuleSeed.BUILTIN_MODULE_ID },

        // 登录日志页(R2:SysLogController 只读 + 清空)。分页码 8、清空码 69。
        new SysMenu { Id = 68, ParentId = 90, Type = MenuType.Menu, Title = "登录日志", Permission = "", Path = "/system/log/login", Component = "system/log/login/index", Icon = "ph:sign-in-duotone", Sort = 1, Enabled = true, Visible = true },
        new SysMenu { Id = 8, ParentId = 68, Type = MenuType.Button, Title = "登录日志-分页", Permission = "GET:/api/v1/sys/log/login/page", Sort = 1, Enabled = true },
        new SysMenu { Id = 69, ParentId = 68, Type = MenuType.Button, Title = "登录日志-清空", Permission = "DELETE:/api/v1/sys/log/login", Sort = 2, Enabled = true },

        // 操作日志页(R3:SysLogController 只读 + 详情 + 清空)。分页码 7、清空码 67。
        new SysMenu { Id = 66, ParentId = 90, Type = MenuType.Menu, Title = "操作日志", Permission = "", Path = "/system/log/op", Component = "system/log/op/index", Icon = "ph:scroll-duotone", Sort = 2, Enabled = true, Visible = true },
        new SysMenu { Id = 7, ParentId = 66, Type = MenuType.Button, Title = "操作日志-分页", Permission = "GET:/api/v1/sys/log/op/page", Sort = 3, Enabled = true },
        new SysMenu { Id = 67, ParentId = 66, Type = MenuType.Button, Title = "操作日志-清空", Permission = "DELETE:/api/v1/sys/log/op", Sort = 4, Enabled = true },
        // 操作日志导出(ParentId=66 操作日志页)
        new SysMenu { Id = 131, ParentId = 66, Type = MenuType.Button, Title = "操作日志-导出",   Permission = "GET:/api/v1/sys/log/op/export",             Sort = 5,  Enabled = true },

        // 异常日志页(B1:SysLogController 只读 + 清空,记未捕获异常)。
        new SysMenu { Id = 116, ParentId = 90, Type = MenuType.Menu, Title = "异常日志", Permission = "", Path = "/system/log/exception", Component = "system/log/exception/index", Icon = "ph:warning-octagon-duotone", Sort = 3, Enabled = true, Visible = true },
        new SysMenu { Id = 117, ParentId = 116, Type = MenuType.Button, Title = "异常日志-分页", Permission = "GET:/api/v1/sys/log/exception/page", Sort = 1, Enabled = true },
        new SysMenu { Id = 118, ParentId = 116, Type = MenuType.Button, Title = "异常日志-清空", Permission = "DELETE:/api/v1/sys/log/exception", Sort = 2, Enabled = true },

        // 在线会话页(R7:SysSessionController 只读 + 强退)。在线列表码 5、强退码 6。
        new SysMenu { Id = 81, ParentId = 90, Type = MenuType.Menu, Title = "在线会话", Permission = "", Path = "/system/session", Component = "system/session/index", Icon = "ph:broadcast-duotone", Sort = 4, Enabled = true, Visible = true },
        new SysMenu { Id = 5, ParentId = 81, Type = MenuType.Button, Title = "在线会话-列表", Permission = "GET:/api/v1/sys/session/online", Sort = 5, Enabled = true },
        new SysMenu { Id = 6, ParentId = 81, Type = MenuType.Button, Title = "强制下线", Permission = "DELETE:/api/v1/sys/session/{sessionid}", Sort = 6, Enabled = true },

        // ═══ 文件管理 ═══════════════════════════════════════════════
        new SysMenu { Id = 30, ParentId = 0, Type = MenuType.Catalog, Title = "文件管理", Permission = "", Icon = "ph:folder-duotone", Sort = 5, Enabled = true, ModuleId = DefaultModuleSeed.BUILTIN_MODULE_ID },

        // 文件管理页(R8:SysFileController 列表 + 上传/下载/删除)。上传码 31、分页码 32、下载 79、删除 80。
        new SysMenu { Id = 78, ParentId = 30, Type = MenuType.Menu, Title = "文件管理", Permission = "", Path = "/system/file", Component = "system/file/index", Icon = "ph:files-duotone", Sort = 1, Enabled = true, Visible = true },
        new SysMenu { Id = 31, ParentId = 78, Type = MenuType.Button, Title = "文件-上传", Permission = "POST:/api/v1/sys/file/upload", Sort = 1, Enabled = true },
        new SysMenu { Id = 32, ParentId = 78, Type = MenuType.Button, Title = "文件-分页", Permission = "GET:/api/v1/sys/file/page", Sort = 2, Enabled = true },
        new SysMenu { Id = 79, ParentId = 78, Type = MenuType.Button, Title = "文件-下载", Permission = "GET:/api/v1/sys/file/{id}/download", Sort = 3, Enabled = true },
        new SysMenu { Id = 80, ParentId = 78, Type = MenuType.Button, Title = "文件-删除", Permission = "DELETE:/api/v1/sys/file/{id}", Sort = 4, Enabled = true },
        new SysMenu { Id = 86, ParentId = 78, Type = MenuType.Button, Title = "文件-批量删除", Permission = "POST:/api/v1/sys/file/batch-delete", Sort = 5, Enabled = true },
        // 分片/断点续传上传(§4 分片上传):init 秒传探测 + chunk 传片 + complete 合并落库。
        new SysMenu { Id = 104, ParentId = 78, Type = MenuType.Button, Title = "文件-分片初始化", Permission = "POST:/api/v1/sys/file/chunk/init", Sort = 6, Enabled = true },
        new SysMenu { Id = 105, ParentId = 78, Type = MenuType.Button, Title = "文件-分片上传", Permission = "POST:/api/v1/sys/file/chunk", Sort = 7, Enabled = true },
        new SysMenu { Id = 106, ParentId = 78, Type = MenuType.Button, Title = "文件-分片完成", Permission = "POST:/api/v1/sys/file/chunk/complete", Sort = 8, Enabled = true },

        // 回收站页(全局软删数据恢复/彻底删除)。挂靠系统运维目录。
        new SysMenu { Id = 110, ParentId = 20, Type = MenuType.Menu, Title = "回收站", Permission = "", Path = "/system/recycle", Component = "system/recycle/index", Icon = "ph:trash-duotone", Sort = 6, Enabled = true, Visible = true },
        new SysMenu { Id = 111, ParentId = 110, Type = MenuType.Button, Title = "回收站-列表", Permission = "GET:/api/v1/sys/recycle/{type}/page", Sort = 33, Enabled = true },
        new SysMenu { Id = 112, ParentId = 110, Type = MenuType.Button, Title = "回收站-恢复", Permission = "POST:/api/v1/sys/recycle/{type}/{id}/restore", Sort = 34, Enabled = true },
        new SysMenu { Id = 113, ParentId = 110, Type = MenuType.Button, Title = "回收站-彻底删除", Permission = "DELETE:/api/v1/sys/recycle/{type}/{id}", Sort = 35, Enabled = true },

        // 服务器监控页(B5:MonitorController 只读快照)。挂靠系统运维目录。
        new SysMenu { Id = 119, ParentId = 20, Type = MenuType.Menu, Title = "服务器监控", Permission = "", Path = "/system/monitor", Component = "system/monitor/index", Icon = "ph:pulse-duotone", Sort = 7, Enabled = true, Visible = true },
        new SysMenu { Id = 120, ParentId = 119, Type = MenuType.Button, Title = "服务器监控-查询", Permission = "GET:/api/v1/sys/monitor/server", Sort = 1, Enabled = true },

        // 缓存管理页(C2:CacheController 定向失效动作)。挂靠系统运维目录。只清不看(缓存含明文 OTP、键含 PII,故无键浏览端点)。
        new SysMenu { Id = 121, ParentId = 20, Type = MenuType.Menu, Title = "缓存管理", Permission = "", Path = "/system/cache", Component = "system/cache/index", Icon = "ph:database-duotone", Sort = 8, Enabled = true, Visible = true },
        new SysMenu { Id = 122, ParentId = 121, Type = MenuType.Button, Title = "缓存-清授权", Permission = "POST:/api/v1/sys/cache/flush-auth", Sort = 1, Enabled = true },
        new SysMenu { Id = 123, ParentId = 121, Type = MenuType.Button, Title = "缓存-清字典", Permission = "POST:/api/v1/sys/cache/flush-dict", Sort = 2, Enabled = true },
        new SysMenu { Id = 124, ParentId = 121, Type = MenuType.Button, Title = "缓存-清配置", Permission = "POST:/api/v1/sys/cache/flush-config", Sort = 3, Enabled = true },
        new SysMenu { Id = 125, ParentId = 121, Type = MenuType.Button, Title = "缓存-重建门户菜单", Permission = "POST:/api/v1/sys/cache/rebuild-portal", Sort = 4, Enabled = true },

        // ═══ 任务调度(自成一个功能域,不再平铺在系统运维下)═══════════
        // 三页原本与系统配置/字典/缓存等八个不相干的页面挤在「系统运维」里,自立门户后
        // 目录名用「任务调度」而非「定时任务」——后者与子菜单重名,菜单树里读着像套娃。
        // 路由与 Component 一律不动(仍 /system/job*),旧链接、已持久化的页签都不受影响。
        new SysMenu { Id = 147, ParentId = 0, Type = MenuType.Catalog, Title = "任务调度", Permission = "", Icon = "ph:timer-duotone", Sort = 3, Enabled = true, ModuleId = DefaultModuleSeed.BUILTIN_MODULE_ID },

        // 定时任务三页(scheduling-ledger §9.3)。
        // 注意 146 挂在 132 页下、Id 却大于 140–145:Id 按取号顺序不按归属排(/handlers 是后补决策),
        // 这正是「接着最大值往后取」纪律的正确形状,不回填空洞。
        new SysMenu { Id = 132, ParentId = 147, Type = MenuType.Menu, Title = "定时任务", Permission = "", Path = "/system/job", Component = "system/job/index", Icon = "ph:clock-countdown-duotone", Sort = 1, Enabled = true, Visible = true },
        new SysMenu { Id = 133, ParentId = 132, Type = MenuType.Button, Title = "任务-分页",     Permission = "GET:/api/v1/sys/job/page", Sort = 1, Enabled = true },
        new SysMenu { Id = 134, ParentId = 132, Type = MenuType.Button, Title = "任务-新增",     Permission = "POST:/api/v1/sys/job", Sort = 2, Enabled = true },
        new SysMenu { Id = 135, ParentId = 132, Type = MenuType.Button, Title = "任务-更新",     Permission = "PUT:/api/v1/sys/job/{id}", Sort = 3, Enabled = true },
        new SysMenu { Id = 136, ParentId = 132, Type = MenuType.Button, Title = "任务-删除",     Permission = "DELETE:/api/v1/sys/job/{id}", Sort = 4, Enabled = true },
        new SysMenu { Id = 137, ParentId = 132, Type = MenuType.Button, Title = "任务-批量删除", Permission = "POST:/api/v1/sys/job/batch-delete", Sort = 5, Enabled = true },
        new SysMenu { Id = 138, ParentId = 132, Type = MenuType.Button, Title = "任务-启停",     Permission = "PUT:/api/v1/sys/job/{id}/enabled", Sort = 6, Enabled = true },
        new SysMenu { Id = 139, ParentId = 132, Type = MenuType.Button, Title = "任务-执行一次", Permission = "POST:/api/v1/sys/job/{id}/run", Sort = 7, Enabled = true },
        new SysMenu { Id = 146, ParentId = 132, Type = MenuType.Button, Title = "任务-处理器清单", Permission = "GET:/api/v1/sys/job/handlers", Sort = 8, Enabled = true },

        new SysMenu { Id = 140, ParentId = 147, Type = MenuType.Menu, Title = "执行记录", Permission = "", Path = "/system/job-log", Component = "system/job-log/index", Icon = "ph:list-checks-duotone", Sort = 2, Enabled = true, Visible = true },
        new SysMenu { Id = 141, ParentId = 140, Type = MenuType.Button, Title = "记录-分页", Permission = "GET:/api/v1/sys/job/log/page", Sort = 1, Enabled = true },
        new SysMenu { Id = 142, ParentId = 140, Type = MenuType.Button, Title = "记录-终止", Permission = "POST:/api/v1/sys/job/log/{id}/kill", Sort = 2, Enabled = true },
        new SysMenu { Id = 143, ParentId = 140, Type = MenuType.Button, Title = "记录-清空", Permission = "POST:/api/v1/sys/job/log/clear", Sort = 3, Enabled = true },

        new SysMenu { Id = 144, ParentId = 147, Type = MenuType.Menu, Title = "任务监控", Permission = "", Path = "/system/job-monitor", Component = "system/job-monitor/index", Icon = "ph:gauge-duotone", Sort = 3, Enabled = true, Visible = true },
        new SysMenu { Id = 145, ParentId = 144, Type = MenuType.Button, Title = "监控-总览", Permission = "GET:/api/v1/sys/job/dashboard", Sort = 1, Enabled = true },

        // ═══ 业务中心(示例业务模块 Id=2)═══════════════════════════
        // 复用现成的 dashboard/biz.vue;工作台是根级 Menu 节点(可挂 ModuleId),Path 与 system 工作台错开。
        new SysMenu { Id = 109, ParentId = 0, Type = MenuType.Menu, Title = "工作台", Permission = "", Path = "/business/workbench", Component = "dashboard/biz", Icon = "ph:squares-four-duotone", Sort = 0, Enabled = true, Visible = true, ModuleId = DefaultModuleSeed.BUSINESS_MODULE_ID },
    ];
}
