using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using TenonAdmin.Core;
using TenonAdmin.Services;
using TenonAdmin.SqlSugar;

namespace TenonAdmin.Tests;

/// <summary>
/// 演进列补列契约:已有数据的表上 CodeFirst 只能安全 ADD <b>可空</b>列。
/// <para>根因:MSSQL 对「有数据的表 + ADD NOT NULL 且无 DEFAULT」直接失败;把演进列标成可空
/// (<c>IsNullable=true</c>)后,InitTables 补列应在四方言(尤其 SqlServer)上成功,
/// 旧行数据库 NULL 物化为 CLR 默认值,业务读侧按默认 false / 回退 ExpiresAt 处理。</para>
/// <para>空库全量建表 CI 绿证明不了这条路径——这里刻意:先有数据 → 砍列 → 再补列。</para>
/// </summary>
public class CodeFirstNullableUpgradeTests
{
    private const string LegacySessionId = "nullable-upgrade-legacy-session";

    [Fact]
    public async Task NonEmptyTable_CodeFirst_readds_nullable_upgrade_columns()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"tenon-nullable-upg-{Guid.NewGuid():N}.db");

        TokenPair? legacyPair = null;
        try
        {
            // 1) 正常首启:建表 + 种子 → sys_user 已有行(超管等)
            using (var v1 = new AdminAppFactory { DbPath = dbPath, DeleteDbOnDispose = false })
            {
                _ = v1.CreateClient();
                using var scope = v1.Services.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
                var users = scope.ServiceProvider.GetRequiredService<IRepository<SysUser>>();

                var seedAdmin = await users.GetFirstAsync(u => u.IsSuperAdmin);
                Assert.NotNull(seedAdmin);
                legacyPair = scope.ServiceProvider.GetRequiredService<ITokenProvider>().Create(
                    new TokenSubject(seedAdmin.Id, seedAdmin.Account, LegacySessionId, seedAdmin.IsSuperAdmin),
                    TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(10));
                await scope.ServiceProvider.GetRequiredService<ISessionService>()
                    .OpenAsync(seedAdmin, LegacySessionId, legacyPair);

                // 2) 退化成「功能上线前的老库」:砍掉本版演进列(模拟升级前结构)
                db.DbMaintenance.DropColumn("sys_user", "ForceTotp");
                db.DbMaintenance.DropColumn("sys_user", "TotpEnabled");
                db.DbMaintenance.DropColumn("sys_user", "Tel");
                db.DbMaintenance.DropColumn("sys_user", "Remark");
                db.DbMaintenance.DropColumn("sys_session", "AbsoluteExpiresAt");
                db.DbMaintenance.DropColumn("sys_dict_type", "IsSystem");
                db.DbMaintenance.DropColumn("sys_dict_item", "IsSystem");
            }

            // 3) 同库二次启动:Development 默认开 CodeFirst → InitTables 补回可空列
            using var v2 = new AdminAppFactory { DbPath = dbPath, DeleteDbOnDispose = false };
            _ = v2.CreateClient();
            using var s2 = v2.Services.CreateScope();
            var db2 = s2.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var users2 = s2.ServiceProvider.GetRequiredService<IRepository<SysUser>>();
            var sessions2 = s2.ServiceProvider.GetRequiredService<IRepository<SysSession>>();
            var sessionService = s2.ServiceProvider.GetRequiredService<ISessionService>();

            var userColumns = db2.DbMaintenance.GetColumnInfosByTableName("sys_user", false);
            var userCols = userColumns
                .Select(c => c.DbColumnName)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            Assert.Contains("ForceTotp", userCols);
            Assert.Contains("TotpEnabled", userCols);
            Assert.True(Assert.Single(userColumns, c => string.Equals(c.DbColumnName, "Tel", StringComparison.OrdinalIgnoreCase)).IsNullable);
            Assert.True(Assert.Single(userColumns, c => string.Equals(c.DbColumnName, "Remark", StringComparison.OrdinalIgnoreCase)).IsNullable);

            var sessionCols = db2.DbMaintenance.GetColumnInfosByTableName("sys_session", false)
                .Select(c => c.DbColumnName)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            Assert.Contains("AbsoluteExpiresAt", sessionCols);

            // 4) 存量行:补列后应为 null(可空语义),读侧按 false
            var admin = await users2.GetFirstAsync(u => u.IsSuperAdmin);
            Assert.NotNull(admin);
            Assert.False(admin!.ForceTotp);
            Assert.False(admin.TotpEnabled);
            Assert.Null(admin.Tel);
            Assert.Null(admin.Remark);

            foreach (var table in new[] { "sys_dict_type", "sys_dict_item" })
            {
                var column = Assert.Single(db2.DbMaintenance.GetColumnInfosByTableName(table, false),
                    c => string.Equals(c.DbColumnName, "IsSystem", StringComparison.OrdinalIgnoreCase));
                Assert.True(column.IsNullable);
            }
            var dict = s2.ServiceProvider.GetRequiredService<IDictService>();
            var legacyType = await dict.GetTypeAsync(1);
            Assert.False(legacyType.IsSystem);
            var legacyItems = await dict.GetItemsByTypeAsync(legacyType.Code);
            Assert.NotEmpty(legacyItems);
            Assert.All(legacyItems, item => Assert.False(item.IsSystem));

            var legacySession = await sessions2.GetFirstAsync(s => s.SessionId == LegacySessionId);
            Assert.NotNull(legacySession);
            Assert.Equal(default, legacySession!.AbsoluteExpiresAt);
            Assert.True(await sessionService.IsActiveAsync(LegacySessionId));
            Assert.NotNull(legacyPair);
            var refreshed = await sessionService.RefreshAsync(legacyPair.RefreshToken);
            Assert.NotEqual(legacyPair.RefreshToken, refreshed.Pair.RefreshToken);
        }
        finally
        {
            TestDb.Cleanup(dbPath, dbPath);
        }
    }
}
