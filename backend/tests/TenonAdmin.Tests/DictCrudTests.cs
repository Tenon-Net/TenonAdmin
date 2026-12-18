using System.Collections.Concurrent;
using System.Net.Http.Headers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SqlSugar;
using TenonAdmin.Core;
using TenonAdmin.Services;
using TenonAdmin.SqlSugar;

namespace TenonAdmin.Tests;

/// <summary>
/// 内置字典模块(类型 + 项)的增删改查回归。默认 <see cref="AdminAppFactory"/> 关闭 Dict 模块
/// (让 TestHost 的自定义字典控制器接管其路由),因此这里的每个用例都显式以
/// <c>DisabledModules = []</c> 构造工厂,才能命中 <c>TenonAdmin.AspNetCore.DictController</c>。
/// </summary>
public class DictCrudTests
{
    private static async Task<HttpClient> SuperAdminClient(AdminAppFactory f)
    {
        var c = f.CreateClient();
        c.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", await c.LoginToken("superAdmin", "Test@123456"));
        return c;
    }

    [Fact]
    public async Task Create_type_is_retrievable_by_id()
    {
        using var f = new AdminAppFactory { DisabledModules = [] };
        var admin = await SuperAdminClient(f);

        var add = await (await admin.PostJson("/api/v1/sys/dict/type",
            new { code = "biz_status", name = "业务状态", sort = 1, enabled = true, remark = "测试类型" })).ReadEnvelope();
        Assert.Equal(0, add.GetProperty("code").GetInt32());
        var typeId = add.GetProperty("data").GetInt64();
        Assert.True(typeId > 0);

        // 用 GET type/{id} 回读而非 type/page:本测试宿主(TestHost)的 CustomDictController 也映射了 type/page
        // (可替换性用例的固定装置),两个控制器同 DisabledModules=[] 时 type/page 路由歧义 → 500;type/{id} 只在内置控制器上,无歧义。
        var get = await (await admin.GetAsync($"/api/v1/sys/dict/type/{typeId}")).ReadEnvelope();
        Assert.Equal(0, get.GetProperty("code").GetInt32());
        Assert.Equal("biz_status", get.GetProperty("data").GetProperty("code").GetString());
        Assert.Equal("业务状态", get.GetProperty("data").GetProperty("name").GetString());
    }

    [Fact]
    public async Task Create_item_under_type()
    {
        using var f = new AdminAppFactory { DisabledModules = [] };
        var admin = await SuperAdminClient(f);

        var addType = await (await admin.PostJson("/api/v1/sys/dict/type",
            new { code = "order_state", name = "订单状态", sort = 1, enabled = true })).ReadEnvelope();
        Assert.Equal(0, addType.GetProperty("code").GetInt32());

        var addItem = await (await admin.PostJson("/api/v1/sys/dict/item",
            new { dictTypeCode = "order_state", label = "待支付", value = "0", sort = 1, enabled = true })).ReadEnvelope();
        Assert.Equal(0, addItem.GetProperty("code").GetInt32());
        Assert.True(addItem.GetProperty("data").GetInt64() > 0);
    }

    [Fact]
    public async Task Items_by_type_returns_enabled_items()
    {
        using var f = new AdminAppFactory { DisabledModules = [] };
        var admin = await SuperAdminClient(f);

        await admin.PostJson("/api/v1/sys/dict/type",
            new { code = "pay_channel", name = "支付渠道", sort = 1, enabled = true });
        await admin.PostJson("/api/v1/sys/dict/item",
            new { dictTypeCode = "pay_channel", label = "微信", value = "wx", sort = 1, enabled = true });
        await admin.PostJson("/api/v1/sys/dict/item",
            new { dictTypeCode = "pay_channel", label = "支付宝", value = "alipay", sort = 2, enabled = true });

        var envelope = await (await admin.GetAsync("/api/v1/sys/dict/items/pay_channel")).ReadEnvelope();
        Assert.Equal(0, envelope.GetProperty("code").GetInt32());
        var list = envelope.GetProperty("data").EnumerateArray().ToList();
        Assert.Equal(2, list.Count);
        Assert.Contains(list, i => i.GetProperty("value").GetString() == "wx");
        Assert.Contains(list, i => i.GetProperty("value").GetString() == "alipay");
    }

    [Fact]
    public async Task Items_by_type_empty_when_type_disabled()
    {
        using var f = new AdminAppFactory { DisabledModules = [] };
        var admin = await SuperAdminClient(f);

        var add = await (await admin.PostJson("/api/v1/sys/dict/type",
            new { code = "off_channel", name = "停用渠道", sort = 1, enabled = true })).ReadEnvelope();
        var typeId = add.GetProperty("data").GetInt64();
        await admin.PostJson("/api/v1/sys/dict/item",
            new { dictTypeCode = "off_channel", label = "微信", value = "wx", sort = 1, enabled = true });

        Assert.Single((await (await admin.GetAsync("/api/v1/sys/dict/items/off_channel")).ReadEnvelope())
            .GetProperty("data").EnumerateArray());

        await admin.PutJson($"/api/v1/sys/dict/type/{typeId}",
            new { code = "off_channel", name = "停用渠道", sort = 1, enabled = false });

        var after = await (await admin.GetAsync("/api/v1/sys/dict/items/off_channel")).ReadEnvelope();
        Assert.Equal(0, after.GetProperty("code").GetInt32());
        Assert.Empty(after.GetProperty("data").EnumerateArray());
    }

    [Fact]
    public async Task Update_type_changes_name_but_code_stays_immutable()
    {
        using var f = new AdminAppFactory { DisabledModules = [] };
        var admin = await SuperAdminClient(f);

        // 用非种子编码(种子已播 common_status / org_category / gender,撞了会被唯一约束拒、AddType 返回错误信封)
        var add = await (await admin.PostJson("/api/v1/sys/dict/type",
            new { code = "biz_grade", name = "等级", sort = 1, enabled = true })).ReadEnvelope();
        Assert.Equal(0, add.GetProperty("code").GetInt32());
        var typeId = add.GetProperty("data").GetInt64();

        // 服务层显式忽略 Code 更新(DictService.UpdateTypeAsync 只改 Name/Sort/Enabled/Remark),
        // 这里故意传一个不同的 code,验证它被无声丢弃、不是报错。
        var update = await (await admin.PutJson($"/api/v1/sys/dict/type/{typeId}",
            new { code = "biz_grade-changed", name = "等级(已更新)", sort = 2, enabled = false, remark = "更新备注" })).ReadEnvelope();
        Assert.Equal(0, update.GetProperty("code").GetInt32());

        var get = await (await admin.GetAsync($"/api/v1/sys/dict/type/{typeId}")).ReadEnvelope();
        Assert.Equal(0, get.GetProperty("code").GetInt32());
        var data = get.GetProperty("data");
        Assert.Equal("biz_grade", data.GetProperty("code").GetString());           // Code 未变
        Assert.Equal("等级(已更新)", data.GetProperty("name").GetString());          // Name 已变
        Assert.False(data.GetProperty("enabled").GetBoolean());                    // Enabled 已变
    }

    [Fact]
    public async Task Delete_type_cascades_its_items()
    {
        using var f = new AdminAppFactory { DisabledModules = [] };
        var admin = await SuperAdminClient(f);

        var add = await (await admin.PostJson("/api/v1/sys/dict/type",
            new { code = "cascade_type", name = "级联测试类型", sort = 1, enabled = true })).ReadEnvelope();
        var typeId = add.GetProperty("data").GetInt64();
        await admin.PostJson("/api/v1/sys/dict/item",
            new { dictTypeCode = "cascade_type", label = "项A", value = "a", sort = 1, enabled = true });

        var beforeDelete = await (await admin.GetAsync("/api/v1/sys/dict/items/cascade_type")).ReadEnvelope();
        Assert.Single(beforeDelete.GetProperty("data").EnumerateArray());

        var delete = await (await admin.DeleteAsync($"/api/v1/sys/dict/type/{typeId}")).ReadEnvelope();
        Assert.Equal(0, delete.GetProperty("code").GetInt32());

        var afterDelete = await (await admin.GetAsync("/api/v1/sys/dict/items/cascade_type")).ReadEnvelope();
        Assert.Empty(afterDelete.GetProperty("data").EnumerateArray());

        // 类型本身也已不存在:GetTypeAsync 找不到时抛 ErrorCode.DictTypeNotFound (43001)
        var getDeletedType = await (await admin.GetAsync($"/api/v1/sys/dict/type/{typeId}")).ReadEnvelope();
        Assert.Equal(43001, getDeletedType.GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task Batch_delete_types_removes_all()
    {
        using var f = new AdminAppFactory { DisabledModules = [] };
        var admin = await SuperAdminClient(f);

        var add1 = await (await admin.PostJson("/api/v1/sys/dict/type",
            new { code = "batch_t1", name = "批删类型1", sort = 1, enabled = true })).ReadEnvelope();
        var add2 = await (await admin.PostJson("/api/v1/sys/dict/type",
            new { code = "batch_t2", name = "批删类型2", sort = 2, enabled = true })).ReadEnvelope();
        var id1 = add1.GetProperty("data").GetInt64();
        var id2 = add2.GetProperty("data").GetInt64();

        var batchDelete = await (await admin.PostJson("/api/v1/sys/dict/type/batch-delete",
            new { ids = new[] { id1, id2 } })).ReadEnvelope();
        Assert.Equal(0, batchDelete.GetProperty("code").GetInt32());

        var get1 = await (await admin.GetAsync($"/api/v1/sys/dict/type/{id1}")).ReadEnvelope();
        var get2 = await (await admin.GetAsync($"/api/v1/sys/dict/type/{id2}")).ReadEnvelope();
        Assert.Equal(43001, get1.GetProperty("code").GetInt32());
        Assert.Equal(43001, get2.GetProperty("code").GetInt32());
    }

    // ── QA13: Seed data protection ──────────────────────────────────────

    [Fact]
    public async Task Delete_seed_dict_type_returns_SeedDataProtected()
    {
        using var f = new AdminAppFactory { DisabledModules = [] };
        var admin = await SuperAdminClient(f);

        // Id=1 is the seed dict type "common_status"
        var env = await (await admin.DeleteAsync("/api/v1/sys/dict/type/1")).ReadEnvelope();
        Assert.Equal(43010, env.GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task Delete_seed_dict_item_returns_SeedDataProtected()
    {
        using var f = new AdminAppFactory { DisabledModules = [] };
        var admin = await SuperAdminClient(f);

        // Id=1 is the seed dict item under "common_status"
        var env = await (await admin.DeleteAsync("/api/v1/sys/dict/item/1")).ReadEnvelope();
        Assert.Equal(43010, env.GetProperty("code").GetInt32());
    }

    // ── QA13: Dict item value uniqueness ────────────────────────────────

    [Fact]
    public async Task Add_duplicate_dict_item_value_returns_DictItemValueExists()
    {
        using var f = new AdminAppFactory { DisabledModules = [] };
        var admin = await SuperAdminClient(f);

        await admin.PostJson("/api/v1/sys/dict/type",
            new { code = "dup_val_test", name = "值唯一测试", sort = 1, enabled = true });
        await admin.PostJson("/api/v1/sys/dict/item",
            new { dictTypeCode = "dup_val_test", label = "标签A", value = "same_val", sort = 1, enabled = true });

        var dup = await (await admin.PostJson("/api/v1/sys/dict/item",
            new { dictTypeCode = "dup_val_test", label = "标签B", value = "same_val", sort = 2, enabled = true })).ReadEnvelope();
        Assert.Equal(43011, dup.GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task Soft_deleted_dict_item_allows_recreating_same_value_while_active_duplicates_still_fail()
    {
        using var f = new AdminAppFactory { DisabledModules = [] };
        var admin = await SuperAdminClient(f);

        var addType = await (await admin.PostJson("/api/v1/sys/dict/type",
            new { code = "reusable_val_type", name = "可复用编码字典", sort = 1, enabled = true })).ReadEnvelope();
        Assert.Equal(0, addType.GetProperty("code").GetInt32());

        var firstAdd = await (await admin.PostJson("/api/v1/sys/dict/item",
            new { dictTypeCode = "reusable_val_type", label = "旧项", value = "code_a", sort = 1, enabled = true })).ReadEnvelope();
        Assert.Equal(0, firstAdd.GetProperty("code").GetInt32());
        var firstId = firstAdd.GetProperty("data").GetInt64();

        var deleteFirst = await (await admin.DeleteAsync($"/api/v1/sys/dict/item/{firstId}")).ReadEnvelope();
        Assert.Equal(0, deleteFirst.GetProperty("code").GetInt32());

        // 历史软删行保留原始 DictTypeCode 与 Value 供审计
        using (var scope = f.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var deletedRow = await db.Queryable<SysDictItem>().ClearFilter<ISoftDelete>()
                .Where(i => i.Id == firstId).FirstAsync();
            Assert.NotNull(deletedRow);
            Assert.True(deletedRow!.IsDelete);
            Assert.Equal("reusable_val_type", deletedRow.DictTypeCode);
            Assert.Equal("code_a", deletedRow.Value);
        }

        // 软删后以相同 (DictTypeCode, Value) 重新新增必须成功
        var secondAdd = await (await admin.PostJson("/api/v1/sys/dict/item",
            new { dictTypeCode = "reusable_val_type", label = "新项", value = "code_a", sort = 2, enabled = true })).ReadEnvelope();
        Assert.Equal(0, secondAdd.GetProperty("code").GetInt32());
        var secondId = secondAdd.GetProperty("data").GetInt64();
        Assert.NotEqual(firstId, secondId);

        // 同类型下已存在未删除的相同 Value 时仍拒绝新增与改值冲突
        var dupActive = await (await admin.PostJson("/api/v1/sys/dict/item",
            new { dictTypeCode = "reusable_val_type", label = "重复项", value = "code_a", sort = 3, enabled = true })).ReadEnvelope();
        Assert.Equal((int)ErrorCode.DictItemValueExists, dupActive.GetProperty("code").GetInt32());

        var otherAdd = await (await admin.PostJson("/api/v1/sys/dict/item",
            new { dictTypeCode = "reusable_val_type", label = "另一项", value = "code_b", sort = 4, enabled = true })).ReadEnvelope();
        Assert.Equal(0, otherAdd.GetProperty("code").GetInt32());
        var otherId = otherAdd.GetProperty("data").GetInt64();

        var dupOnUpdate = await (await admin.PutJson($"/api/v1/sys/dict/item/{otherId}",
            new { dictTypeCode = "reusable_val_type", label = "改冲突值", value = "code_a", sort = 4, enabled = true })).ReadEnvelope();
        Assert.Equal((int)ErrorCode.DictItemValueExists, dupOnUpdate.GetProperty("code").GetInt32());

        // 软删活跃项 secondId 后，UpdateItemAsync 也可安全复用该 Value
        Assert.Equal(0, (await (await admin.DeleteAsync($"/api/v1/sys/dict/item/{secondId}")).ReadEnvelope()).GetProperty("code").GetInt32());
        var reuseOnUpdate = await (await admin.PutJson($"/api/v1/sys/dict/item/{otherId}",
            new { dictTypeCode = "reusable_val_type", label = "改回已删值", value = "code_a", sort = 4, enabled = true })).ReadEnvelope();
        Assert.Equal(0, reuseOnUpdate.GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task Add_and_update_item_reject_missing_or_deleted_dict_type()
    {
        using var f = new AdminAppFactory { DisabledModules = [] };
        var admin = await SuperAdminClient(f);

        var addMissing = await (await admin.PostJson("/api/v1/sys/dict/item",
            new { dictTypeCode = "nonexistent_type", label = "孤儿项", value = "orphan", sort = 1, enabled = true })).ReadEnvelope();
        Assert.Equal((int)ErrorCode.DictTypeNotFound, addMissing.GetProperty("code").GetInt32());

        var typeAdd = await (await admin.PostJson("/api/v1/sys/dict/type",
            new { code = "valid_parent_type", name = "有效类型", sort = 1, enabled = true })).ReadEnvelope();
        Assert.Equal(0, typeAdd.GetProperty("code").GetInt32());
        var itemAdd = await (await admin.PostJson("/api/v1/sys/dict/item",
            new { dictTypeCode = "valid_parent_type", label = "正常项", value = "ok", sort = 1, enabled = true })).ReadEnvelope();
        var itemId = itemAdd.GetProperty("data").GetInt64();

        var updateToMissing = await (await admin.PutJson($"/api/v1/sys/dict/item/{itemId}",
            new { dictTypeCode = "nonexistent_type", label = "迁移失败", value = "ok", sort = 1, enabled = true })).ReadEnvelope();
        Assert.Equal((int)ErrorCode.DictTypeNotFound, updateToMissing.GetProperty("code").GetInt32());

        var tempTypeAdd = await (await admin.PostJson("/api/v1/sys/dict/type",
            new { code = "deleted_parent_type", name = "待删类型", sort = 2, enabled = true })).ReadEnvelope();
        var tempTypeId = tempTypeAdd.GetProperty("data").GetInt64();
        Assert.Equal(0, (await (await admin.DeleteAsync($"/api/v1/sys/dict/type/{tempTypeId}")).ReadEnvelope()).GetProperty("code").GetInt32());

        var addToDeleted = await (await admin.PostJson("/api/v1/sys/dict/item",
            new { dictTypeCode = "deleted_parent_type", label = "落到已删类型", value = "x", sort = 1, enabled = true })).ReadEnvelope();
        Assert.Equal((int)ErrorCode.DictTypeNotFound, addToDeleted.GetProperty("code").GetInt32());

        var updateToDeleted = await (await admin.PutJson($"/api/v1/sys/dict/item/{itemId}",
            new { dictTypeCode = "deleted_parent_type", label = "改到已删类型", value = "ok", sort = 1, enabled = true })).ReadEnvelope();
        Assert.Equal((int)ErrorCode.DictTypeNotFound, updateToDeleted.GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task Delete_type_soft_deletes_items_isolates_recreated_type_and_purge_physically_cleans_items()
    {
        using var f = new AdminAppFactory { DisabledModules = [] };
        var admin = await SuperAdminClient(f);

        // 1) 创建类型 T1 与子项 I1，软删 T1 时子项应被软删（保留审计字段）而非物理清除
        var t1Id = (await (await admin.PostJson("/api/v1/sys/dict/type",
            new { code = "soft_cascade_type", name = "级联软删类型", sort = 1, enabled = true })).ReadEnvelope())
            .GetProperty("data").GetInt64();
        var i1Id = (await (await admin.PostJson("/api/v1/sys/dict/item",
            new { dictTypeCode = "soft_cascade_type", label = "旧子项", value = "v1", sort = 1, enabled = true })).ReadEnvelope())
            .GetProperty("data").GetInt64();

        var delResp = await (await admin.DeleteAsync($"/api/v1/sys/dict/type/{t1Id}")).ReadEnvelope();
        Assert.Equal(0, delResp.GetProperty("code").GetInt32());

        using (var scope = f.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var softDeletedItem = await db.Queryable<SysDictItem>().ClearFilter<ISoftDelete>()
                .Where(i => i.Id == i1Id).FirstAsync();
            Assert.NotNull(softDeletedItem);
            Assert.True(softDeletedItem!.IsDelete);
            Assert.Equal("soft_cascade_type", softDeletedItem.DictTypeCode);
            Assert.Equal("v1", softDeletedItem.Value);
            Assert.NotNull(softDeletedItem.UpdateTime);
            Assert.Equal(1L, softDeletedItem.UpdateUserId);
        }

        // 2) 新建同名类型 T2 不会串出 T1 的旧子项，且允许新增同 Value 新子项 I2
        var t2Resp = await (await admin.PostJson("/api/v1/sys/dict/type",
            new { code = "soft_cascade_type", name = "重建同名类型", sort = 2, enabled = true })).ReadEnvelope();
        Assert.Equal(0, t2Resp.GetProperty("code").GetInt32());
        var t2Id = t2Resp.GetProperty("data").GetInt64();
        Assert.NotEqual(t1Id, t2Id);

        var itemsAfterRecreate = await (await admin.GetAsync("/api/v1/sys/dict/items/soft_cascade_type")).ReadEnvelope();
        Assert.Empty(itemsAfterRecreate.GetProperty("data").EnumerateArray());
        var pageAfterRecreate = await (await admin.GetAsync("/api/v1/sys/dict/item/page?TypeCode=soft_cascade_type&Current=1&Size=20")).ReadEnvelope();
        Assert.Empty(pageAfterRecreate.GetProperty("data").GetProperty("items").EnumerateArray());

        var i2Resp = await (await admin.PostJson("/api/v1/sys/dict/item",
            new { dictTypeCode = "soft_cascade_type", label = "新子项", value = "v1", sort = 1, enabled = true })).ReadEnvelope();
        Assert.Equal(0, i2Resp.GetProperty("code").GetInt32());
        var i2Id = i2Resp.GetProperty("data").GetInt64();

        // 3) 回收站彻底删除 T1：物理清理 T1 及其旧软删子项 I1，同时保留重建同名类型 T2 的活跃子项 I2
        var purgeT1 = await (await admin.DeleteAsync($"/api/v1/sys/recycle/dict/{t1Id}")).ReadEnvelope();
        Assert.Equal(0, purgeT1.GetProperty("code").GetInt32());

        using (var scope = f.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            Assert.Null(await db.Queryable<SysDictType>().ClearFilter<ISoftDelete>().Where(t => t.Id == t1Id).FirstAsync());
            Assert.Null(await db.Queryable<SysDictItem>().ClearFilter<ISoftDelete>().Where(i => i.Id == i1Id).FirstAsync());
            Assert.NotNull(await db.Queryable<SysDictType>().Where(t => t.Id == t2Id).FirstAsync());
            Assert.NotNull(await db.Queryable<SysDictItem>().Where(i => i.Id == i2Id).FirstAsync());
        }

        // 4) 常规回收站彻底删除（无同名重建类型）：物理清理类型与全部已软删子项
        var t3Id = (await (await admin.PostJson("/api/v1/sys/dict/type",
            new { code = "purge_plain_type", name = "常规彻底删除类型", sort = 3, enabled = true })).ReadEnvelope())
            .GetProperty("data").GetInt64();
        var i3Id = (await (await admin.PostJson("/api/v1/sys/dict/item",
            new { dictTypeCode = "purge_plain_type", label = "待清理项", value = "p1", sort = 1, enabled = true })).ReadEnvelope())
            .GetProperty("data").GetInt64();
        Assert.Equal(0, (await (await admin.DeleteAsync($"/api/v1/sys/dict/type/{t3Id}")).ReadEnvelope()).GetProperty("code").GetInt32());
        Assert.Equal(0, (await (await admin.DeleteAsync($"/api/v1/sys/recycle/dict/{t3Id}")).ReadEnvelope()).GetProperty("code").GetInt32());

        using (var scope = f.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            Assert.Null(await db.Queryable<SysDictType>().ClearFilter<ISoftDelete>().Where(t => t.Id == t3Id).FirstAsync());
            Assert.Null(await db.Queryable<SysDictItem>().ClearFilter<ISoftDelete>().Where(i => i.Id == i3Id).FirstAsync());
        }
    }

    [Fact]
    public async Task Outer_transaction_rollback_reverts_dict_writes_without_firing_events_or_cache_invalidation()
    {
        var eventBus = new RecordingDictEventBus();
        using var f = new AdminAppFactory
        {
            DisabledModules = [],
            Overrides = s => s.Replace(ServiceDescriptor.Singleton<IEventBus>(eventBus)),
        };

        using var scope = f.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<ISqlSugarClient>();
        var dict = sp.GetRequiredService<IDictService>();
        var cache = sp.GetRequiredService<ICacheProvider>();
        var itemRepo = sp.GetRequiredService<IRepository<SysDictItem>>();

        const string typeCode = "tx_dict_rollback";
        var typeId = await dict.AddTypeAsync(new DictTypeInput { Code = typeCode, Name = "事务回滚测试字典", Sort = 1, Enabled = true });
        var baseItemId = await dict.AddItemAsync(new DictItemInput { DictTypeCode = typeCode, Label = "初始项", Value = "init", Sort = 1, Enabled = true });

        // 预热缓存并清空之前的事件记录
        var warmed = await dict.GetItemsByTypeAsync(typeCode);
        Assert.Single(warmed);
        Assert.NotNull(await cache.GetAsync<List<SysDictItem>>(CacheKeys.DictItems(typeCode)));
        eventBus.Clear();

        // 1) 外层事务内 AddItemAsync 后回滚：数据库回滚、缓存未失效、事件未发布
        await Assert.ThrowsAsync<SimulatedRollbackException>(() => db.ExecuteInTransactionAsync(async () =>
        {
            await dict.AddItemAsync(new DictItemInput { DictTypeCode = typeCode, Label = "回滚新增项", Value = "rb_add", Sort = 2, Enabled = true });
            Assert.NotNull(await cache.GetAsync<List<SysDictItem>>(CacheKeys.DictItems(typeCode)));
            Assert.Empty(eventBus.DictEvents);
            throw new SimulatedRollbackException("rollback after add");
        }));
        Assert.False(await itemRepo.AsQueryable().ClearFilter<ISoftDelete>().AnyAsync(i => i.DictTypeCode == typeCode && i.Value == "rb_add"));
        Assert.NotNull(await cache.GetAsync<List<SysDictItem>>(CacheKeys.DictItems(typeCode)));
        Assert.Empty(eventBus.DictEvents);

        // 2) 外层事务内 UpdateItemAsync 后回滚：数据库回滚、缓存未失效、事件未发布
        await Assert.ThrowsAsync<SimulatedRollbackException>(() => db.ExecuteInTransactionAsync(async () =>
        {
            await dict.UpdateItemAsync(baseItemId, new DictItemInput { DictTypeCode = typeCode, Label = "被回滚的修改", Value = "rb_upd", Sort = 9, Enabled = false });
            Assert.NotNull(await cache.GetAsync<List<SysDictItem>>(CacheKeys.DictItems(typeCode)));
            Assert.Empty(eventBus.DictEvents);
            throw new SimulatedRollbackException("rollback after update");
        }));
        var afterUpdateRollback = await itemRepo.GetByIdAsync(baseItemId);
        Assert.NotNull(afterUpdateRollback);
        Assert.Equal("初始项", afterUpdateRollback!.Label);
        Assert.Equal("init", afterUpdateRollback.Value);
        Assert.True(afterUpdateRollback.Enabled);
        Assert.NotNull(await cache.GetAsync<List<SysDictItem>>(CacheKeys.DictItems(typeCode)));
        Assert.Empty(eventBus.DictEvents);

        // 3) 外层事务内 DeleteItemAsync 后回滚：数据库回滚、缓存未失效、事件未发布
        await Assert.ThrowsAsync<SimulatedRollbackException>(() => db.ExecuteInTransactionAsync(async () =>
        {
            await dict.DeleteItemAsync(baseItemId);
            Assert.NotNull(await cache.GetAsync<List<SysDictItem>>(CacheKeys.DictItems(typeCode)));
            Assert.Empty(eventBus.DictEvents);
            throw new SimulatedRollbackException("rollback after delete item");
        }));
        var afterDeleteRollback = await itemRepo.AsQueryable().ClearFilter<ISoftDelete>().Where(i => i.Id == baseItemId).FirstAsync();
        Assert.NotNull(afterDeleteRollback);
        Assert.False(afterDeleteRollback!.IsDelete);
        Assert.NotNull(await cache.GetAsync<List<SysDictItem>>(CacheKeys.DictItems(typeCode)));
        Assert.Empty(eventBus.DictEvents);

        // 4) 外层事务内 DeleteTypeAsync 后回滚：类型与子项完整回滚、缓存未失效、事件未发布
        await Assert.ThrowsAsync<SimulatedRollbackException>(() => db.ExecuteInTransactionAsync(async () =>
        {
            await dict.DeleteTypeAsync(typeId);
            Assert.NotNull(await cache.GetAsync<List<SysDictItem>>(CacheKeys.DictItems(typeCode)));
            Assert.Empty(eventBus.DictEvents);
            throw new SimulatedRollbackException("rollback after delete type");
        }));
        var typeAfterRollback = await db.Queryable<SysDictType>().ClearFilter<ISoftDelete>().Where(t => t.Id == typeId).FirstAsync();
        Assert.NotNull(typeAfterRollback);
        Assert.False(typeAfterRollback!.IsDelete);
        Assert.Equal(typeCode, typeAfterRollback.Code);
        Assert.False((await itemRepo.AsQueryable().ClearFilter<ISoftDelete>().Where(i => i.Id == baseItemId).FirstAsync())!.IsDelete);
        Assert.NotNull(await cache.GetAsync<List<SysDictItem>>(CacheKeys.DictItems(typeCode)));
        Assert.Empty(eventBus.DictEvents);

        // 5) 未托管原生 BeginTranAsync：EnsureAfterCommitSupported 写前拦截，不脏库也不发事件
        await db.Ado.BeginTranAsync();
        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                dict.AddItemAsync(new DictItemInput { DictTypeCode = typeCode, Label = "原生事务项", Value = "raw_tx", Sort = 3, Enabled = true }));
            await db.Ado.CommitTranAsync();
        }
        finally
        {
            if (db.Ado.Transaction is not null)
                await db.Ado.RollbackTranAsync();
        }
        Assert.False(await itemRepo.AsQueryable().ClearFilter<ISoftDelete>().AnyAsync(i => i.DictTypeCode == typeCode && i.Value == "raw_tx"));
        Assert.Empty(eventBus.DictEvents);

        // 6) 外层事务提交成功：事务结束前不触发，提交后立即失效缓存并发布 DictChangedEvent
        await db.ExecuteInTransactionAsync(async () =>
        {
            await dict.AddItemAsync(new DictItemInput { DictTypeCode = typeCode, Label = "提交新增项", Value = "committed_add", Sort = 2, Enabled = true });
            Assert.NotNull(await cache.GetAsync<List<SysDictItem>>(CacheKeys.DictItems(typeCode)));
            Assert.Empty(eventBus.DictEvents);
        });
        Assert.True(await itemRepo.AnyAsync(i => i.DictTypeCode == typeCode && i.Value == "committed_add"));
        Assert.Null(await cache.GetAsync<List<SysDictItem>>(CacheKeys.DictItems(typeCode)));
        var published = Assert.Single(eventBus.DictEvents);
        Assert.Equal(typeCode, published.TypeCode);
    }

    [Fact]
    public async Task Dict_item_queries_sort_deterministically_by_sort_then_id()
    {
        using var f = new AdminAppFactory { DisabledModules = [] };
        using var scope = f.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var dict = sp.GetRequiredService<IDictService>();
        var items = sp.GetRequiredService<IRepository<SysDictItem>>();

        const string typeCode = "deterministic_sort_dict";
        await dict.AddTypeAsync(new DictTypeInput { Code = typeCode, Name = "排序稳定性测试", Sort = 1, Enabled = true });

        // 刻意以乱序 Id 插入同 Sort 值的字典项，验证按 (Sort, Id) 升序稳定输出
        await items.InsertAsync(new SysDictItem { Id = 5003, DictTypeCode = typeCode, Label = "第三", Value = "v3", Sort = 10, Enabled = true });
        await items.InsertAsync(new SysDictItem { Id = 5001, DictTypeCode = typeCode, Label = "第一", Value = "v1", Sort = 10, Enabled = true });
        await items.InsertAsync(new SysDictItem { Id = 5002, DictTypeCode = typeCode, Label = "第二", Value = "v2", Sort = 10, Enabled = true });

        var enabledItems = await dict.GetItemsByTypeAsync(typeCode);
        Assert.Equal([5001L, 5002L, 5003L], enabledItems.Select(i => i.Id).ToArray());

        var paged = await dict.PageItemsAsync(new DictItemPageInput { TypeCode = typeCode, Current = 1, Size = 10 });
        Assert.Equal([5001L, 5002L, 5003L], paged.Items.Select(i => i.Id).ToArray());
    }

    [Fact]
    public async Task Batch_delete_types_soft_deletes_items_and_rolls_back_atomically_on_outer_failure()
    {
        var eventBus = new RecordingDictEventBus();
        using var f = new AdminAppFactory
        {
            DisabledModules = [],
            Overrides = s => s.Replace(ServiceDescriptor.Singleton<IEventBus>(eventBus)),
        };

        using var scope = f.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<ISqlSugarClient>();
        var dict = sp.GetRequiredService<IDictService>();
        var cache = sp.GetRequiredService<ICacheProvider>();

        var t1Id = await dict.AddTypeAsync(new DictTypeInput { Code = "batch_soft_1", Name = "批删软删1", Sort = 1, Enabled = true });
        var t2Id = await dict.AddTypeAsync(new DictTypeInput { Code = "batch_soft_2", Name = "批删软删2", Sort = 2, Enabled = true });
        var i1Id = await dict.AddItemAsync(new DictItemInput { DictTypeCode = "batch_soft_1", Label = "项1", Value = "v1", Sort = 1, Enabled = true });
        var i2Id = await dict.AddItemAsync(new DictItemInput { DictTypeCode = "batch_soft_2", Label = "项2", Value = "v2", Sort = 1, Enabled = true });

        Assert.Single(await dict.GetItemsByTypeAsync("batch_soft_1"));
        Assert.Single(await dict.GetItemsByTypeAsync("batch_soft_2"));
        eventBus.Clear();

        // 1) 外层事务内 DeleteItemsBatchAsync 回滚：两项与缓存均恢复原状，无事件
        await Assert.ThrowsAsync<SimulatedRollbackException>(() => db.ExecuteInTransactionAsync(async () =>
        {
            await dict.DeleteItemsBatchAsync([i1Id, i2Id]);
            throw new SimulatedRollbackException("rollback batch items");
        }));
        Assert.False((await db.Queryable<SysDictItem>().ClearFilter<ISoftDelete>().Where(i => i.Id == i1Id).FirstAsync())!.IsDelete);
        Assert.False((await db.Queryable<SysDictItem>().ClearFilter<ISoftDelete>().Where(i => i.Id == i2Id).FirstAsync())!.IsDelete);
        Assert.NotNull(await cache.GetAsync<List<SysDictItem>>(CacheKeys.DictItems("batch_soft_1")));
        Assert.NotNull(await cache.GetAsync<List<SysDictItem>>(CacheKeys.DictItems("batch_soft_2")));
        Assert.Empty(eventBus.DictEvents);

        // 2) 外层事务内 DeleteTypesBatchAsync 回滚：两类型与子项完整回滚，无事件
        await Assert.ThrowsAsync<SimulatedRollbackException>(() => db.ExecuteInTransactionAsync(async () =>
        {
            await dict.DeleteTypesBatchAsync([t1Id, t2Id]);
            throw new SimulatedRollbackException("rollback batch types");
        }));
        Assert.False((await db.Queryable<SysDictType>().ClearFilter<ISoftDelete>().Where(t => t.Id == t1Id).FirstAsync())!.IsDelete);
        Assert.False((await db.Queryable<SysDictType>().ClearFilter<ISoftDelete>().Where(t => t.Id == t2Id).FirstAsync())!.IsDelete);
        Assert.False((await db.Queryable<SysDictItem>().ClearFilter<ISoftDelete>().Where(i => i.Id == i1Id).FirstAsync())!.IsDelete);
        Assert.False((await db.Queryable<SysDictItem>().ClearFilter<ISoftDelete>().Where(i => i.Id == i2Id).FirstAsync())!.IsDelete);
        Assert.Empty(eventBus.DictEvents);

        // 3) 正常 DeleteTypesBatchAsync：两类型及其子项全部为软删除（保留历史行），缓存失效并发布两类型事件
        await dict.DeleteTypesBatchAsync([t1Id, t2Id]);
        var i1After = await db.Queryable<SysDictItem>().ClearFilter<ISoftDelete>().Where(i => i.Id == i1Id).FirstAsync();
        var i2After = await db.Queryable<SysDictItem>().ClearFilter<ISoftDelete>().Where(i => i.Id == i2Id).FirstAsync();
        Assert.NotNull(i1After);
        Assert.NotNull(i2After);
        Assert.True(i1After!.IsDelete);
        Assert.True(i2After!.IsDelete);
        Assert.Null(await cache.GetAsync<List<SysDictItem>>(CacheKeys.DictItems("batch_soft_1")));
        Assert.Null(await cache.GetAsync<List<SysDictItem>>(CacheKeys.DictItems("batch_soft_2")));
        Assert.Equal(["batch_soft_1", "batch_soft_2"], eventBus.DictEvents.Select(e => e.TypeCode).OrderBy(x => x).ToArray());
    }

    private sealed class SimulatedRollbackException(string message) : Exception(message);

    private sealed class RecordingDictEventBus : IEventBus
    {
        private readonly ConcurrentQueue<DictChangedEvent> _dictEvents = new();

        public IReadOnlyList<DictChangedEvent> DictEvents => _dictEvents.ToArray();

        public void Clear()
        {
            while (_dictEvents.TryDequeue(out _)) { }
        }

        public ValueTask PublishAsync<TEvent>(TEvent @event, CancellationToken cancellationToken = default) where TEvent : notnull
        {
            if (@event is DictChangedEvent dictChanged)
                _dictEvents.Enqueue(dictChanged);
            return ValueTask.CompletedTask;
        }

        public IDisposable Subscribe<TEvent>(Func<TEvent, CancellationToken, Task> handler) where TEvent : notnull =>
            NoopDisposable.Instance;

        private sealed class NoopDisposable : IDisposable
        {
            public static readonly NoopDisposable Instance = new();
            public void Dispose() { }
        }
    }
}
