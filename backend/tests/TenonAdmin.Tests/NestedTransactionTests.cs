using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SqlSugar;
using TenonAdmin.Core;
using TenonAdmin.Integration;
using TenonAdmin.Services;
using TenonAdmin.SqlSugar;
using TenonAdmin.Workflow;

namespace TenonAdmin.Tests;

/// <summary>
/// 嵌套事务原子性回归锁：验证 <see cref="SqlSugarTransactionExtensions.ExecuteInTransactionAsync"/> 与各业务/仓储路径
/// 在外层已开启事务时不会提前提交或提前回滚外层事务，外层异常时必须完整回滚（含唯一列 <c>_del_{id}</c> 释放）。
/// </summary>
public class NestedTransactionTests
{
    private sealed class SimulatedInnerFailureException(string message) : Exception(message);

    [Fact]
    public async Task ExecuteInTransactionAsync_nested_preserves_outer_transaction_on_success_and_failure()
    {
        using var f = new AdminAppFactory();
        using var scope = f.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<ISqlSugarClient>();
        var positions = sp.GetRequiredService<IRepository<SysPosition>>();

        var outerName = "nested-outer-" + Guid.NewGuid().ToString("N")[..8];
        var innerName = "nested-inner-" + Guid.NewGuid().ToString("N")[..8];

        // 1) 内层成功、外层随后抛异常 → 内层不得提前提交，两笔插入整体回滚
        await Assert.ThrowsAsync<SimulatedInnerFailureException>(() => db.ExecuteInTransactionAsync(async () =>
        {
            var outerTx = db.Ado.Transaction;
            Assert.NotNull(outerTx);

            await positions.InsertAsync(new SysPosition { Name = outerName, Code = outerName, Sort = 1, Enabled = true });
            await db.ExecuteInTransactionAsync(async () =>
            {
                Assert.Same(outerTx, db.Ado.Transaction);
                await positions.InsertAsync(new SysPosition { Name = innerName, Code = innerName, Sort = 2, Enabled = true });
            });

            Assert.Same(outerTx, db.Ado.Transaction);
            throw new SimulatedInnerFailureException("outer boom");
        }));

        Assert.Null(db.Ado.Transaction);
        Assert.False(await positions.AnyAsync(p => p.Code == outerName || p.Code == innerName));

        // 2) 内层抛异常 → 异常原样传播且外层仍保有同一物理事务（由外层最终回滚）
        await db.Ado.BeginTranAsync();
        try
        {
            var outerTx = db.Ado.Transaction;
            Assert.NotNull(outerTx);
            await positions.InsertAsync(new SysPosition { Name = outerName, Code = outerName, Sort = 1, Enabled = true });

            await Assert.ThrowsAsync<SimulatedInnerFailureException>(() => db.ExecuteInTransactionAsync(async () =>
            {
                Assert.Same(outerTx, db.Ado.Transaction);
                await positions.InsertAsync(new SysPosition { Name = innerName, Code = innerName, Sort = 2, Enabled = true });
                throw new SimulatedInnerFailureException("inner boom");
            }));

            // 内层失败不得把外层事务提前 Rollback 成 null
            Assert.Same(outerTx, db.Ado.Transaction);
            await db.Ado.RollbackTranAsync();
        }
        finally
        {
            if (db.Ado.Transaction is not null)
                await db.Ado.RollbackTranAsync();
        }

        Assert.False(await positions.AnyAsync(p => p.Code == outerName || p.Code == innerName));
    }

    [Fact]
    public async Task Repository_DeleteAsync_and_RestoreAsync_with_unique_column_roll_back_with_outer_transaction()
    {
        using var f = new AdminAppFactory();
        using var scope = f.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<ISqlSugarClient>();
        var roleRepo = sp.GetRequiredService<IRepository<SysRole>>();

        var originalCode = "tx-repo-" + Guid.NewGuid().ToString("N")[..8];
        var role = new SysRole { Name = "事务角色", Code = originalCode, Sort = 1, Enabled = true };
        await roleRepo.InsertAsync(role);

        // 1) 外层 UseTranAsync 内软删（触发唯一列 _del_{id} 释放），随后第 2 步失败 → 软删与唯一列后缀全部回滚
        var deleteTran = await db.Ado.UseTranAsync(async () =>
        {
            var outer = db.Ado.Transaction;
            Assert.NotNull(outer);
            var deleted = await roleRepo.DeleteAsync(role.Id);
            Assert.Equal(1, deleted);
            Assert.Same(outer, db.Ado.Transaction);
            throw new SimulatedInnerFailureException("step 2 fail after delete");
        });
        Assert.False(deleteTran.IsSuccess);
        Assert.IsType<SimulatedInnerFailureException>(deleteTran.ErrorException);
        Assert.Null(db.Ado.Transaction);

        var afterDeleteRollback = await roleRepo.AsQueryable().ClearFilter<ISoftDelete>()
            .Where(r => r.Id == role.Id).FirstAsync();
        Assert.NotNull(afterDeleteRollback);
        Assert.False(afterDeleteRollback.IsDelete);
        Assert.Equal(originalCode, afterDeleteRollback.Code);

        // 2) 真正软删后，在外层 UseTranAsync 内 RestoreAsync，随后第 2 步失败 → Restore 与去后缀全部回滚
        await roleRepo.DeleteAsync(role.Id);
        var deletedCode = $"{originalCode}_del_{role.Id}";

        var restoreTran = await db.Ado.UseTranAsync(async () =>
        {
            var outer = db.Ado.Transaction;
            Assert.NotNull(outer);
            var restored = await roleRepo.RestoreAsync(role.Id);
            Assert.Equal(1, restored);
            Assert.Same(outer, db.Ado.Transaction);
            throw new SimulatedInnerFailureException("step 2 fail after restore");
        });
        Assert.False(restoreTran.IsSuccess);
        Assert.IsType<SimulatedInnerFailureException>(restoreTran.ErrorException);
        Assert.Null(db.Ado.Transaction);

        var afterRestoreRollback = await roleRepo.AsQueryable().ClearFilter<ISoftDelete>()
            .Where(r => r.Id == role.Id).FirstAsync();
        Assert.NotNull(afterRestoreRollback);
        Assert.True(afterRestoreRollback.IsDelete);
        Assert.Equal(deletedCode, afterRestoreRollback.Code);
    }

    [Fact]
    public async Task RoleService_DeleteBatchAsync_rolls_back_first_role_and_unique_code_when_second_fails()
    {
        using var f = new AdminAppFactory();
        using var scope = f.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var roles = sp.GetRequiredService<IRoleService>();
        var roleRepo = sp.GetRequiredService<IRepository<SysRole>>();

        var originalCode = "batch-rb-" + Guid.NewGuid().ToString("N")[..8];
        var roleId = await roles.AddAsync(new RoleInput
        {
            Name = "批量回滚角色",
            Code = originalCode,
            Sort = 1,
            Enabled = true,
        });

        // 第 1 个角色软删成功并释放唯一列，第 2 个角色不存在抛 RoleNotFound → 第 1 个必须完整回滚
        var ex = await Assert.ThrowsAsync<AdminException>(() => roles.DeleteBatchAsync([roleId, 999_999_999_999L]));
        Assert.Equal(ErrorCode.RoleNotFound, ex.Code);

        var row = await roleRepo.AsQueryable().ClearFilter<ISoftDelete>()
            .Where(r => r.Id == roleId).FirstAsync();
        Assert.NotNull(row);
        Assert.False(row.IsDelete);
        Assert.Equal(originalCode, row.Code);
    }

    [Fact]
    public async Task RoleService_CopyAsync_rolls_back_cloned_role_and_menus_when_data_scope_fails()
    {
        using var f = new AdminAppFactory
        {
            Overrides = s => s.Replace(ServiceDescriptor.Scoped<IRbacService, FailingDataScopeRbacService>()),
        };
        using var scope = f.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var roles = sp.GetRequiredService<IRoleService>();
        var rbac = sp.GetRequiredService<IRbacService>();
        var roleRepo = sp.GetRequiredService<IRepository<SysRole>>();
        var roleMenuRepo = sp.GetRequiredService<IRepository<SysRoleMenu>>();

        var srcCode = "copy-src-" + Guid.NewGuid().ToString("N")[..8];
        var targetCode = "copy-dst-" + Guid.NewGuid().ToString("N")[..8];
        var srcId = await roles.AddAsync(new RoleInput { Name = "源角色", Code = srcCode, Sort = 1, Enabled = true });
        await rbac.SetRoleMenusAsync(srcId, [10L]);
        await rbac.SetRoleDataScopeAsync(srcId, DataScopeType.OrgAndChildren);
        var beforeMenuCount = await roleMenuRepo.AsQueryable().CountAsync();

        ((FailingDataScopeRbacService)rbac).FailOnSetDataScope = true;

        await Assert.ThrowsAsync<SimulatedInnerFailureException>(() =>
            roles.CopyAsync(srcId, new RoleCopyInput { Code = targetCode, Name = "复制失败角色" }));

        var cloned = await roleRepo.AsQueryable().ClearFilter<ISoftDelete>()
            .Where(r => r.Code == targetCode).FirstAsync();
        Assert.Null(cloned);
        Assert.Equal(1, await roleMenuRepo.AsQueryable().Where(rm => rm.RoleId == srcId).CountAsync());
        Assert.Equal(beforeMenuCount, await roleMenuRepo.AsQueryable().CountAsync());
    }

    [Fact]
    public async Task UserService_DeleteBatchAsync_rolls_back_first_user_and_account_when_second_fails()
    {
        var publisher = new CountingRealtimePublisher();
        using var f = new AdminAppFactory
        {
            Overrides = s =>
            {
                s.Replace(ServiceDescriptor.Singleton<IRealtimePublisher>(publisher));
                s.Replace(ServiceDescriptor.Scoped<ISessionService, FailSecondRevokeSessionService>());
            },
        };
        using var scope = f.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var users = sp.GetRequiredService<IUserService>();
        var userRepo = sp.GetRequiredService<IRepository<SysUser>>();
        var sessionRepo = sp.GetRequiredService<IRepository<SysSession>>();
        var refreshRepo = sp.GetRequiredService<IRepository<SysRefreshToken>>();
        var sessionSvc = (FailSecondRevokeSessionService)sp.GetRequiredService<ISessionService>();

        var acc1 = "batch-u1-" + Guid.NewGuid().ToString("N")[..8];
        var acc2 = "batch-u2-" + Guid.NewGuid().ToString("N")[..8];
        var u1 = await users.AddAsync(new AddUserInput { Account = acc1, Password = "User@123456", Name = "U1", Enabled = true });
        var u2 = await users.AddAsync(new AddUserInput { Account = acc2, Password = "User@123456", Name = "U2", Enabled = true });

        var entity1 = await userRepo.GetByIdAsync(u1.Id);
        Assert.NotNull(entity1);
        var sid = Guid.CreateVersion7().ToString("N");
        await sessionSvc.OpenAsync(entity1!, sid, new TokenPair(
            "acc-1",
            DateTimeOffset.UtcNow.AddMinutes(15),
            "ref-1",
            DateTimeOffset.UtcNow.AddDays(1)));

        sessionSvc.FailOnCall = 2;

        await Assert.ThrowsAsync<SimulatedInnerFailureException>(() => users.DeleteBatchAsync([u1.Id, u2.Id]));

        var row1 = await userRepo.AsQueryable().ClearFilter<ISoftDelete>().Where(u => u.Id == u1.Id).FirstAsync();
        var row2 = await userRepo.AsQueryable().ClearFilter<ISoftDelete>().Where(u => u.Id == u2.Id).FirstAsync();
        Assert.NotNull(row1);
        Assert.NotNull(row2);
        Assert.False(row1.IsDelete);
        Assert.False(row2.IsDelete);
        Assert.Equal(acc1, row1.Account);
        Assert.Equal(acc2, row2.Account);

        var sessionRow = await sessionRepo.GetFirstAsync(s => s.SessionId == sid);
        var refreshRow = await refreshRepo.GetFirstAsync(t => t.SessionId == sid);
        Assert.NotNull(sessionRow);
        Assert.Null(sessionRow!.RevokedAt);
        Assert.NotNull(refreshRow);
        Assert.Equal(RefreshTokenStatus.Active, refreshRow!.Status);
        Assert.True(await sessionSvc.IsActiveAsync(sid));
        Assert.Equal(0, publisher.SessionNotifications);
    }

    [Fact]
    public async Task RoleService_DeleteBatchAsync_defers_cache_invalidation_until_after_commit()
    {
        using var f = new AdminAppFactory
        {
            Overrides = s => s.Replace(ServiceDescriptor.Scoped<IRbacService, ObservingRbacService>()),
        };
        using var scope = f.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<ISqlSugarClient>();
        var roles = sp.GetRequiredService<IRoleService>();
        var rbac = (ObservingRbacService)sp.GetRequiredService<IRbacService>();
        var cache = sp.GetRequiredService<ICacheProvider>();
        var users = sp.GetRequiredService<IUserService>();
        var perms = sp.GetRequiredService<IPermissionProvider>();

        var r1 = await roles.AddAsync(new RoleInput { Name = "R1", Code = "r-cache-1-" + Guid.NewGuid().ToString("N")[..6], Sort = 1, Enabled = true });
        var r2 = await roles.AddAsync(new RoleInput { Name = "R2", Code = "r-cache-2-" + Guid.NewGuid().ToString("N")[..6], Sort = 2, Enabled = true });
        await rbac.SetRoleMenusAsync(r1, [13L]);
        var u = await users.AddAsync(new AddUserInput { Account = "rcu-" + Guid.NewGuid().ToString("N")[..6], Password = "User@123456", Name = "RCU", Enabled = true, RoleIds = [r1] });

        // 先填充该用户的权限缓存
        var initialPerms = await perms.GetPermissionCodesAsync(u.Id);
        Assert.NotEmpty(initialPerms);
        Assert.NotNull(await cache.GetAsync<string[]>(CacheKeys.UserPermissions(u.Id)));

        // 1) 外层失败回滚时，事务内软删期间不得触发缓存失效，回滚后也不得失效
        rbac.RecordObservations(db);
        await Assert.ThrowsAsync<AdminException>(() => roles.DeleteBatchAsync([r1, 999_999_999_999L]));
        Assert.Empty(rbac.ObservedInvalidations);
        Assert.NotNull(await cache.GetAsync<string[]>(CacheKeys.UserPermissions(u.Id)));

        // 2) 批量删除成功提交后，回调在事务外（Transaction == null）统一执行并真正清除旧权限缓存
        await roles.DeleteBatchAsync([r1, r2]);
        Assert.Equal([(r1, false), (r2, false)], rbac.ObservedInvalidations);
        Assert.Null(await cache.GetAsync<string[]>(CacheKeys.UserPermissions(u.Id)));
        Assert.Empty(await perms.GetPermissionCodesAsync(u.Id));
    }

    [Fact]
    public async Task Workflow_dispatchers_reject_nested_active_transaction()
    {
        using var wf = new WorkflowAppFactory();
        _ = wf.CreateClient();
        using var scope = wf.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<ISqlSugarClient>();

        var nodeDispatcher = sp.GetRequiredService<TenonAdmin.Workflow.WfNodeExecutionDispatcher>();
        var outboxDispatcher = sp.GetRequiredService<TenonAdmin.Workflow.WfOutboxDispatcher>();

        await db.ExecuteInTransactionAsync(async () =>
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                nodeDispatcher.RunAsync(1L, "owner-1", TimeSpan.FromSeconds(30), CancellationToken.None));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                outboxDispatcher.RunAsync(1L, CancellationToken.None));
        });
    }

    [Fact]
    public async Task AuthService_ProvisionExternalUserAsync_rolls_back_user_and_roles_when_bind_fails()
    {
        var identity = new ExternalIdentity("prov-tx", "sub-" + Guid.NewGuid().ToString("N")[..8], "Tx User", "tx@example.com");
        using var f = new AdminAppFactory
        {
            Overrides = s =>
            {
                s.AddSingleton<IExternalAuthProvider>(new StubExternalAuthProvider(identity));
                s.Replace(ServiceDescriptor.Scoped<ISysUserExternalService, FailingBindExternalService>());
            },
        };
        using var scope = f.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var roles = sp.GetRequiredService<IRoleService>();
        var roleId = await roles.AddAsync(new RoleInput
        {
            Name = "开户默认角色",
            Code = "prov-role-" + Guid.NewGuid().ToString("N")[..8],
            Sort = 1,
            Enabled = true,
        });

        await sp.GetRequiredService<IConfigService>().SaveValuesAsync(
        [
            new ConfigBatchItem { ConfigKey = "sys.externalauth.prov-tx.provisioning", ConfigValue = "provision" },
            new ConfigBatchItem { ConfigKey = "sys.externalauth.prov-tx.defaultRoleIds", ConfigValue = roleId.ToString() },
        ]);

        var beforeUsers = await sp.GetRequiredService<IRepository<SysUser>>()
            .AsQueryable().ClearFilter<ISoftDelete>().CountAsync();
        var beforeUserRoles = await sp.GetRequiredService<IRepository<SysUserRole>>().AsQueryable().CountAsync();

        await Assert.ThrowsAsync<SimulatedInnerFailureException>(() =>
            sp.GetRequiredService<IAuthService>().LoginByExternalAsync(new ExternalLoginInput
            {
                ProviderCode = "prov-tx",
                Code = "code",
                CodeVerifier = "verifier",
                Nonce = "nonce",
                RedirectUri = "https://app/cb",
            }));

        var afterUsers = await sp.GetRequiredService<IRepository<SysUser>>()
            .AsQueryable().ClearFilter<ISoftDelete>().CountAsync();
        var afterUserRoles = await sp.GetRequiredService<IRepository<SysUserRole>>().AsQueryable().CountAsync();
        Assert.Equal(beforeUsers, afterUsers);
        Assert.Equal(beforeUserRoles, afterUserRoles);
    }

    [Fact]
    public async Task RunAfterCommitAsync_isolates_failures_across_callbacks_inside_and_outside_transaction()
    {
        using var f = new AdminAppFactory();
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();

        // 1) 无活动事务时：前一个回调异常不得阻断后续回调，且单项异常按原异常类型抛出
        var ranOutsideAfterFirstFailure = false;
        var singleEx = await Assert.ThrowsAsync<InvalidOperationException>(() => db.RunAfterCommitAsync(
            () => Task.FromException(new InvalidOperationException("first-failed")),
            () =>
            {
                ranOutsideAfterFirstFailure = true;
                return Task.CompletedTask;
            }));
        Assert.Equal("first-failed", singleEx.Message);
        Assert.True(ranOutsideAfterFirstFailure);

        // 2) 外层事务提交后：全部已注册回调独立执行，多项失败聚合成 AggregateException 且中间成功项仍运行
        var middleRan = false;
        var agg = await Assert.ThrowsAsync<AggregateException>(() => db.ExecuteInTransactionAsync(async () =>
        {
            await db.RunAfterCommitAsync(() => Task.FromException(new InvalidOperationException("cb-1")));
            await db.RunAfterCommitAsync(
                () =>
                {
                    middleRan = true;
                    return Task.CompletedTask;
                },
                () => Task.FromException(new InvalidOperationException("cb-3")));
        }));
        Assert.True(middleRan);
        Assert.Equal(2, agg.InnerExceptions.Count);
    }

    [Fact]
    public async Task SessionService_RevokeAsync_runs_independent_post_commit_cleanup_even_when_cache_remove_fails()
    {
        var publisher = new CountingRealtimePublisher();
        var reauth = new RecordingReauthService();
        var cache = new ThrowingRemoveCacheProvider();

        using var f = new AdminAppFactory
        {
            Overrides = s =>
            {
                s.Replace(ServiceDescriptor.Singleton<ICacheProvider>(cache));
                s.Replace(ServiceDescriptor.Singleton<IRealtimePublisher>(publisher));
                s.Replace(ServiceDescriptor.Scoped<IReauthService>(_ => reauth));
            },
        };

        using var scope = f.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<ISqlSugarClient>();
        var userSvc = sp.GetRequiredService<IUserService>();
        var sessionSvc = sp.GetRequiredService<ISessionService>();
        var sessionRepo = sp.GetRequiredService<IRepository<SysSession>>();

        var addedUser = await userSvc.AddAsync(new AddUserInput
        {
            Account = "rev-iso-" + Guid.NewGuid().ToString("N")[..6],
            Password = "User@123456",
            Name = "RevIso",
            Enabled = true,
        });
        var userEntity = await sp.GetRequiredService<IRepository<SysUser>>().GetByIdAsync(addedUser.Id);
        Assert.NotNull(userEntity);
        var sid = "sid-" + Guid.NewGuid().ToString("N");
        await sessionSvc.OpenAsync(userEntity!, sid, new TokenPair(
            "acc-iso",
            DateTimeOffset.UtcNow.AddMinutes(15),
            "ref-iso-" + Guid.NewGuid().ToString("N"),
            DateTimeOffset.UtcNow.AddDays(1)));

        // 1) 外层事务回滚时：reauth 撤销与实时下线推送不得在事务内或回滚后误触发
        await Assert.ThrowsAsync<SimulatedInnerFailureException>(() => db.ExecuteInTransactionAsync(async () =>
        {
            await sessionSvc.RevokeAsync(sid);
            Assert.Empty(reauth.RevokedSessionIds);
            Assert.Equal(0, publisher.SessionNotifications);
            throw new SimulatedInnerFailureException("abort-revoke");
        }));

        var rowAfterRollback = await sessionRepo.GetFirstAsync(s => s.SessionId == sid);
        Assert.NotNull(rowAfterRollback);
        Assert.Null(rowAfterRollback!.RevokedAt);
        Assert.Empty(reauth.RevokedSessionIds);
        Assert.Equal(0, publisher.SessionNotifications);

        // 2) 提交成功后：即使缓存 Remove 连续抛异常，数据库已提交，且 reauth 撤销与实时推送仍独立完成
        cache.ThrowOnSessionRemove = true;
        await Assert.ThrowsAsync<AggregateException>(() => sessionSvc.RevokeAsync(sid));

        var rowAfterCommit = await sessionRepo.GetFirstAsync(s => s.SessionId == sid);
        Assert.NotNull(rowAfterCommit);
        Assert.NotNull(rowAfterCommit!.RevokedAt);
        Assert.Contains(sid, reauth.RevokedSessionIds);
        Assert.Equal(1, publisher.SessionNotifications);
    }

    [Fact]
    public async Task AuthService_ProvisionExternalUserAsync_preserves_non_duplicate_exceptions_and_lookup_failures()
    {
        var nonDupIdentity = new ExternalIdentity("prov-nond", "sub-nond-" + Guid.NewGuid().ToString("N")[..8], "NonDup", "nd@example.com");
        var lookupFailIdentity = new ExternalIdentity("prov-lfail", "sub-lfail-" + Guid.NewGuid().ToString("N")[..8], "LookupFail", "lf@example.com");
        var probe = new BindProbeExternalServiceBehavior();

        using var f = new AdminAppFactory
        {
            Overrides = s =>
            {
                s.AddSingleton(probe);
                s.AddSingleton<IExternalAuthProvider>(new StubExternalAuthProvider(nonDupIdentity));
                s.AddSingleton<IExternalAuthProvider>(new StubExternalAuthProvider(lookupFailIdentity));
                s.Replace(ServiceDescriptor.Scoped<ISysUserExternalService, ConfigurableBindExternalService>());
            },
        };

        using var scope = f.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var roles = sp.GetRequiredService<IRoleService>();
        var roleId = await roles.AddAsync(new RoleInput
        {
            Name = "竞态回归角色",
            Code = "prov-race-" + Guid.NewGuid().ToString("N")[..8],
            Sort = 1,
            Enabled = true,
        });

        await sp.GetRequiredService<IConfigService>().SaveValuesAsync(
        [
            new ConfigBatchItem { ConfigKey = "sys.externalauth.prov-nond.provisioning", ConfigValue = "provision" },
            new ConfigBatchItem { ConfigKey = "sys.externalauth.prov-nond.defaultRoleIds", ConfigValue = roleId.ToString() },
            new ConfigBatchItem { ConfigKey = "sys.externalauth.prov-lfail.provisioning", ConfigValue = "provision" },
            new ConfigBatchItem { ConfigKey = "sys.externalauth.prov-lfail.defaultRoleIds", ConfigValue = roleId.ToString() },
        ]);

        var usersRepo = sp.GetRequiredService<IRepository<SysUser>>();
        var userRolesRepo = sp.GetRequiredService<IRepository<SysUserRole>>();
        var beforeUsers = await usersRepo.AsQueryable().ClearFilter<ISoftDelete>().CountAsync();
        var beforeUserRoles = await userRolesRepo.AsQueryable().CountAsync();

        // 1) 非唯一键/非 OAuthAlreadyBound 异常：必须原样上抛、完整回滚，且不触发 FindByExternalAsync 兜底查询
        probe.OnBind = () =>
        {
            probe.FindCalls = 0;
            throw new InvalidOperationException("non-duplicate-bind-error");
        };
        probe.OnFind = () => null;
        var ex1 = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            sp.GetRequiredService<IAuthService>().LoginByExternalAsync(new ExternalLoginInput
            {
                ProviderCode = "prov-nond",
                Code = "c1",
                CodeVerifier = "v1",
                Nonce = "n1",
                RedirectUri = "https://app/cb",
            }));
        Assert.Equal("non-duplicate-bind-error", ex1.Message);
        Assert.Equal(0, probe.FindCalls);
        Assert.Equal(beforeUsers, await usersRepo.AsQueryable().ClearFilter<ISoftDelete>().CountAsync());
        Assert.Equal(beforeUserRoles, await userRolesRepo.AsQueryable().CountAsync());

        // 2) OAuthAlreadyBound 并发冲突且兜底回查抛出异常：必须保留原始 OAuthAlreadyBound 异常，不得被回查异常掩盖
        probe.OnFind = () => null;
        probe.OnBind = () =>
        {
            probe.FindCalls = 0;
            probe.OnFind = () => throw new InvalidOperationException("lookup-storage-unavailable");
            throw new AdminException(ErrorCode.OAuthAlreadyBound);
        };
        var ex2 = await Assert.ThrowsAsync<AdminException>(() =>
            sp.GetRequiredService<IAuthService>().LoginByExternalAsync(new ExternalLoginInput
            {
                ProviderCode = "prov-lfail",
                Code = "c2",
                CodeVerifier = "v2",
                Nonce = "n2",
                RedirectUri = "https://app/cb",
            }));
        Assert.Equal(ErrorCode.OAuthAlreadyBound, ex2.Code);
        Assert.Equal(1, probe.FindCalls);
        Assert.Equal(beforeUsers, await usersRepo.AsQueryable().ClearFilter<ISoftDelete>().CountAsync());
        Assert.Equal(beforeUserRoles, await userRolesRepo.AsQueryable().CountAsync());
    }

    [Fact]
    public async Task DeliveryConfirmationService_defers_alert_publication_until_outer_transaction_commits()
    {
        var sink = new CapturingAlertSink();
        using var f = new IntegrationAppFactory
        {
            SchemaNeutral = true,
            Overrides = s => s.AddSingleton<IDeliveryAlertSink>(sink),
        };

        using var scope = f.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<ISqlSugarClient>();
        var confirm = sp.GetRequiredService<IDeliveryConfirmationService>();
        var key = "confirm-tx-" + Guid.NewGuid().ToString("N")[..8];
        var now = DateTime.UtcNow;

        await db.Insertable(new IntegrationDelivery
        {
            DeliveryKey = key,
            Adapter = "stub-cb",
            Operation = "ticket.create",
            PayloadJson = "{}",
            PayloadHash = new string('a', 64),
            Status = DeliveryStatus.AwaitingConfirmation,
            Fence = 1,
            AttemptCount = 1,
            BudgetStartAttempt = 0,
            MaxAttempts = 3,
            NextAttemptAtUtc = now,
            DeadlineAtUtc = now.AddMinutes(10),
        }).ExecuteReturnSnowflakeIdAsync();

        // 1) 外层事务回滚时：事务内状态更新回滚，且失败告警不得发出
        await Assert.ThrowsAsync<SimulatedInnerFailureException>(() => db.ExecuteInTransactionAsync(async () =>
        {
            var outcome = await confirm.ConfirmAsync(new DeliveryConfirmation
            {
                DeliveryKey = key,
                Succeeded = false,
                Adapters = ["stub-cb"],
            });
            Assert.Equal(DeliveryConfirmOutcome.Applied, outcome);
            Assert.Empty(sink.Alerts);
            throw new SimulatedInnerFailureException("abort-confirm");
        }));

        Assert.Empty(sink.Alerts);
        var rowAfterRollback = await db.Queryable<IntegrationDelivery>().Where(d => d.DeliveryKey == key).FirstAsync();
        Assert.Equal(DeliveryStatus.AwaitingConfirmation, rowAfterRollback.Status);

        // 2) 外层事务提交时：事务 lambda 结束前不发告警，提交成功后 RunAfterCommitAsync 触发告警发送
        await db.ExecuteInTransactionAsync(async () =>
        {
            var outcome = await confirm.ConfirmAsync(new DeliveryConfirmation
            {
                DeliveryKey = key,
                Succeeded = false,
                Adapters = ["stub-cb"],
            });
            Assert.Equal(DeliveryConfirmOutcome.Applied, outcome);
            Assert.Empty(sink.Alerts);
        });

        var alert = Assert.Single(sink.Alerts);
        Assert.Equal(key, alert.DeliveryKey);
        Assert.Equal(DeliveryStatus.Failed, alert.Status);
        var rowAfterCommit = await db.Queryable<IntegrationDelivery>().Where(d => d.DeliveryKey == key).FirstAsync();
        Assert.Equal(DeliveryStatus.Failed, rowAfterCommit.Status);
    }

    [Fact]
    public async Task RunAfterCommitAsync_rejects_untracked_raw_outer_transaction_without_firing_side_effects()
    {
        var sink = new CapturingAlertSink();
        using var f = new IntegrationAppFactory
        {
            SchemaNeutral = true,
            Overrides = s => s.AddSingleton<IDeliveryAlertSink>(sink),
        };

        using var scope = f.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<ISqlSugarClient>();
        var confirm = sp.GetRequiredService<IDeliveryConfirmationService>();
        var key = "raw-tx-" + Guid.NewGuid().ToString("N")[..8];
        var now = DateTime.UtcNow;

        await db.Insertable(new IntegrationDelivery
        {
            DeliveryKey = key,
            Adapter = "stub-cb",
            Operation = "ticket.create",
            PayloadJson = "{}",
            PayloadHash = new string('a', 64),
            Status = DeliveryStatus.AwaitingConfirmation,
            Fence = 1,
            AttemptCount = 1,
            BudgetStartAttempt = 0,
            MaxAttempts = 3,
            NextAttemptAtUtc = now,
            DeadlineAtUtc = now.AddMinutes(10),
        }).ExecuteReturnSnowflakeIdAsync();

        // 1) 原生 Ado.BeginTranAsync 未受托管：RunAfterCommitAsync 必须拒绝并阻止回滚前发出告警
        await db.Ado.BeginTranAsync();
        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => confirm.ConfirmAsync(new DeliveryConfirmation
            {
                DeliveryKey = key,
                Succeeded = false,
                Adapters = ["stub-cb"],
            }));
            await db.Ado.RollbackTranAsync();
        }
        finally
        {
            if (db.Ado.Transaction is not null)
                await db.Ado.RollbackTranAsync();
        }

        Assert.Empty(sink.Alerts);
        Assert.Equal(
            DeliveryStatus.AwaitingConfirmation,
            (await db.Queryable<IntegrationDelivery>().Where(d => d.DeliveryKey == key).FirstAsync()).Status);

        // 2) 原生 Ado.UseTranAsync 未受托管：同样阻断提交前副作用并回滚
        var rawTranResult = await db.Ado.UseTranAsync(async () =>
        {
            await confirm.ConfirmAsync(new DeliveryConfirmation
            {
                DeliveryKey = key,
                Succeeded = false,
                Adapters = ["stub-cb"],
            });
        });

        Assert.False(rawTranResult.IsSuccess);
        Assert.IsType<InvalidOperationException>(rawTranResult.ErrorException);
        Assert.Empty(sink.Alerts);
        Assert.Equal(
            DeliveryStatus.AwaitingConfirmation,
            (await db.Queryable<IntegrationDelivery>().Where(d => d.DeliveryKey == key).FirstAsync()).Status);

        // 3) 若调用方在原生事务中捕获异常并强行 Commit，因写操作前置守卫已在写库前失败，库状态与告警仍均保持干净一致
        await db.Ado.BeginTranAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => confirm.ConfirmAsync(new DeliveryConfirmation
        {
            DeliveryKey = key,
            Succeeded = false,
            Adapters = ["stub-cb"],
        }));
        await db.Ado.CommitTranAsync();
        Assert.Empty(sink.Alerts);
        Assert.Equal(
            DeliveryStatus.AwaitingConfirmation,
            (await db.Queryable<IntegrationDelivery>().Where(d => d.DeliveryKey == key).FirstAsync()).Status);

        // 4) RBAC 与 Menu 写操作在原生 BeginTranAsync 中捕获异常并 Commit：写前拦截确保库中授权/菜单及缓存均未受损
        using var adminFactory = new AdminAppFactory();
        using var adminScope = adminFactory.Services.CreateScope();
        var asp = adminScope.ServiceProvider;
        var adb = asp.GetRequiredService<ISqlSugarClient>();
        var roles = asp.GetRequiredService<IRoleService>();
        var rbac = asp.GetRequiredService<IRbacService>();
        var menus = asp.GetRequiredService<IMenuService>();
        var users = asp.GetRequiredService<IUserService>();
        var perms = asp.GetRequiredService<IPermissionProvider>();
        var cache = asp.GetRequiredService<ICacheProvider>();

        var roleId = await roles.AddAsync(new RoleInput { Name = "RawGuardRole", Code = "rg-role-" + Guid.NewGuid().ToString("N")[..6], Sort = 1, Enabled = true });
        var menuId = await menus.CreateAsync(new MenuInput
        {
            ParentId = 0,
            Type = MenuType.Button,
            Title = "原始守卫菜单",
            Permission = "GET:/api/v1/sys/raw-guard",
            Sort = 99,
            Enabled = true,
            Visible = true,
        });
        await rbac.SetRoleMenusAsync(roleId, [menuId]);
        var uOut = await users.AddAsync(new AddUserInput { Account = "rg-user-" + Guid.NewGuid().ToString("N")[..6], Password = "User@123456", Name = "RG", Enabled = true, RoleIds = [roleId] });
        Assert.NotEmpty(await perms.GetPermissionCodesAsync(uOut.Id));

        await adb.Ado.BeginTranAsync();
        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => rbac.SetRoleMenusAsync(roleId, []));
            await Assert.ThrowsAsync<InvalidOperationException>(() => menus.UpdateAsync(menuId, new MenuInput
            {
                ParentId = 0,
                Type = MenuType.Button,
                Title = "篡改后标题",
                Permission = "GET:/api/v1/sys/raw-guard-mutated",
                Sort = 99,
                Enabled = true,
                Visible = true,
            }));
            await adb.Ado.CommitTranAsync();
        }
        finally
        {
            if (adb.Ado.Transaction is not null)
                await adb.Ado.RollbackTranAsync();
        }

        Assert.Equal([menuId], (await rbac.GetRoleMenuIdsAsync(roleId)).ToArray());
        Assert.Equal("原始守卫菜单", (await adb.Queryable<SysMenu>().Where(m => m.Id == menuId).FirstAsync()).Title);
        Assert.NotNull(await cache.GetAsync<string[]>(CacheKeys.UserPermissions(uOut.Id)));

        // 5) 组合入口(UserService/RoleService.CopyAsync/AuthService)在原生 BeginTranAsync 中捕获异常并强行 Commit：
        //    首次写入前即被前置守卫拦截，不得留下无关联用户、空复制角色、自动开户用户或游离会话
        var extIdentity = new ExternalIdentity("raw-ext-guard", "sub-raw-ext-" + Guid.NewGuid().ToString("N")[..6], "RawExt", "rawext@example.com");
        var unboundExtIdentity = new ExternalIdentity("raw-ext-guard", "sub-raw-unbound-" + Guid.NewGuid().ToString("N")[..6], "RawUnbound", "rawunbound@example.com");
        using var compFactory = new AdminAppFactory
        {
            Overrides = s =>
            {
                s.AddSingleton<IExternalAuthProvider>(new StubExternalAuthProvider(extIdentity));
                s.Replace(ServiceDescriptor.Scoped<IAuthService, DirectProvisionProbeAuthService>());
            },
        };
        using var compScope = compFactory.Services.CreateScope();
        var csp = compScope.ServiceProvider;
        var cdb = csp.GetRequiredService<ISqlSugarClient>();
        var cUsers = csp.GetRequiredService<IUserService>();
        var cRoles = csp.GetRequiredService<IRoleService>();
        var cAuth = (DirectProvisionProbeAuthService)csp.GetRequiredService<IAuthService>();
        var userToKeep = await cUsers.AddAsync(new AddUserInput { Account = "raw-keep-" + Guid.NewGuid().ToString("N")[..6], Password = "User@123456", Name = "Keep", Enabled = true });
        var roleToKeep = await cRoles.AddAsync(new RoleInput { Name = "RawKeepRole", Code = "rkr-" + Guid.NewGuid().ToString("N")[..6], Sort = 1, Enabled = true });
        await csp.GetRequiredService<ISysUserExternalService>().BindAsync(userToKeep.Id, extIdentity);
        await csp.GetRequiredService<IConfigService>().SaveValuesAsync(
        [
            new ConfigBatchItem { ConfigKey = "sys.externalauth.raw-ext-guard.provisioning", ConfigValue = "provision" },
            new ConfigBatchItem { ConfigKey = "sys.externalauth.raw-ext-guard.defaultRoleIds", ConfigValue = roleToKeep.ToString() },
        ]);

        var usersBefore = await cdb.Queryable<SysUser>().ClearFilter<ISoftDelete>().CountAsync();
        var extBefore = await cdb.Queryable<SysUserExternal>().ClearFilter<ISoftDelete>().CountAsync();
        var userRolesBefore = await cdb.Queryable<SysUserRole>().CountAsync();
        var rolesBefore = await cdb.Queryable<SysRole>().ClearFilter<ISoftDelete>().CountAsync();
        var sessionsBefore = await cdb.Queryable<SysSession>().CountAsync();

        await cdb.Ado.BeginTranAsync();
        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => cUsers.AddAsync(new AddUserInput
            {
                Account = "raw-ghost-" + Guid.NewGuid().ToString("N")[..6],
                Password = "User@123456",
                Name = "Ghost",
                Enabled = true,
                RoleIds = [roleToKeep],
            }));
            await Assert.ThrowsAsync<InvalidOperationException>(() => cUsers.DeleteAsync(userToKeep.Id));
            await Assert.ThrowsAsync<InvalidOperationException>(() => cRoles.CopyAsync(roleToKeep));
            await Assert.ThrowsAsync<InvalidOperationException>(() => cAuth.LoginByExternalIdentityAsync(extIdentity));
            await Assert.ThrowsAsync<InvalidOperationException>(() => cAuth.LoginByExternalIdentityAsync(unboundExtIdentity));
            await Assert.ThrowsAsync<InvalidOperationException>(() => cAuth.InvokeProvisionExternalUserAsync(unboundExtIdentity));
            await cdb.Ado.CommitTranAsync();
        }
        finally
        {
            if (cdb.Ado.Transaction is not null)
                await cdb.Ado.RollbackTranAsync();
        }

        Assert.Equal(usersBefore, await cdb.Queryable<SysUser>().ClearFilter<ISoftDelete>().CountAsync());
        Assert.Equal(extBefore, await cdb.Queryable<SysUserExternal>().ClearFilter<ISoftDelete>().CountAsync());
        Assert.Equal(userRolesBefore, await cdb.Queryable<SysUserRole>().CountAsync());
        Assert.Equal(rolesBefore, await cdb.Queryable<SysRole>().ClearFilter<ISoftDelete>().CountAsync());
        Assert.Equal(sessionsBefore, await cdb.Queryable<SysSession>().CountAsync());
        var keptUser = await cdb.Queryable<SysUser>().Where(u => u.Id == userToKeep.Id).FirstAsync();
        Assert.NotNull(keptUser);
        Assert.False(keptUser!.IsDelete);
    }

    [Fact]
    public async Task TryExecuteInTransactionAsync_reports_committed_vs_rolled_back_and_after_commit_failure()
    {
        using var f = new AdminAppFactory();
        using var scope = f.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<ISqlSugarClient>();
        var positions = sp.GetRequiredService<IRepository<SysPosition>>();

        // 1) 正常提交
        var pOk = "try-ok-" + Guid.NewGuid().ToString("N")[..6];
        var okAttempt = await db.TryExecuteInTransactionAsync(() => positions.InsertAsync(new SysPosition { Name = pOk, Code = pOk, Sort = 1 }));
        Assert.True(okAttempt.IsSuccess);
        Assert.True(okAttempt.Committed);
        Assert.False(okAttempt.RolledBack);
        Assert.Null(okAttempt.Exception);
        Assert.Null(okAttempt.AfterCommitException);

        // 2) 事务体异常回滚
        var pRb = "try-rb-" + Guid.NewGuid().ToString("N")[..6];
        var rbAttempt = await db.TryExecuteInTransactionAsync(async () =>
        {
            await positions.InsertAsync(new SysPosition { Name = pRb, Code = pRb, Sort = 2 });
            throw new SimulatedInnerFailureException("tx-body-fail");
        });
        Assert.False(rbAttempt.IsSuccess);
        Assert.False(rbAttempt.Committed);
        Assert.True(rbAttempt.RolledBack);
        Assert.IsType<SimulatedInnerFailureException>(rbAttempt.Exception);
        Assert.Null(rbAttempt.AfterCommitException);
        Assert.False(await positions.AnyAsync(p => p.Code == pRb));

        // 3) 嵌套参与既有外层事务失败时：内层不得提前回滚（Committed == false, RolledBack == false），
        //    同时将托管外层事务标记为 RollbackOnly，外层即便吞掉异常也禁止提交部分写入。
        TransactionAttemptResult nestedAttempt = default;
        var pNested = "try-nested-" + Guid.NewGuid().ToString("N")[..6];
        var doomedEx = await Assert.ThrowsAsync<InvalidOperationException>(() => db.ExecuteInTransactionAsync(async () =>
        {
            await positions.InsertAsync(new SysPosition { Name = pNested, Code = pNested, Sort = 3 });
            nestedAttempt = await db.TryExecuteInTransactionAsync(() =>
                throw new SimulatedInnerFailureException("nested-fail"));
        }));
        Assert.False(nestedAttempt.IsSuccess);
        Assert.False(nestedAttempt.Committed);
        Assert.False(nestedAttempt.RolledBack);
        Assert.IsType<SimulatedInnerFailureException>(nestedAttempt.Exception);
        Assert.IsType<SimulatedInnerFailureException>(doomedEx.InnerException);
        Assert.False(await positions.AnyAsync(p => p.Code == pNested));

        // 4) 物理事务提交成功、但提交后回调失败：Committed == true、RolledBack == false、AfterCommitException 非空，写库结果保留
        var pAfter = "try-after-" + Guid.NewGuid().ToString("N")[..6];
        var afterAttempt = await db.TryExecuteInTransactionAsync(async () =>
        {
            await positions.InsertAsync(new SysPosition { Name = pAfter, Code = pAfter, Sort = 4 });
            await db.RunAfterCommitAsync(() => Task.FromException(new InvalidOperationException("after-commit-boom")));
        });
        Assert.False(afterAttempt.IsSuccess);
        Assert.True(afterAttempt.Committed);
        Assert.False(afterAttempt.RolledBack);
        Assert.IsType<InvalidOperationException>(afterAttempt.AfterCommitException);
        Assert.Same(afterAttempt.AfterCommitException, afterAttempt.Exception);
        Assert.True(await positions.AnyAsync(p => p.Code == pAfter));

        // 5) BeginTranAsync 开启事务失败：委托不得执行，Committed == false、RolledBack == false，保留原始异常
        var brokenDb = new SqlSugarClient(new ConnectionConfig
        {
            DbType = global::SqlSugar.DbType.Sqlite,
            ConnectionString = $"Data Source={Path.Combine(Path.GetTempPath(), "tenon-missing-dir-" + Guid.NewGuid().ToString("N"), "broken.db")}",
            IsAutoCloseConnection = true,
        });
        var bodyRan = false;
        var beginFailAttempt = await brokenDb.TryExecuteInTransactionAsync(() =>
        {
            bodyRan = true;
            return Task.CompletedTask;
        });
        Assert.False(bodyRan);
        Assert.False(beginFailAttempt.IsSuccess);
        Assert.False(beginFailAttempt.Committed);
        Assert.False(beginFailAttempt.RolledBack);
        Assert.NotNull(beginFailAttempt.Exception);
        Assert.Null(beginFailAttempt.AfterCommitException);
    }

    [Fact]
    public async Task AuthService_ProvisionExternalUserAsync_recovers_winner_on_account_insert_unique_key_race()
    {
        var identity = new ExternalIdentity("prov-accrace", "sub-accrace-" + Guid.NewGuid().ToString("N")[..8], "Race User", "raceuser@example.com");
        var raceController = new AccountRaceController();

        using var f = new AdminAppFactory
        {
            Overrides = s =>
            {
                s.AddSingleton(raceController);
                s.AddSingleton<IExternalAuthProvider>(new StubExternalAuthProvider(identity));
                s.Replace(ServiceDescriptor.Scoped<IAuthService, RacingAccountProvisionAuthService>());
            },
        };

        using var scope = f.Services.CreateScope();
        var sp = scope.ServiceProvider;
        await sp.GetRequiredService<IConfigService>().SaveValuesAsync(
        [
            new ConfigBatchItem { ConfigKey = "sys.externalauth.prov-accrace.provisioning", ConfigValue = "provision" },
        ]);

        var db = sp.GetRequiredService<ISqlSugarClient>();
        var usersRepo = sp.GetRequiredService<IRepository<SysUser>>();
        var extRepo = sp.GetRequiredService<IRepository<SysUserExternal>>();
        SysUser? winner = null;

        // 当新开户已算出可用账号、即将进入 TryExecuteInTransactionAsync 插入 SysUser 前，
        // 模拟胜出请求先提交同账号用户与同 (Provider, Subject) 绑定，使当前事务在 users.InsertAsync 阶段撞库唯一键。
        raceController.OnGeneratedAccount = async account =>
        {
            winner = new SysUser
            {
                Account = account,
                Password = "winner-password-hash",
                Name = "Winner",
                Enabled = true,
            };
            await usersRepo.InsertAsync(winner);
            await extRepo.InsertAsync(new SysUserExternal
            {
                UserId = winner.Id,
                Provider = identity.Provider,
                Subject = identity.Subject,
                DisplayName = identity.DisplayName,
            });
        };

        var loginOutput = await sp.GetRequiredService<IAuthService>().LoginByExternalAsync(new ExternalLoginInput
        {
            ProviderCode = "prov-accrace",
            Code = "code",
            CodeVerifier = "verifier",
            Nonce = "nonce",
            RedirectUri = "https://app/cb",
        });

        Assert.NotNull(winner);
        Assert.Equal(winner!.Id, loginOutput.UserId);
        Assert.Equal(winner.Account, loginOutput.Account);
        Assert.Equal(1, await db.Queryable<SysUser>().ClearFilter<ISoftDelete>().Where(u => u.Account == winner.Account).CountAsync());
    }

    [Fact]
    public async Task SessionService_RevokeAllForUserAsync_and_RbacService_isolate_batch_cache_failures()
    {
        var publisher = new CountingRealtimePublisher();
        var reauth = new RecordingReauthService();
        var cache = new ThrowingRemoveCacheProvider();

        using var f = new AdminAppFactory
        {
            Overrides = s =>
            {
                s.Replace(ServiceDescriptor.Singleton<ICacheProvider>(cache));
                s.Replace(ServiceDescriptor.Singleton<IRealtimePublisher>(publisher));
                s.Replace(ServiceDescriptor.Scoped<IReauthService>(_ => reauth));
            },
        };

        using var scope = f.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var roles = sp.GetRequiredService<IRoleService>();
        var rbac = sp.GetRequiredService<IRbacService>();
        var perms = sp.GetRequiredService<IPermissionProvider>();
        var userSvc = sp.GetRequiredService<IUserService>();
        var userRepo = sp.GetRequiredService<IRepository<SysUser>>();
        var sessionSvc = sp.GetRequiredService<ISessionService>();
        var sessionRepo = sp.GetRequiredService<IRepository<SysSession>>();

        // 1) RevokeAllForUserAsync 多会话：首条会话缓存删除失败不得阻断第二条会话下线通知及 reauth.RevokeAllForUserAsync
        var u1Out = await userSvc.AddAsync(new AddUserInput { Account = "iso-u1-" + Guid.NewGuid().ToString("N")[..6], Password = "User@123456", Name = "U1", Enabled = true });
        var u1 = await userRepo.GetByIdAsync(u1Out.Id);
        var sid1 = "batch-sid-1-" + Guid.NewGuid().ToString("N");
        var sid2 = "batch-sid-2-" + Guid.NewGuid().ToString("N");
        await sessionSvc.OpenAsync(u1!, sid1, new TokenPair("a1", DateTimeOffset.UtcNow.AddMinutes(15), "r1-" + Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow.AddDays(1)));
        await sessionSvc.OpenAsync(u1!, sid2, new TokenPair("a2", DateTimeOffset.UtcNow.AddMinutes(15), "r2-" + Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow.AddDays(1)));

        cache.ThrowPredicate = key => key == CacheKeys.Session(sid1);
        await Assert.ThrowsAsync<InvalidOperationException>(() => sessionSvc.RevokeAllForUserAsync(u1!.Id));
        cache.ThrowPredicate = null;

        Assert.NotNull((await sessionRepo.GetFirstAsync(s => s.SessionId == sid1))!.RevokedAt);
        Assert.NotNull((await sessionRepo.GetFirstAsync(s => s.SessionId == sid2))!.RevokedAt);
        Assert.Equal(2, publisher.SessionNotifications);
        Assert.Contains(u1!.Id, reauth.RevokedAllUsers);

        // 2) RbacService 批量缓存清理：u1 权限键删缓存抛异常时，u2 权限缓存与双方数据范围缓存仍须继续清理
        var roleId = await roles.AddAsync(new RoleInput { Name = "IsoRole", Code = "iso-role-" + Guid.NewGuid().ToString("N")[..6], Sort = 1, Enabled = true });
        await rbac.SetRoleMenusAsync(roleId, [13L]);
        var u2Out = await userSvc.AddAsync(new AddUserInput { Account = "iso-u2-" + Guid.NewGuid().ToString("N")[..6], Password = "User@123456", Name = "U2", Enabled = true });
        await rbac.SetUserRolesAsync(u1.Id, [roleId]);
        await rbac.SetUserRolesAsync(u2Out.Id, [roleId]);

        Assert.NotEmpty(await perms.GetPermissionCodesAsync(u1.Id));
        Assert.NotEmpty(await perms.GetPermissionCodesAsync(u2Out.Id));
        var scopeProvider = sp.GetRequiredService<IDataScopeProvider>();
        await scopeProvider.ResolveAsync(u1.Id);
        await scopeProvider.ResolveAsync(u2Out.Id);
        Assert.NotNull(await cache.GetAsync<DataScopeResult>(CacheKeys.UserDataScope(u1.Id)));
        Assert.NotNull(await cache.GetAsync<DataScopeResult>(CacheKeys.UserDataScope(u2Out.Id)));

        cache.ThrowPredicate = key => key == CacheKeys.UserPermissions(u1.Id);
        await Assert.ThrowsAsync<InvalidOperationException>(() => rbac.InvalidateByRoleAsync(roleId));
        cache.ThrowPredicate = null;

        Assert.Null(await cache.GetAsync<string[]>(CacheKeys.UserPermissions(u2Out.Id)));
        Assert.Null(await cache.GetAsync<DataScopeResult>(CacheKeys.UserDataScope(u1.Id)));
        Assert.Null(await cache.GetAsync<DataScopeResult>(CacheKeys.UserDataScope(u2Out.Id)));
    }

    [Fact]
    public async Task MenuService_OrgService_defer_cache_invalidation_and_DeliveryDispatcher_rejects_active_transaction()
    {
        using var adminFactory = new AdminAppFactory();
        using (var scope = adminFactory.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            var db = sp.GetRequiredService<ISqlSugarClient>();
            var menus = sp.GetRequiredService<IMenuService>();
            var roles = sp.GetRequiredService<IRoleService>();
            var rbac = sp.GetRequiredService<IRbacService>();
            var users = sp.GetRequiredService<IUserService>();
            var perms = sp.GetRequiredService<IPermissionProvider>();
            var orgs = sp.GetRequiredService<IOrgService>();
            var cache = sp.GetRequiredService<ICacheProvider>();

            var roleId = await roles.AddAsync(new RoleInput { Name = "MenuOrgRole", Code = "mo-role-" + Guid.NewGuid().ToString("N")[..6], Sort = 1, Enabled = true });
            var menuId = await menus.CreateAsync(new MenuInput
            {
                ParentId = 0,
                Type = MenuType.Button,
                Title = "可更新菜单",
                Permission = "GET:/api/v1/sys/mo-probe",
                Sort = 99,
                Enabled = true,
                Visible = true,
            });
            await rbac.SetRoleMenusAsync(roleId, [menuId]);
            var uOut = await users.AddAsync(new AddUserInput { Account = "mo-user-" + Guid.NewGuid().ToString("N")[..6], Password = "User@123456", Name = "MO", Enabled = true, RoleIds = [roleId] });

            // 预热权限缓存与数据范围缓存，并记录初始 PortalGeneration
            Assert.NotEmpty(await perms.GetPermissionCodesAsync(uOut.Id));
            var scopeKey = CacheKeys.UserDataScope(uOut.Id);
            await sp.GetRequiredService<IDataScopeProvider>().ResolveAsync(uOut.Id);
            Assert.NotNull(await cache.GetAsync<DataScopeResult>(scopeKey));
            var portalBeforeRollback = await cache.GetAsync<long>(CacheKeys.PortalGeneration);

            // 1) 外层事务回滚时：MenuService.UpdateAsync 与 OrgService.AddAsync 不得提前清除缓存
            await Assert.ThrowsAsync<SimulatedInnerFailureException>(() => db.ExecuteInTransactionAsync(async () =>
            {
                await menus.UpdateAsync(menuId, new MenuInput
                {
                    ParentId = 0,
                    Type = MenuType.Button,
                    Title = "未提交菜单",
                    Permission = "GET:/api/v1/sys/mo-probe-changed",
                    Sort = 99,
                    Enabled = true,
                    Visible = true,
                });
                await orgs.AddAsync(new OrgInput
                {
                    ParentId = 0,
                    Name = "未提交机构",
                    Code = "mo-org-rb-" + Guid.NewGuid().ToString("N")[..6],
                    Enabled = true,
                });

                Assert.NotNull(await cache.GetAsync<string[]>(CacheKeys.UserPermissions(uOut.Id)));
                Assert.NotNull(await cache.GetAsync<DataScopeResult>(scopeKey));
                Assert.Equal(portalBeforeRollback, await cache.GetAsync<long>(CacheKeys.PortalGeneration));
                throw new SimulatedInnerFailureException("abort-menu-org");
            }));

            Assert.NotNull(await cache.GetAsync<string[]>(CacheKeys.UserPermissions(uOut.Id)));
            Assert.NotNull(await cache.GetAsync<DataScopeResult>(scopeKey));
            Assert.Equal(portalBeforeRollback, await cache.GetAsync<long>(CacheKeys.PortalGeneration));

            // 2) 外层事务提交后：提交前仍不失效，提交后统一失效
            await db.ExecuteInTransactionAsync(async () =>
            {
                await menus.UpdateAsync(menuId, new MenuInput
                {
                    ParentId = 0,
                    Type = MenuType.Button,
                    Title = "已提交菜单",
                    Permission = "GET:/api/v1/sys/mo-probe-committed",
                    Sort = 99,
                    Enabled = true,
                    Visible = true,
                });
                await orgs.AddAsync(new OrgInput
                {
                    ParentId = 0,
                    Name = "已提交机构",
                    Code = "mo-org-ok-" + Guid.NewGuid().ToString("N")[..6],
                    Enabled = true,
                });

                Assert.NotNull(await cache.GetAsync<string[]>(CacheKeys.UserPermissions(uOut.Id)));
                Assert.NotNull(await cache.GetAsync<DataScopeResult>(scopeKey));
            });

            Assert.Null(await cache.GetAsync<string[]>(CacheKeys.UserPermissions(uOut.Id)));
            Assert.Null(await cache.GetAsync<DataScopeResult>(scopeKey));
            Assert.True(await cache.GetAsync<long>(CacheKeys.PortalGeneration) > portalBeforeRollback);
        }

        // 3) DeliveryDispatcher.RunOnceAsync 禁止在已有活动事务内调用
        using var integrationFactory = new IntegrationAppFactory { SchemaNeutral = true };
        using var itgScope = integrationFactory.Services.CreateScope();
        var itgDb = itgScope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        var dispatcher = itgScope.ServiceProvider.GetRequiredService<IDeliveryDispatcher>();

        await itgDb.ExecuteInTransactionAsync(async () =>
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => dispatcher.RunOnceAsync());
        });
    }

    [Fact]
    public async Task UserService_ResetPasswordAsync_and_SetEnabledAsync_roll_back_user_changes_when_session_revoke_fails()
    {
        using var f = new AdminAppFactory
        {
            Overrides = s => s.Replace(ServiceDescriptor.Scoped<ISessionService, FailSecondRevokeSessionService>()),
        };

        using var scope = f.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var userSvc = sp.GetRequiredService<IUserService>();
        var userRepo = sp.GetRequiredService<IRepository<SysUser>>();
        var sessionSvc = (FailSecondRevokeSessionService)sp.GetRequiredService<ISessionService>();

        var uOut = await userSvc.AddAsync(new AddUserInput
        {
            Account = "atomic-usr-" + Guid.NewGuid().ToString("N")[..6],
            Password = "User@123456",
            Name = "AtomicUser",
            Enabled = true,
        });
        var before = await userRepo.GetByIdAsync(uOut.Id);
        Assert.NotNull(before);
        before!.MustChangePassword = false;
        await userRepo.UpdateAsync(before);
        var originalHash = before.Password;

        // 1) ResetPasswordAsync 中会话吊销失败 → 口令哈希与 MustChangePassword 整体回滚
        sessionSvc.ResetCalls(failOnCall: 1);
        await Assert.ThrowsAsync<SimulatedInnerFailureException>(() => userSvc.ResetPasswordAsync(uOut.Id, "Reset@123456"));
        var afterResetFail = await userRepo.GetByIdAsync(uOut.Id);
        Assert.NotNull(afterResetFail);
        Assert.Equal(originalHash, afterResetFail!.Password);
        Assert.False(afterResetFail.MustChangePassword);

        // 2) SetEnabledAsync(false) 中会话吊销失败 → Enabled 状态整体回滚仍为 true
        sessionSvc.ResetCalls(failOnCall: 1);
        await Assert.ThrowsAsync<SimulatedInnerFailureException>(() => userSvc.SetEnabledAsync(uOut.Id, false));
        var afterDisableFail = await userRepo.GetByIdAsync(uOut.Id);
        Assert.NotNull(afterDisableFail);
        Assert.True(afterDisableFail!.Enabled);

        // 3) ResetPasswordAsync 数据库写库与会话吊销已提交、仅清会话缓存回调失败时：
        //    仍然执行同事务内的 loginLock.ResetAsync 并交付新随机口令
        var lockRecorder = new RecordingLoginLockService();
        var cache = new ThrowingRemoveCacheProvider();
        using var f3 = new AdminAppFactory
        {
            Overrides = s =>
            {
                s.Replace(ServiceDescriptor.Singleton<ICacheProvider>(cache));
                s.Replace(ServiceDescriptor.Scoped<ILoginLockService>(_ => lockRecorder));
            },
        };
        using var scope3 = f3.Services.CreateScope();
        var sp3 = scope3.ServiceProvider;
        var userSvc3 = sp3.GetRequiredService<IUserService>();
        var userRepo3 = sp3.GetRequiredService<IRepository<SysUser>>();
        var sessionSvc3 = sp3.GetRequiredService<ISessionService>();
        var sessionRepo3 = sp3.GetRequiredService<IRepository<SysSession>>();

        var u3Out = await userSvc3.AddAsync(new AddUserInput { Account = "reset-iso-" + Guid.NewGuid().ToString("N")[..6], Password = "User@123456", Name = "ResetIso", Enabled = true });
        var u3Entity = await userRepo3.GetByIdAsync(u3Out.Id);
        var oldHash3 = u3Entity!.Password;
        var sid3 = "sid-reset-" + Guid.NewGuid().ToString("N");
        await sessionSvc3.OpenAsync(u3Entity, sid3, new TokenPair("a", DateTimeOffset.UtcNow.AddMinutes(15), "r-" + Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow.AddDays(1)));

        cache.ThrowOnSessionRemove = true;
        var issuedPassword = await userSvc3.ResetPasswordAsync(u3Out.Id, null);
        cache.ThrowOnSessionRemove = false;

        Assert.False(string.IsNullOrWhiteSpace(issuedPassword));
        Assert.NotEqual(oldHash3, (await userRepo3.GetByIdAsync(u3Out.Id))!.Password);
        Assert.NotNull((await sessionRepo3.GetFirstAsync(s => s.SessionId == sid3))!.RevokedAt);
        Assert.Contains(u3Entity.Account, lockRecorder.ResetAccounts);

        // 4) ResetPasswordAsync 嵌套在外层 ExecuteInTransactionAsync 中、且提交后清理失败时：
        //    保持与独立调用一致，外层正常提交且交付明文新口令；若外层在提交前抛异常则整体回滚且不解除锁定。
        lockRecorder.ResetAccounts.Clear();
        var db3 = sp3.GetRequiredService<ISqlSugarClient>();
        var sid4 = "sid-reset-nested-" + Guid.NewGuid().ToString("N");
        await sessionSvc3.OpenAsync(u3Entity, sid4, new TokenPair("a4", DateTimeOffset.UtcNow.AddMinutes(15), "r4-" + Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow.AddDays(1)));
        var hashBeforeNestedCommit = (await userRepo3.GetByIdAsync(u3Out.Id))!.Password;

        cache.ThrowOnSessionRemove = true;
        var nestedIssued = await db3.ExecuteInTransactionAsync(() => userSvc3.ResetPasswordAsync(u3Out.Id, null));
        cache.ThrowOnSessionRemove = false;

        Assert.False(string.IsNullOrWhiteSpace(nestedIssued));
        var hashAfterNestedCommit = (await userRepo3.GetByIdAsync(u3Out.Id))!.Password;
        Assert.NotEqual(hashBeforeNestedCommit, hashAfterNestedCommit);
        Assert.NotNull((await sessionRepo3.GetFirstAsync(s => s.SessionId == sid4))!.RevokedAt);
        Assert.Contains(u3Entity.Account, lockRecorder.ResetAccounts);

        lockRecorder.ResetAccounts.Clear();
        var sid5 = "sid-reset-nested-rb-" + Guid.NewGuid().ToString("N");
        await sessionSvc3.OpenAsync(u3Entity, sid5, new TokenPair("a5", DateTimeOffset.UtcNow.AddMinutes(15), "r5-" + Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow.AddDays(1)));
        await Assert.ThrowsAsync<SimulatedInnerFailureException>(() => db3.ExecuteInTransactionAsync(async () =>
        {
            _ = await userSvc3.ResetPasswordAsync(u3Out.Id, null);
            throw new SimulatedInnerFailureException("abort-nested-reset");
        }));
        Assert.Equal(hashAfterNestedCommit, (await userRepo3.GetByIdAsync(u3Out.Id))!.Password);
        Assert.Null((await sessionRepo3.GetFirstAsync(s => s.SessionId == sid5))!.RevokedAt);
        Assert.DoesNotContain(u3Entity.Account, lockRecorder.ResetAccounts);
    }

    [Fact]
    public async Task WorkflowEngine_in_managed_outer_transaction_dispatches_notifications_only_after_commit()
    {
        var capturing = new WorkflowNotifierTests.CapturingWorkflowNotifier();
        using var f = new WorkflowAppFactory
        {
            Overrides = s => s.Replace(ServiceDescriptor.Singleton<IWorkflowNotifier>(capturing)),
        };
        _ = f.CreateClient();

        using var scope = f.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<ISqlSugarClient>();
        var userSvc = sp.GetRequiredService<IUserService>();
        var engine = sp.GetRequiredService<IWorkflowEngine>();

        var starter = await userSvc.AddAsync(new AddUserInput { Account = "wf-tx-start-" + Guid.NewGuid().ToString("N")[..6], Password = "User@123456", Name = "Start", Enabled = true });
        var approver = await userSvc.AddAsync(new AddUserInput { Account = "wf-tx-app-" + Guid.NewGuid().ToString("N")[..6], Password = "User@123456", Name = "Approve", Enabled = true });

        var model = new
        {
            version = 1,
            root = new
            {
                id = "start",
                type = "start",
                name = "",
                next = new
                {
                    id = "approve-1",
                    type = "approval",
                    name = "审批",
                    props = new
                    {
                        assignee = new
                        {
                            provider = "user",
                            @params = new Dictionary<string, object> { ["userIds"] = new[] { approver.Id } },
                        },
                        mode = "seq",
                    },
                    next = (object?)null,
                },
            },
        };

        var version = new WfDefinitionVersion
        {
            DefinitionId = Random.Shared.NextInt64(1, long.MaxValue),
            Version = 1,
            ModelJson = JsonSerializer.Serialize(model),
        };
        await sp.GetRequiredService<IRepository<WfDefinitionVersion>>().InsertAsync(version);

        // 1) 托管外层事务回滚时：工作流发起回滚且不得发出任务到达通知
        await Assert.ThrowsAsync<SimulatedInnerFailureException>(() => db.ExecuteInTransactionAsync(async () =>
        {
            await engine.ExecuteAsync(new StartInstanceCmd
            {
                DefinitionVersionId = version.Id,
                StarterUserId = starter.Id,
                RequestId = "wf-tx-rb-" + Guid.NewGuid().ToString("N")[..8],
            });
            Assert.Empty(capturing.TaskAssignedCalls);
            throw new SimulatedInnerFailureException("abort-wf");
        }));
        Assert.Empty(capturing.TaskAssignedCalls);

        // 2) 托管外层事务提交时：事务内不发，外层提交后派发一次任务到达通知
        var okRequestId = "wf-tx-ok-" + Guid.NewGuid().ToString("N")[..8];
        WfEngineResult? okResult = null;
        await db.ExecuteInTransactionAsync(async () =>
        {
            okResult = await engine.ExecuteAsync(new StartInstanceCmd
            {
                DefinitionVersionId = version.Id,
                StarterUserId = starter.Id,
                RequestId = okRequestId,
            });
            Assert.Empty(capturing.TaskAssignedCalls);
        });
        Assert.NotNull(okResult);
        var call = Assert.Single(capturing.TaskAssignedCalls);
        Assert.Equal([approver.Id], call.UserIds);

        // 3) 托管外层事务中幂等重放同一 RequestId：命中回执时即使提交也不重复派发通知
        capturing.TaskAssignedCalls.Clear();
        WfEngineResult? replayResult = null;
        await db.ExecuteInTransactionAsync(async () =>
        {
            replayResult = await engine.ExecuteAsync(new StartInstanceCmd
            {
                DefinitionVersionId = version.Id,
                StarterUserId = starter.Id,
                RequestId = okRequestId,
            });
        });
        Assert.Equal(okResult!.InstanceId, replayResult!.InstanceId);
        Assert.Empty(capturing.TaskAssignedCalls);

        // 4) 内层命令返回后、外层提交前原命令 CancellationToken 被取消：提交后通知使用独立取消边界仍正常派发
        capturing.TaskAssignedCalls.Clear();
        capturing.TaskAssignedTokens.Clear();
        using var cts = new CancellationTokenSource();
        await db.ExecuteInTransactionAsync(async () =>
        {
            await engine.ExecuteAsync(new StartInstanceCmd
            {
                DefinitionVersionId = version.Id,
                StarterUserId = starter.Id,
                RequestId = "wf-tx-cancel-" + Guid.NewGuid().ToString("N")[..8],
            }, cts.Token);
            cts.Cancel();
            Assert.Empty(capturing.TaskAssignedCalls);
        });
        var postCancelCall = Assert.Single(capturing.TaskAssignedCalls);
        Assert.Equal([approver.Id], postCancelCall.UserIds);
        var deliveredToken = Assert.Single(capturing.TaskAssignedTokens);
        Assert.False(deliveredToken.IsCancellationRequested);
        Assert.False(deliveredToken.CanBeCanceled);
    }

    [Fact]
    public async Task Authorization_providers_bypass_shared_cache_inside_active_transaction_and_prevent_rollback_poisoning()
    {
        using var f = new AdminAppFactory();
        using var scope = f.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<ISqlSugarClient>();
        var orgs = sp.GetRequiredService<IOrgService>();
        var roles = sp.GetRequiredService<IRoleService>();
        var menus = sp.GetRequiredService<IMenuService>();
        var rbac = sp.GetRequiredService<IRbacService>();
        var users = sp.GetRequiredService<IUserService>();
        var perms = sp.GetRequiredService<IPermissionProvider>();
        var dataScope = sp.GetRequiredService<IDataScopeProvider>();
        var cache = sp.GetRequiredService<ICacheProvider>();

        var orgId = await orgs.AddAsync(new OrgInput { ParentId = 0, Name = "TxCacheOrg", Code = "tco-" + Guid.NewGuid().ToString("N")[..6], Sort = 1, Enabled = true });
        var roleId = await roles.AddAsync(new RoleInput { Name = "TxCacheRole", Code = "tcr-" + Guid.NewGuid().ToString("N")[..6], Sort = 1, Enabled = true });
        var menu1Id = await menus.CreateAsync(new MenuInput
        {
            ParentId = 0,
            ModuleId = 1,
            Type = MenuType.Menu,
            Title = "TxInitMenu",
            Permission = "GET:/api/v1/sys/tx-cache-init",
            Sort = 90,
            Enabled = true,
            Visible = true,
        });
        var menu2Id = await menus.CreateAsync(new MenuInput
        {
            ParentId = 0,
            ModuleId = 1,
            Type = MenuType.Menu,
            Title = "TxExtraMenu",
            Permission = "POST:/api/v1/sys/tx-cache-extra",
            Sort = 91,
            Enabled = true,
            Visible = true,
        });
        await rbac.SetRoleMenusAsync(roleId, [menu1Id]);
        await rbac.SetRoleDataScopeAsync(roleId, DataScopeType.Self);
        var uOut = await users.AddAsync(new AddUserInput
        {
            Account = "tcache-u-" + Guid.NewGuid().ToString("N")[..6],
            Password = "User@123456",
            Name = "TxCacheUser",
            Enabled = true,
            OrgId = orgId,
            RoleIds = [roleId],
        });

        // 确认缓存处于未命中状态
        var permKey = CacheKeys.UserPermissions(uOut.Id);
        var scopeKey = CacheKeys.UserDataScope(uOut.Id);
        var portalGen = await cache.GetAsync<long>(CacheKeys.PortalGeneration);
        var modulesKey = CacheKeys.PortalModules(uOut.Id, portalGen);
        var treeKey = CacheKeys.PortalMenuTree(uOut.Id, 1, portalGen);
        Assert.Null(await cache.GetAsync<string[]>(permKey));
        Assert.Null(await cache.GetAsync<DataScopeResult>(scopeKey));
        Assert.Null(await cache.GetAsync<List<ModuleItem>>(modulesKey));
        Assert.Null(await cache.GetAsync<List<MenuNode>>(treeKey));

        // 事务内改写权限与数据范围后在缓存未命中情况下读取：可看到未提交变更，但绝不回填共享缓存；回滚后仍读回原始状态
        await Assert.ThrowsAsync<SimulatedInnerFailureException>(() => db.ExecuteInTransactionAsync(async () =>
        {
            await rbac.SetRoleMenusAsync(roleId, [menu1Id, menu2Id]);
            await rbac.SetRoleDataScopeAsync(roleId, DataScopeType.Custom, [orgId]);

            var txPerms = await perms.GetPermissionCodesAsync(uOut.Id);
            Assert.Contains("GET:/api/v1/sys/tx-cache-init", txPerms);
            Assert.Contains("POST:/api/v1/sys/tx-cache-extra", txPerms);
            Assert.Null(await cache.GetAsync<string[]>(permKey));

            var txScope = await dataScope.ResolveAsync(uOut.Id);
            Assert.Contains(orgId, txScope.OrgIds);
            Assert.Null(await cache.GetAsync<DataScopeResult>(scopeKey));

            var txModules = await menus.GetMyModulesAsync(uOut.Id, isSuperAdmin: false);
            var txTree = await menus.GetMyMenuTreeAsync(uOut.Id, isSuperAdmin: false, moduleId: 1);
            Assert.NotEmpty(txModules);
            Assert.Contains(txTree, m => m.Id == menu2Id);
            Assert.Null(await cache.GetAsync<List<ModuleItem>>(modulesKey));
            Assert.Null(await cache.GetAsync<List<MenuNode>>(treeKey));

            throw new SimulatedInnerFailureException("abort-authz-tx-cache");
        }));

        Assert.Null(await cache.GetAsync<string[]>(permKey));
        Assert.Null(await cache.GetAsync<DataScopeResult>(scopeKey));
        Assert.Null(await cache.GetAsync<List<ModuleItem>>(modulesKey));
        Assert.Null(await cache.GetAsync<List<MenuNode>>(treeKey));

        var afterRollbackPerms = await perms.GetPermissionCodesAsync(uOut.Id);
        Assert.Contains("GET:/api/v1/sys/tx-cache-init", afterRollbackPerms);
        Assert.DoesNotContain("POST:/api/v1/sys/tx-cache-extra", afterRollbackPerms);

        var afterRollbackScope = await dataScope.ResolveAsync(uOut.Id);
        Assert.Empty(afterRollbackScope.OrgIds);
        Assert.True(afterRollbackScope.IncludeSelf);

        var afterRollbackTree = await menus.GetMyMenuTreeAsync(uOut.Id, isSuperAdmin: false, moduleId: 1);
        Assert.Contains(afterRollbackTree, m => m.Id == menu1Id);
        Assert.DoesNotContain(afterRollbackTree, m => m.Id == menu2Id);
    }

    [Fact]
    public async Task WfDelegationService_in_managed_outer_transaction_notifies_after_commit_with_uncancelled_token()
    {
        var capturing = new CapturingDelegationNotifier();
        var currentUserStub = new StubCurrentUser();

        using var f = new WorkflowAppFactory
        {
            Overrides = s =>
            {
                s.Replace(ServiceDescriptor.Singleton<IWfDelegationNotifier>(capturing));
                s.Replace(ServiceDescriptor.Singleton<ICurrentUser>(currentUserStub));
            },
        };
        _ = f.CreateClient();

        using var scope = f.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<ISqlSugarClient>();
        var orgs = sp.GetRequiredService<IOrgService>();
        var userSvc = sp.GetRequiredService<IUserService>();
        var delegation = sp.GetRequiredService<IWfDelegationService>();

        var orgId = await orgs.AddAsync(new OrgInput { ParentId = 0, Name = "WfDelOrg", Code = "wfd-" + Guid.NewGuid().ToString("N")[..6], Sort = 1, Enabled = true });
        var adminUser = await userSvc.AddAsync(new AddUserInput { Account = "wfd-admin-" + Guid.NewGuid().ToString("N")[..6], Password = "User@123456", Name = "Admin", Enabled = true, OrgId = orgId });
        var owner = await userSvc.AddAsync(new AddUserInput { Account = "wfd-owner-" + Guid.NewGuid().ToString("N")[..6], Password = "User@123456", Name = "Owner", Enabled = true, OrgId = orgId });
        var delegateUser = await userSvc.AddAsync(new AddUserInput { Account = "wfd-del-" + Guid.NewGuid().ToString("N")[..6], Password = "User@123456", Name = "Delegate", Enabled = true, OrgId = orgId });

        currentUserStub.UserId = adminUser.Id;
        currentUserStub.OrgId = orgId;
        currentUserStub.IsSuperAdmin = true;

        var windowStart = DateTime.UtcNow.AddMinutes(-5);
        var windowEnd = DateTime.UtcNow.AddHours(2);

        // 1) 托管外层事务回滚时：不得发出规则变更通知（显式用 ReadCommitted 以满足 MySQL 环检测隔离级别要求）
        await Assert.ThrowsAsync<SimulatedInnerFailureException>(() => db.ExecuteInTransactionAsync(async () =>
        {
            await delegation.AddAsync(new WfDelegationRuleInput
            {
                OriginalUserId = owner.Id,
                DelegateUserId = delegateUser.Id,
                Enabled = true,
                StartsAt = windowStart,
                EndsAt = windowEnd,
                RequestId = "wfd-rb-" + Guid.NewGuid().ToString("N")[..8],
            });
            Assert.Empty(capturing.Calls);
            throw new SimulatedInnerFailureException("abort-delegation");
        }, System.Data.IsolationLevel.ReadCommitted));
        Assert.Empty(capturing.Calls);

        // 2) 内层返回后、外层提交前原命令 CancellationToken 被取消：提交后通知使用独立未取消令牌照常触发
        using var cts = new CancellationTokenSource();
        await db.ExecuteInTransactionAsync(async () =>
        {
            await delegation.AddAsync(new WfDelegationRuleInput
            {
                OriginalUserId = owner.Id,
                DelegateUserId = delegateUser.Id,
                Enabled = true,
                StartsAt = windowStart,
                EndsAt = windowEnd,
                RequestId = "wfd-ok-" + Guid.NewGuid().ToString("N")[..8],
            }, cts.Token);
            cts.Cancel();
            Assert.Empty(capturing.Calls);
        }, System.Data.IsolationLevel.ReadCommitted);

        var call = Assert.Single(capturing.Calls);
        Assert.Equal(owner.Id, call.Rule.OriginalUserId);
        Assert.Equal(WfDelegationRuleChangeType.Created, call.ChangeType);
        Assert.False(call.Token.IsCancellationRequested);
        Assert.False(call.Token.CanBeCanceled);

        // 3) 原生未托管 BeginTranAsync 下调用 WfDelegationService.AddAsync：前置守卫直接拒绝，强行 Commit 亦不得写入任何规则/历史/回执
        var rulesBefore = await db.Queryable<WfDelegationRule>().ClearFilter<ISoftDelete>().CountAsync();
        var histBefore = await db.Queryable<WfDelegationRuleHistory>().CountAsync();
        var receiptBefore = await db.Queryable<WfOperationReceipt>().CountAsync();

        await db.Ado.BeginTranAsync(System.Data.IsolationLevel.ReadCommitted);
        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => delegation.AddAsync(new WfDelegationRuleInput
            {
                OriginalUserId = delegateUser.Id,
                DelegateUserId = owner.Id,
                Enabled = true,
                StartsAt = windowStart,
                EndsAt = windowEnd,
                RequestId = "wfd-raw-" + Guid.NewGuid().ToString("N")[..8],
            }));
            await db.Ado.CommitTranAsync();
        }
        finally
        {
            if (db.Ado.Transaction is not null)
                await db.Ado.RollbackTranAsync();
        }

        Assert.Equal(rulesBefore, await db.Queryable<WfDelegationRule>().ClearFilter<ISoftDelete>().CountAsync());
        Assert.Equal(histBefore, await db.Queryable<WfDelegationRuleHistory>().CountAsync());
        Assert.Equal(receiptBefore, await db.Queryable<WfOperationReceipt>().CountAsync());
        Assert.Single(capturing.Calls);
    }

    [Fact]
    public async Task Nested_ProvisionExternalUserAsync_failure_dooms_outer_transaction_even_when_caught()
    {
        var identity = new ExternalIdentity("prov-doomed", "sub-doomed-" + Guid.NewGuid().ToString("N")[..6], "Doomed", "doomed@example.com");
        using var f = new AdminAppFactory
        {
            Overrides = s =>
            {
                s.AddSingleton<IExternalAuthProvider>(new StubExternalAuthProvider(identity));
                s.Replace(ServiceDescriptor.Scoped<ISysUserExternalService, FailingBindExternalService>());
            },
        };

        using var scope = f.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<ISqlSugarClient>();
        var roles = sp.GetRequiredService<IRoleService>();
        var auth = sp.GetRequiredService<IAuthService>();
        var positions = sp.GetRequiredService<IRepository<SysPosition>>();

        var roleId = await roles.AddAsync(new RoleInput { Name = "DoomedRole", Code = "dr-" + Guid.NewGuid().ToString("N")[..6], Sort = 1, Enabled = true });
        await sp.GetRequiredService<IConfigService>().SaveValuesAsync(
        [
            new ConfigBatchItem { ConfigKey = "sys.externalauth.prov-doomed.provisioning", ConfigValue = "provision" },
            new ConfigBatchItem { ConfigKey = "sys.externalauth.prov-doomed.defaultRoleIds", ConfigValue = roleId.ToString() },
        ]);

        var usersBefore = await db.Queryable<SysUser>().ClearFilter<ISoftDelete>().CountAsync();
        var userRolesBefore = await db.Queryable<SysUserRole>().CountAsync();
        var extBefore = await db.Queryable<SysUserExternal>().ClearFilter<ISoftDelete>().CountAsync();
        var posCode = "doomed-pos-" + Guid.NewGuid().ToString("N")[..6];

        var outerEx = await Assert.ThrowsAsync<InvalidOperationException>(() => db.ExecuteInTransactionAsync(async () =>
        {
            await positions.InsertAsync(new SysPosition { Name = posCode, Code = posCode, Sort = 1 });
            try
            {
                await auth.LoginByExternalIdentityAsync(identity);
            }
            catch (SimulatedInnerFailureException)
            {
                // 刻意吞掉内层开户失败异常，验证托管外层事务已被标为 RollbackOnly 而拒绝提交部分写入
            }
        }));

        Assert.IsType<SimulatedInnerFailureException>(outerEx.InnerException);
        Assert.False(await positions.AnyAsync(p => p.Code == posCode));
        Assert.Equal(usersBefore, await db.Queryable<SysUser>().ClearFilter<ISoftDelete>().CountAsync());
        Assert.Equal(userRolesBefore, await db.Queryable<SysUserRole>().CountAsync());
        Assert.Equal(extBefore, await db.Queryable<SysUserExternal>().ClearFilter<ISoftDelete>().CountAsync());
    }

    [Fact]
    public async Task SessionActivityTracker_and_OpenAppAuthorizationService_bypass_shared_cache_inside_active_transaction()
    {
        // 1) SessionService.IsActiveAsync + SessionActivityTracker.TouchAsync 在活跃事务内不得读写共享会话缓存或节流键
        using var adminFactory = new AdminAppFactory
        {
            Settings = new Dictionary<string, string?>
            {
                ["TenonAdmin:Security:Session:IdleMinutesNormal"] = "30",
            },
        };
        using (var scope = adminFactory.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            var db = sp.GetRequiredService<ISqlSugarClient>();
            var userSvc = sp.GetRequiredService<IUserService>();
            var userRepo = sp.GetRequiredService<IRepository<SysUser>>();
            var sessionSvc = sp.GetRequiredService<ISessionService>();
            var cache = sp.GetRequiredService<ICacheProvider>();

            var uOut = await userSvc.AddAsync(new AddUserInput { Account = "tx-sess-" + Guid.NewGuid().ToString("N")[..6], Password = "User@123456", Name = "TxSess", Enabled = true });
            var userEntity = await userRepo.GetByIdAsync(uOut.Id);
            var sid = "tx-sid-" + Guid.NewGuid().ToString("N");
            await sessionSvc.OpenAsync(userEntity!, sid, new TokenPair("a", DateTimeOffset.UtcNow.AddMinutes(30), "r-" + Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow.AddDays(1)));

            var sessKey = CacheKeys.Session(sid);
            var throttleKey = CacheKeys.SessionActivityThrottle(sid);
            var staleLastAct = DateTime.UtcNow.AddMinutes(-5);
            var cachedBefore = await cache.GetAsync<SessionCacheInfo>(sessKey);
            Assert.NotNull(cachedBefore);
            await cache.SetAsync(sessKey, cachedBefore! with { LastActivityAt = staleLastAct }, TimeSpan.FromMinutes(30));
            await cache.RemoveAsync(throttleKey);
            Assert.Null(await cache.GetAsync<DateTime?>(throttleKey));

            await Assert.ThrowsAsync<SimulatedInnerFailureException>(() => db.ExecuteInTransactionAsync(async () =>
            {
                Assert.True(await sessionSvc.IsActiveAsync(sid));
                Assert.Equal(staleLastAct, (await cache.GetAsync<SessionCacheInfo>(sessKey))!.LastActivityAt);
                Assert.Null(await cache.GetAsync<DateTime?>(throttleKey));
                throw new SimulatedInnerFailureException("abort-session-touch");
            }));

            Assert.Equal(staleLastAct, (await cache.GetAsync<SessionCacheInfo>(sessKey))!.LastActivityAt);
            Assert.Null(await cache.GetAsync<DateTime?>(throttleKey));
        }

        // 2) OpenAppAuthorizationService.GetSnapshotAsync 在活跃事务内直接读取当前事务视图且不污染共享缓存
        using var itgFactory = new IntegrationAppFactory { SchemaNeutral = true };
        using var itgScope = itgFactory.Services.CreateScope();
        var isp = itgScope.ServiceProvider;
        var idb = isp.GetRequiredService<ISqlSugarClient>();
        var authz = isp.GetRequiredService<IOpenAppAuthorizationService>();
        var itgCache = isp.GetRequiredService<ICacheProvider>();

        var app = new IntegrationApp
        {
            Code = "tx-app-" + Guid.NewGuid().ToString("N")[..6],
            Name = "TxApp",
            Enabled = true,
            StateVersion = 1,
        };
        app.Id = await idb.Insertable(app).ExecuteReturnSnowflakeIdAsync();
        await idb.Insertable(new IntegrationAppGrant { AppId = app.Id, Permission = "demo.read" }).ExecuteReturnSnowflakeIdAsync();

        var identity = new OpenAppIdentity(app.Id, app.Code, 1, "k1", app.OwnerOrgId, app.StateVersion);
        var snapKey = OpenAppAuthorizationService.SnapshotKey(app.Id, app.StateVersion);

        var warm = await authz.GetSnapshotAsync(identity);
        Assert.Equal(["demo.read"], warm.Permissions);
        Assert.NotNull(await itgCache.GetAsync<OpenAppAuthorizationSnapshot>(snapKey));

        await Assert.ThrowsAsync<SimulatedInnerFailureException>(() => idb.ExecuteInTransactionAsync(async () =>
        {
            await idb.Insertable(new IntegrationAppGrant { AppId = app.Id, Permission = "demo.write" }).ExecuteReturnSnowflakeIdAsync();

            // 命中旧缓存场景：事务内忽略旧快照，直查当前未提交的 demo.write，也不覆写共享缓存
            var txSnap1 = await authz.GetSnapshotAsync(identity);
            Assert.Equal(["demo.read", "demo.write"], txSnap1.Permissions);
            Assert.Equal(["demo.read"], (await itgCache.GetAsync<OpenAppAuthorizationSnapshot>(snapKey))!.Permissions);

            // 未命中缓存场景：事务内亦不把未提交授权回填共享缓存
            await itgCache.RemoveAsync(snapKey);
            var txSnap2 = await authz.GetSnapshotAsync(identity);
            Assert.Equal(["demo.read", "demo.write"], txSnap2.Permissions);
            Assert.Null(await itgCache.GetAsync<OpenAppAuthorizationSnapshot>(snapKey));

            throw new SimulatedInnerFailureException("abort-openapp-snapshot");
        }));

        Assert.Null(await itgCache.GetAsync<OpenAppAuthorizationSnapshot>(snapKey));
        var afterRollback = await authz.GetSnapshotAsync(identity);
        Assert.Equal(["demo.read"], afterRollback.Permissions);
    }

    [Fact]
    public async Task DeliveryAdminService_ManualQueryAsync_rejects_active_transaction()
    {
        var adapter = new StubQueryableDeliveryAdapter();
        using var f = new IntegrationAppFactory
        {
            SchemaNeutral = true,
            Overrides = s => s.AddSingleton<IDeliveryAdapter>(adapter),
        };

        using var scope = f.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<ISqlSugarClient>();
        var adminSvc = sp.GetRequiredService<IDeliveryAdminService>();
        var now = DateTime.UtcNow;

        var row = new IntegrationDelivery
        {
            DeliveryKey = "manual-query-tx-" + Guid.NewGuid().ToString("N")[..8],
            Adapter = adapter.Name,
            Operation = "ticket.create",
            PayloadJson = "{}",
            PayloadHash = new string('b', 64),
            Status = DeliveryStatus.NeedsReconciliation,
            VerifyBeforeSend = true,
            Fence = 1,
            AttemptCount = 1,
            BudgetStartAttempt = 0,
            MaxAttempts = 3,
            NextAttemptAtUtc = now,
            DeadlineAtUtc = now.AddMinutes(10),
        };
        var deliveryId = await db.Insertable(row).ExecuteReturnSnowflakeIdAsync();

        await db.ExecuteInTransactionAsync(async () =>
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                adminSvc.ExecuteAsync(deliveryId, DeliveryActions.Query, new DeliveryActionInput()));
        });
        Assert.Equal(0, adapter.QueryCalls);
    }

    private sealed class FailingDataScopeRbacService(
        IRepository<SysRole> roles,
        IRepository<SysUser> users,
        IRepository<SysUserRole> userRoles,
        IRepository<SysRoleMenu> roleMenus,
        IRepository<SysRoleDataScope> roleScopes,
        ICacheProvider cache,
        IRoleGrantPolicy? grantPolicy = null,
        ICurrentUser? currentUser = null,
        TimeProvider? timeProvider = null)
        : RbacService(roles, users, userRoles, roleMenus, roleScopes, cache, grantPolicy, currentUser, timeProvider)
    {
        public bool FailOnSetDataScope { get; set; }

        public override Task SetRoleDataScopeAsync(long roleId, DataScopeType scopeType, IReadOnlyCollection<long>? customOrgIds = null)
        {
            if (FailOnSetDataScope)
                throw new SimulatedInnerFailureException("set data scope failed");
            return base.SetRoleDataScopeAsync(roleId, scopeType, customOrgIds);
        }
    }

    private sealed class FailSecondRevokeSessionService(
        IRepository<SysSession> sessions,
        IRepository<SysRefreshToken> refreshTokens,
        IRepository<SysUser> users,
        ITokenProvider? tokens,
        ICacheProvider cache,
        AdminSecurityOptions security,
        ISecurityPolicyProvider policy,
        ICurrentUser currentUser,
        TimeProvider time,
        IRealtimePublisher? realtime = null,
        ISessionActivityTracker? activity = null,
        IReauthService? reauth = null)
        : SessionService(sessions, refreshTokens, users, tokens, cache, security, policy, currentUser, time, realtime, activity, reauth)
    {
        private int _calls;
        public int FailOnCall { get; set; }

        public void ResetCalls(int failOnCall)
        {
            _calls = 0;
            FailOnCall = failOnCall;
        }

        public override Task RevokeAllForUserAsync(long userId)
        {
            if (FailOnCall > 0 && ++_calls == FailOnCall)
                throw new SimulatedInnerFailureException("revoke second user failed");
            return base.RevokeAllForUserAsync(userId);
        }
    }

    private sealed class FailingBindExternalService(IRepository<SysUserExternal> repo, IConfigService config)
        : SysUserExternalService(repo, config)
    {
        public override Task BindAsync(long userId, ExternalIdentity identity) =>
            throw new SimulatedInnerFailureException("bind failed");
    }

    private sealed class StubExternalAuthProvider(ExternalIdentity identity) : IExternalAuthProvider
    {
        public string Code => identity.Provider;
        public string DisplayName => "Stub";
        public string? Icon => null;
        public Task<string> BuildAuthorizeUrlAsync(ExternalAuthorizeRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult("https://idp.test/authorize");
        public Task<ExternalIdentity> ExchangeAsync(ExternalExchangeRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(identity);
    }

    private sealed class ObservingRbacService(
        IRepository<SysRole> roles,
        IRepository<SysUser> users,
        IRepository<SysUserRole> userRoles,
        IRepository<SysRoleMenu> roleMenus,
        IRepository<SysRoleDataScope> roleScopes,
        ICacheProvider cache,
        IRoleGrantPolicy? grantPolicy = null,
        ICurrentUser? currentUser = null,
        TimeProvider? timeProvider = null)
        : RbacService(roles, users, userRoles, roleMenus, roleScopes, cache, grantPolicy, currentUser, timeProvider)
    {
        private ISqlSugarClient? _db;
        public List<(long RoleId, bool InTransaction)> ObservedInvalidations { get; } = [];

        public void RecordObservations(ISqlSugarClient db) => _db = db;

        public override Task InvalidateByRoleAsync(long roleId)
        {
            if (_db is not null)
                ObservedInvalidations.Add((roleId, _db.Ado.Transaction is not null));
            return base.InvalidateByRoleAsync(roleId);
        }
    }

    private sealed class CountingRealtimePublisher : IRealtimePublisher
    {
        public int SessionNotifications { get; private set; }
        public Task NotifyUserAsync(long userId, string @event, object? data = null, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
        public Task NotifyAllAsync(string @event, object? data = null, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
        public Task NotifySessionAsync(string sessionId, string @event, object? data = null, CancellationToken cancellationToken = default)
        {
            SessionNotifications++;
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingReauthService : IReauthService
    {
        public List<string?> RevokedSessionIds { get; } = [];
        public List<long> RevokedAllUsers { get; } = [];
        public Task GrantAsync(long userId, string method, string? sessionId = null) => Task.CompletedTask;
        public Task<bool> IsGrantedAsync(long userId, TimeSpan? within = null, string? sessionId = null) => Task.FromResult(false);
        public Task RevokeAsync(long userId, string? sessionId = null)
        {
            RevokedSessionIds.Add(sessionId);
            return Task.CompletedTask;
        }
        public Task RevokeAllForUserAsync(long userId)
        {
            RevokedAllUsers.Add(userId);
            return Task.CompletedTask;
        }
        public Task VerifyAndGrantAsync(long userId, ReauthInput input, string? sessionId = null) => Task.CompletedTask;
    }

    private sealed class ThrowingRemoveCacheProvider : ICacheProvider
    {
        private readonly Dictionary<string, object?> _store = new(StringComparer.Ordinal);
        public bool ThrowOnSessionRemove { get; set; }
        public Func<string, bool>? ThrowPredicate { get; set; }

        public Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken = default) =>
            Task.FromResult(_store.TryGetValue(key, out var v) ? (T?)v : default);

        public Task SetAsync<T>(string key, T value, TimeSpan? expiry = null, CancellationToken cancellationToken = default)
        {
            _store[key] = value;
            return Task.CompletedTask;
        }

        public Task RemoveAsync(string key, CancellationToken cancellationToken = default)
        {
            if ((ThrowPredicate is not null && ThrowPredicate(key))
                || (ThrowOnSessionRemove && key.StartsWith("session:", StringComparison.Ordinal)))
                return Task.FromException(new InvalidOperationException("redis-remove-failed:" + key));
            _store.Remove(key);
            return Task.CompletedTask;
        }

        public Task<long> IncrementAsync(string key, TimeSpan? expiry = null, CancellationToken cancellationToken = default)
        {
            var next = (_store.TryGetValue(key, out var v) && v is long l ? l : 0L) + 1;
            _store[key] = next;
            return Task.FromResult(next);
        }

        public Task<T?> GetAndRemoveAsync<T>(string key, CancellationToken cancellationToken = default)
        {
            if (!_store.Remove(key, out var v)) return Task.FromResult<T?>(default);
            return Task.FromResult((T?)v);
        }
    }

    private sealed class AccountRaceController
    {
        public Func<string, Task>? OnGeneratedAccount { get; set; }
    }

    private sealed class RacingAccountProvisionAuthService(
        IRepository<SysUser> users,
        IPasswordHasher hasher,
        ITokenProvider tokens,
        ISessionService sessions,
        ILogService logService,
        ILoginLockService loginLock,
        ICaptchaService captcha,
        ISecurityPolicyProvider policy,
        ISmsOtpService smsOtp,
        AccountRaceController race,
        IEnumerable<IExternalAuthProvider>? externalProviders = null,
        ISysUserExternalService? externalBindings = null,
        IRbacService? rbac = null,
        TimeProvider? time = null,
        IMfaPolicyService? mfaPolicy = null,
        IMfaChallengeService? mfaChallenge = null,
        AdminSecurityOptions? security = null)
        : AuthService(users, hasher, tokens, sessions, logService, loginLock, captcha, policy, smsOtp,
            externalProviders, externalBindings, rbac, time, mfaPolicy, mfaChallenge, security)
    {
        protected override async Task<string> GenerateProvisionAccountAsync(ExternalIdentity identity)
        {
            var account = await base.GenerateProvisionAccountAsync(identity);
            if (race.OnGeneratedAccount is not null)
                await race.OnGeneratedAccount(account);
            return account;
        }
    }

    private sealed class BindProbeExternalServiceBehavior
    {
        public Action? OnBind { get; set; }
        public Func<SysUserExternal?>? OnFind { get; set; }
        public int FindCalls { get; set; }
    }

    private sealed class ConfigurableBindExternalService(
        IRepository<SysUserExternal> repo,
        IConfigService config,
        BindProbeExternalServiceBehavior probe)
        : SysUserExternalService(repo, config)
    {
        public override Task BindAsync(long userId, ExternalIdentity identity)
        {
            probe.OnBind?.Invoke();
            return base.BindAsync(userId, identity);
        }

        public override Task<SysUserExternal?> FindByExternalAsync(string provider, string subject)
        {
            probe.FindCalls++;
            if (probe.OnFind is not null)
                return Task.FromResult(probe.OnFind());
            return base.FindByExternalAsync(provider, subject);
        }
    }

    private sealed class StubQueryableDeliveryAdapter : IDeliveryAdapter
    {
        public string Name => "stub-queryable";
        public bool SupportsIdempotency => true;
        public bool SupportsQuery => true;
        public int QueryCalls { get; private set; }

        public Task<DeliverySendResult> SendAsync(DeliveryContext context, CancellationToken cancellationToken) =>
            Task.FromResult(new DeliverySendResult(OutboundOutcome.Succeeded));

        public Task<DeliveryQueryResult> QueryAsync(DeliveryContext context, CancellationToken cancellationToken)
        {
            QueryCalls++;
            return Task.FromResult(new DeliveryQueryResult(RemoteDeliveryState.Succeeded));
        }
    }

    private sealed class RecordingLoginLockService : ILoginLockService
    {
        public List<string> ResetAccounts { get; } = [];
        public Task EnsureNotLockedAsync(string account) => Task.CompletedTask;
        public Task RecordFailureAsync(string account) => Task.CompletedTask;
        public Task ResetAsync(string account)
        {
            ResetAccounts.Add(account);
            return Task.CompletedTask;
        }
    }

    private sealed class DirectProvisionProbeAuthService(
        IRepository<SysUser> users,
        IPasswordHasher hasher,
        ITokenProvider tokens,
        ISessionService sessions,
        ILogService logService,
        ILoginLockService loginLock,
        ICaptchaService captcha,
        ISecurityPolicyProvider policy,
        ISmsOtpService smsOtp,
        IEnumerable<IExternalAuthProvider>? externalProviders = null,
        ISysUserExternalService? externalBindings = null,
        IRbacService? rbac = null,
        TimeProvider? time = null,
        IMfaPolicyService? mfaPolicy = null,
        IMfaChallengeService? mfaChallenge = null,
        AdminSecurityOptions? security = null)
        : AuthService(users, hasher, tokens, sessions, logService, loginLock, captcha, policy, smsOtp,
            externalProviders, externalBindings, rbac, time, mfaPolicy, mfaChallenge, security)
    {
        public Task<SysUser> InvokeProvisionExternalUserAsync(ExternalIdentity identity) =>
            base.ProvisionExternalUserAsync(identity);
    }

    private sealed class CapturingDelegationNotifier : IWfDelegationNotifier
    {
        public List<(WfDelegationRuleOutput Rule, WfDelegationRuleChangeType ChangeType, CancellationToken Token)> Calls { get; } = [];

        public Task RuleChangedAsync(
            WfDelegationRuleOutput rule,
            WfDelegationRuleChangeType changeType,
            CancellationToken cancellationToken = default)
        {
            Calls.Add((rule, changeType, cancellationToken));
            return Task.CompletedTask;
        }
    }

    private sealed class StubCurrentUser : ICurrentUser
    {
        public bool IsAuthenticated => UserId.HasValue;
        public long? UserId { get; set; }
        public string? SessionId => null;
        public bool IsSuperAdmin { get; set; }
        public long? OrgId { get; set; }
        public string? IpAddress => null;
        public string? UserAgent => null;
    }
}
