using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using TenonAdmin.Core;
using TenonAdmin.Services;
using TenonAdmin.SqlSugar;

namespace TenonAdmin.Tests;

public class DictSystemProtectionTests
{
    [Fact]
    public async Task System_type_and_item_reject_identifier_changes_and_disable_but_allow_display_edits()
    {
        using var app = new AdminAppFactory { DisabledModules = [] };
        using var admin = await LoginAsync(app);
        using var scope = app.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var type = new SysDictType { Code = "protected_type", Name = "原名称", IsSystem = true };
        var item = new SysDictItem { DictTypeCode = type.Code, Label = "原标签", Value = "original", IsSystem = true };
        await sp.GetRequiredService<IRepository<SysDictType>>().InsertAsync(type);
        await sp.GetRequiredService<IRepository<SysDictItem>>().InsertAsync(item);
        var typeUrl = $"/api/v1/sys/dict/type/{type.Id}";
        var itemUrl = $"/api/v1/sys/dict/item/{item.Id}";
        var typeEdit = new DictTypeInput { Code = type.Code, Name = "新名称", Sort = 7, Remark = "新备注" };
        var itemEdit = new DictItemInput { DictTypeCode = type.Code, Label = "新标签", Value = item.Value, Sort = 5 };

        await AssertProtectedAsync(await admin.PutJson(typeUrl, typeEdit with { Code = "other_type" }));
        await AssertProtectedAsync(await admin.PutJson(typeUrl, typeEdit with { Enabled = false }));
        await AssertProtectedAsync(await admin.PutJson(itemUrl, itemEdit with { DictTypeCode = "other_type" }));
        await AssertProtectedAsync(await admin.PutJson(itemUrl, itemEdit with { Value = "other_value" }));
        await AssertProtectedAsync(await admin.PutJson(itemUrl, itemEdit with { Enabled = false }));
        Assert.Equal(type.Name, (await AssertSuccessAsync(await admin.GetAsync(typeUrl))).GetProperty("name").GetString());
        var itemsUrl = $"/api/v1/sys/dict/item/page?TypeCode={type.Code}";
        var itemBefore = Assert.Single((await AssertSuccessAsync(await admin.GetAsync(itemsUrl)))
            .GetProperty("items").EnumerateArray());
        Assert.Equal(item.Label, itemBefore.GetProperty("label").GetString());

        await AssertSuccessAsync(await admin.PutJson(typeUrl, new
        {
            typeEdit.Code, typeEdit.Name, typeEdit.Sort, typeEdit.Remark, typeEdit.Enabled, isSystem = false,
        }));
        await AssertSuccessAsync(await admin.PutJson(itemUrl, new
        {
            itemEdit.DictTypeCode, itemEdit.Label, itemEdit.Value, itemEdit.Sort, itemEdit.Enabled, isSystem = false,
        }));

        var updatedType = await AssertSuccessAsync(await admin.GetAsync(typeUrl));
        Assert.Equal(type.Code, updatedType.GetProperty("code").GetString());
        Assert.Equal(typeEdit.Name, updatedType.GetProperty("name").GetString());
        Assert.Equal(typeEdit.Sort, updatedType.GetProperty("sort").GetInt32());
        Assert.Equal(typeEdit.Remark, updatedType.GetProperty("remark").GetString());
        Assert.True(updatedType.GetProperty("enabled").GetBoolean());
        Assert.True(updatedType.GetProperty("isSystem").GetBoolean());
        var updatedItem = Assert.Single((await AssertSuccessAsync(await admin.GetAsync(itemsUrl)))
            .GetProperty("items").EnumerateArray());
        Assert.Equal(type.Code, updatedItem.GetProperty("dictTypeCode").GetString());
        Assert.Equal(itemEdit.Label, updatedItem.GetProperty("label").GetString());
        Assert.Equal(itemEdit.Sort, updatedItem.GetProperty("sort").GetInt32());
        Assert.Equal(item.Value, updatedItem.GetProperty("value").GetString());
        Assert.True(updatedItem.GetProperty("enabled").GetBoolean());
        Assert.True(updatedItem.GetProperty("isSystem").GetBoolean());
    }

    [Fact]
    public async Task Delete_protection_checks_the_entire_batch_and_prevents_cascading_into_system_items()
    {
        using var app = new AdminAppFactory { DisabledModules = [] };
        using var admin = await LoginAsync(app);
        using var scope = app.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var types = sp.GetRequiredService<IRepository<SysDictType>>();
        var items = sp.GetRequiredService<IRepository<SysDictItem>>();
        var systemType = new SysDictType { Code = "protected_type", Name = "内置类型", IsSystem = true };
        var parent = new SysDictType { Code = "protected_parent", Name = "内置项所属类型" };
        var ordinary = new SysDictType { Code = "ordinary_type", Name = "普通类型" };
        await types.InsertAsync(systemType);
        await types.InsertAsync(parent);
        await types.InsertAsync(ordinary);
        var systemItem = new SysDictItem { DictTypeCode = parent.Code, Label = "内置项", Value = "system", IsSystem = true };
        var ordinaryItem = new SysDictItem { DictTypeCode = parent.Code, Label = "普通项", Value = "ordinary" };
        await items.InsertAsync(systemItem);
        await items.InsertAsync(ordinaryItem);

        await AssertProtectedAsync(await admin.DeleteAsync($"/api/v1/sys/dict/type/{systemType.Id}"));
        await AssertProtectedAsync(await admin.DeleteAsync($"/api/v1/sys/recycle/dict/{systemType.Id}"));
        await AssertProtectedAsync(await admin.DeleteAsync($"/api/v1/sys/dict/type/{parent.Id}"));
        await AssertProtectedAsync(await admin.DeleteAsync($"/api/v1/sys/dict/item/{systemItem.Id}"));
        await AssertProtectedAsync(await admin.PostJson("/api/v1/sys/dict/type/batch-delete", new { ids = new[] { ordinary.Id, systemType.Id } }));
        await AssertProtectedAsync(await admin.PostJson("/api/v1/sys/dict/type/batch-delete", new { ids = new[] { ordinary.Id, parent.Id } }));
        await AssertProtectedAsync(await admin.PostJson("/api/v1/sys/dict/item/batch-delete", new { ids = new[] { ordinaryItem.Id, systemItem.Id } }));

        Assert.NotNull(await types.GetByIdAsync(systemType.Id));
        Assert.NotNull(await types.GetByIdAsync(parent.Id));
        Assert.NotNull(await types.GetByIdAsync(ordinary.Id));
        Assert.NotNull(await items.GetByIdAsync(systemItem.Id));
        Assert.NotNull(await items.GetByIdAsync(ordinaryItem.Id));
        await AssertSuccessAsync(await admin.DeleteAsync($"/api/v1/sys/dict/type/{ordinary.Id}"));
        await AssertSuccessAsync(await admin.DeleteAsync($"/api/v1/sys/dict/item/{ordinaryItem.Id}"));
        await AssertSuccessAsync(await admin.DeleteAsync($"/api/v1/sys/recycle/dict/{ordinary.Id}"));
        await types.DeleteAsync(systemType.Id);
        await AssertProtectedAsync(await admin.DeleteAsync($"/api/v1/sys/recycle/dict/{systemType.Id}"));
    }

    private static async Task<HttpClient> LoginAsync(AdminAppFactory app)
    {
        var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", await client.LoginToken("superAdmin", "Test@123456"));
        return client;
    }

    private static async Task AssertProtectedAsync(HttpResponseMessage response)
    {
        using (response)
        {
            var envelope = await response.ReadEnvelope();
            Assert.Equal((int)ErrorCode.SystemDictProtected, envelope.GetProperty("code").GetInt32());
            Assert.Equal("error.dict.systemProtected", envelope.GetProperty("msgKey").GetString());
        }
    }

    private static async Task<JsonElement> AssertSuccessAsync(HttpResponseMessage response)
    {
        using (response)
        {
            var envelope = await response.ReadEnvelope();
            Assert.Equal(0, envelope.GetProperty("code").GetInt32());
            return envelope.GetProperty("data");
        }
    }
}
