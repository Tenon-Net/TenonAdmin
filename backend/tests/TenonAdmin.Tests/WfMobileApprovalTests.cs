using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using SqlSugar;
using TenonAdmin.Core;
using TenonAdmin.Services;
using TenonAdmin.SqlSugar;
using TenonAdmin.Workflow;

namespace TenonAdmin.Tests;

/// <summary>
/// 移动端免登分享审批（Issue #101）端到端集成与安全契约测试：
/// 默认关闭、两层开关（节点 + 个人）、随机令牌哈希落库、提取码信封锁、5 次锁定、
/// 会签/或签一人一链独立失效、附件签名直链与隐藏字段裁剪、桌面表单守卫、审计归属及管理端作废。
/// </summary>
public class WfMobileApprovalTests
{
    private const string Password = "MobileApproval@123";
    private const string BaseUrl = "https://approval.example.test";

    [Fact]
    public async Task Disabled_by_default_returns_disabled_envelope_and_rejects_send()
    {
        using var factory = new WorkflowAppFactory();
        var (starter, approver) = await SeedUsersAsync(factory, "mob-off");
        var starterClient = await LoginClientAsync(factory, starter.Account);
        var (defId, _) = await PublishModelAsync(factory, "默认关闭流程", TwoApproverModel(approver.Id, starter.Id, allowMobile: true));
        var (instanceId, taskId) = await StartInstanceAsync(starterClient, defId, "BIZ-OFF-1", new { amount = 1200, reason = "出差" });

        var send = await (await starterClient.PostJson("/api/v1/workflow/mobile-share/send", new
        {
            instanceId,
            taskId,
        })).ReadEnvelope();
        Assert.Equal(WorkflowErrorCode.MobileApprovalDisabled, send.GetProperty("code").GetInt32());

        var pref = await (await starterClient.GetAsync("/api/v1/workflow/mobile-share/preference")).ReadEnvelope();
        Assert.Equal(0, pref.GetProperty("code").GetInt32());
        Assert.False(pref.GetProperty("data").GetProperty("hostEnabled").GetBoolean());

        var anon = factory.CreateClient();
        anon.DefaultRequestHeaders.Add(WfMobilePublicController.ShareTokenHeader, "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
        var env = await (await anon.GetAsync("/api/v1/workflow/mobile/envelope")).ReadEnvelope();
        Assert.Equal(0, env.GetProperty("code").GetInt32());
        Assert.Equal("disabled", env.GetProperty("data").GetProperty("state").GetString());
    }

    [Fact]
    public async Task Two_tier_switch_issues_only_for_enabled_cosigner_and_isolates_decisions()
    {
        var delivery = new CapturingDelivery();
        using var factory = CreateEnabledFactory(delivery);

        var (starter, alice) = await SeedUsersAsync(factory, "mob-a");
        var (_, bob) = await SeedUsersAsync(factory, "mob-b");

        var starterClient = await LoginClientAsync(factory, starter.Account);
        var aliceClient = await LoginClientAsync(factory, alice.Account);
        var bobClient = await LoginClientAsync(factory, bob.Account);

        // 仅 Alice 打开个人开关，Bob 保持关闭。
        await SetMobilePrefAsync(aliceClient, true);
        await SetMobilePrefAsync(bobClient, false);

        // 节点禁用手机审批时，即使个人打开也不签发。
        var (blockedDefId, _) = await PublishModelAsync(
            factory, "禁止手机审批流程", TwoApproverModel(alice.Id, bob.Id, allowMobile: false));
        var (blockedInstId, blockedTaskId) = await StartInstanceAsync(
            starterClient, blockedDefId, "BIZ-NO-MOBILE", new { amount = 500, reason = "禁用测试" });
        Assert.Empty(delivery.Messages);

        var sendDisabledNode = await (await starterClient.PostJson("/api/v1/workflow/mobile-share/send", new
        {
            instanceId = blockedInstId,
            taskId = blockedTaskId,
        })).ReadEnvelope();
        Assert.Equal(WorkflowErrorCode.MobileApprovalNotAllowed, sendDisabledNode.GetProperty("code").GetInt32());

        // 节点允许时，发起后只给 Alice 签发链接与提取码，不给 Bob 签发。
        var (defId, _) = await PublishModelAsync(
            factory, "差旅报销", TwoApproverModel(alice.Id, bob.Id, allowMobile: true, withAttachment: true));

        // 发起人上传一个可见附件和一个隐藏附件，确认移动端只透出可见附件签名直链。
        var visibleFileId = await InsertFileAsync(factory, starter.Id, "receipt.png", ".png", 1024);
        var hiddenFileId = await InsertFileAsync(factory, starter.Id, "secret.pdf", ".pdf", 2048);

        var (instanceId, taskId) = await StartInstanceAsync(starterClient, defId, "EXP-2026-001", new
        {
            amount = 8888.50,
            reason = "上海出差",
            secretNote = "仅发起人可见",
            receipt = visibleFileId,
            hiddenDoc = hiddenFileId,
        });

        Assert.Single(delivery.Messages);
        var aliceMsg = delivery.Messages[0];
        Assert.Equal(alice.Id, aliceMsg.UserId);
        Assert.Equal(taskId, aliceMsg.TaskId);
        Assert.Equal(4, aliceMsg.AccessCode.Length);
        Assert.Equal($"{BaseUrl}/m/approve#t={Uri.EscapeDataString(aliceMsg.ShareToken)}", aliceMsg.ShareUrl);

        // 确认数据库不落明文 token 与明文 4 位提取码。
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var stored = await db.Queryable<WfMobileShareLink>().SingleAsync(x => x.Id == aliceMsg.ShareLinkId);
            Assert.NotEqual(aliceMsg.ShareToken, stored.TokenHash);
            Assert.DoesNotContain(aliceMsg.AccessCode, stored.CodeHash, StringComparison.Ordinal);
            Assert.Equal(64, stored.TokenHash.Length);
            Assert.Equal(64, stored.CodeHash.Length);
        }

        // 未解锁信封严禁泄露金额、事由、业务键和附件，且响应头禁止缓存与泄露 Referer。
        var aliceAnon = CreateMobileClient(factory, aliceMsg.ShareToken);
        var lockedResp = await aliceAnon.GetAsync("/api/v1/workflow/mobile/envelope");
        Assert.Contains("no-store", lockedResp.Headers.CacheControl?.ToString() ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.True(lockedResp.Headers.TryGetValues("Referrer-Policy", out var refValues));
        Assert.Equal("no-referrer", Assert.Single(refValues));
        var lockedEnv = await lockedResp.ReadEnvelope();
        Assert.Equal(0, lockedEnv.GetProperty("code").GetInt32());
        var lockedData = lockedEnv.GetProperty("data");
        Assert.Equal("locked", lockedData.GetProperty("state").GetString());
        Assert.Equal("差旅报销", lockedData.GetProperty("definitionName").GetString());
        Assert.True(lockedData.GetProperty("pending").ValueKind == JsonValueKind.Null);
        Assert.DoesNotContain("8888", lockedData.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("EXP-2026-001", lockedData.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("上海出差", lockedData.GetRawText(), StringComparison.Ordinal);

        // 正确解锁后获得票据、可见字段摘要与签名预览链接，且不包含隐藏字段/附件。
        var unlocked = await (await aliceAnon.PostJson("/api/v1/workflow/mobile/unlock", new
        {
            accessCode = aliceMsg.AccessCode,
        })).ReadEnvelope();
        Assert.Equal(0, unlocked.GetProperty("code").GetInt32());
        var unlockTicket = unlocked.GetProperty("data").GetProperty("unlockTicket").GetString()!;
        var pending = unlocked.GetProperty("data").GetProperty("envelope").GetProperty("pending");
        Assert.Equal("EXP-2026-001", pending.GetProperty("businessKey").GetString());
        Assert.False(pending.GetProperty("requiresDesktopForm").GetBoolean());

        var fieldKeys = pending.GetProperty("summaryFields").EnumerateArray()
            .Select(f => f.GetProperty("key").GetString())
            .ToList();
        Assert.Contains("amount", fieldKeys);
        Assert.Contains("reason", fieldKeys);
        Assert.DoesNotContain("secretNote", fieldKeys);

        var attachments = pending.GetProperty("attachments").EnumerateArray().ToList();
        Assert.Single(attachments);
        Assert.Equal("receipt.png", attachments[0].GetProperty("originalName").GetString());
        Assert.Equal("image", attachments[0].GetProperty("previewKind").GetString());
        Assert.Contains("/api/v1/sys/file/", attachments[0].GetProperty("viewUrl").GetString());
        Assert.Contains("?sig=", attachments[0].GetProperty("viewUrl").GetString());

        // 未带解锁票据不能直接提交决断。
        var noTicketDecide = await (await aliceAnon.PostJson("/api/v1/workflow/mobile/decide", new
        {
            action = "approve",
            comment = "跳过解锁",
            requestId = "mob-no-ticket",
        })).ReadEnvelope();
        Assert.Equal(WorkflowErrorCode.MobileShareUnlockRequired, noTicketDecide.GetProperty("code").GetInt32());

        // Bob 此时打开开关并补发一条独立链接（验证两人各持各链、互不通用）。
        await SetMobilePrefAsync(bobClient, true);
        var bobSend = await (await starterClient.PostJson("/api/v1/workflow/mobile-share/send", new
        {
            instanceId,
            taskId,
            userId = bob.Id,
        })).ReadEnvelope();
        Assert.Equal(0, bobSend.GetProperty("code").GetInt32());
        Assert.Equal(1, bobSend.GetProperty("data").GetProperty("sentCount").GetInt32());
        // 手动发送接口严禁回显 token、url 或提取码。
        var bobSendRaw = bobSend.GetProperty("data").GetRawText();
        var bobMsg = delivery.Messages[1];
        Assert.NotEqual(aliceMsg.ShareToken, bobMsg.ShareToken);
        Assert.DoesNotContain(bobMsg.ShareToken, bobSendRaw, StringComparison.Ordinal);
        Assert.DoesNotContain(bobMsg.AccessCode, bobSendRaw, StringComparison.Ordinal);

        // 冷却期内再次向 Bob 发送会被 48063 拦截。
        var bobCooldown = await (await starterClient.PostJson("/api/v1/workflow/mobile-share/send", new
        {
            instanceId,
            taskId,
            userId = bob.Id,
        })).ReadEnvelope();
        Assert.Equal(WorkflowErrorCode.MobileShareSendTooSoon, bobCooldown.GetProperty("code").GetInt32());

        // Alice 带票据同意（同时验证 RequestId 幂等重放不产生重复事件）。
        aliceAnon.DefaultRequestHeaders.Add(WfMobilePublicController.UnlockTicketHeader, unlockTicket);
        var decide1 = await (await aliceAnon.PostJson("/api/v1/workflow/mobile/decide", new
        {
            action = "approve",
            comment = "同意报销",
            requestId = "mob-approve-1",
        })).ReadEnvelope();
        Assert.Equal(0, decide1.GetProperty("code").GetInt32());
        Assert.Equal("receipt", decide1.GetProperty("data").GetProperty("state").GetString());
        Assert.Equal("actedByMe", decide1.GetProperty("data").GetProperty("receipt").GetProperty("outcome").GetString());

        // 验证审计事件流与 SysOpLog 归属真实办理人，且不泄露原始 token。
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var events = await db.Queryable<WfHistory>()
                .Where(h => h.InstanceId == instanceId && h.EventType == WfHistoryEventType.MobileShareDecision)
                .ToListAsync();
            Assert.Single(events);
            Assert.Equal(alice.Id, events[0].ActorUserId);
            Assert.Equal(WfHistoryActorType.Human, events[0].ActorType);
            Assert.Contains("\"source\":\"shareLink\"", events[0].PayloadJson);

            var opLogs = await db.Queryable<SysOpLog>()
                .Where(x => x.Path == "/api/v1/workflow/mobile/decide")
                .ToListAsync();
            Assert.NotEmpty(opLogs);
            Assert.Equal(alice.Id, opLogs[^1].OperatorId);
            Assert.DoesNotContain(aliceMsg.ShareToken, opLogs[^1].Path ?? "", StringComparison.Ordinal);
            Assert.DoesNotContain(aliceMsg.ShareToken, opLogs[^1].ParamJson ?? "", StringComparison.Ordinal);
        }

        // Bob 的链接解锁后自动变为只读 handledByOther 回执，且写决断被拒绝。
        var bobAnon = CreateMobileClient(factory, bobMsg.ShareToken);
        var bobUnlock = await (await bobAnon.PostJson("/api/v1/workflow/mobile/unlock", new
        {
            accessCode = bobMsg.AccessCode,
        })).ReadEnvelope();
        Assert.Equal(0, bobUnlock.GetProperty("code").GetInt32());
        var bobEnv = bobUnlock.GetProperty("data").GetProperty("envelope");
        Assert.Equal("receipt", bobEnv.GetProperty("state").GetString());
        Assert.Equal("handledByOther", bobEnv.GetProperty("receipt").GetProperty("outcome").GetString());

        var bobTicket = bobUnlock.GetProperty("data").GetProperty("unlockTicket").GetString()!;
        bobAnon.DefaultRequestHeaders.Add(WfMobilePublicController.UnlockTicketHeader, bobTicket);
        var bobDecide = await (await bobAnon.PostJson("/api/v1/workflow/mobile/decide", new
        {
            action = "reject",
            comment = "晚了一步",
            requestId = "mob-bob-late",
        })).ReadEnvelope();
        Assert.Equal(WorkflowErrorCode.TaskConflict, bobDecide.GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task Five_wrong_codes_lock_link_and_admin_can_page_and_revoke()
    {
        var delivery = new CapturingDelivery();
        using var factory = CreateEnabledFactory(delivery, maxFailures: 5);

        var (starter, approver) = await SeedUsersAsync(factory, "mob-lock");
        var starterClient = await LoginClientAsync(factory, starter.Account);
        var approverClient = await LoginClientAsync(factory, approver.Account);
        var adminClient = await LoginClientAsync(factory, "superAdmin", "Test@123456");

        await SetMobilePrefAsync(approverClient, true);
        var (defId, _) = await PublishModelAsync(factory, "锁定测试", SingleApproverModel(approver.Id, requireExtraField: false));
        await StartInstanceAsync(starterClient, defId, "LOCK-1", new { amount = 100 });

        var msg = Assert.Single(delivery.Messages);
        var wrongCode = msg.AccessCode == "0000" ? "9999" : "0000";
        var anon = CreateMobileClient(factory, msg.ShareToken);

        for (var i = 1; i <= 4; i++)
        {
            var resp = await (await anon.PostJson("/api/v1/workflow/mobile/unlock", new { accessCode = wrongCode })).ReadEnvelope();
            Assert.Equal(WorkflowErrorCode.MobileShareCodeInvalid, resp.GetProperty("code").GetInt32());
            Assert.Equal(5 - i, resp.GetProperty("args").GetProperty("attemptsLeft").GetInt32());
        }

        var fifth = await (await anon.PostJson("/api/v1/workflow/mobile/unlock", new { accessCode = wrongCode })).ReadEnvelope();
        Assert.Equal(WorkflowErrorCode.MobileShareLocked, fifth.GetProperty("code").GetInt32());

        // 锁定后即便输入正确提取码也不再放行。
        var afterLock = await (await anon.PostJson("/api/v1/workflow/mobile/unlock", new { accessCode = msg.AccessCode })).ReadEnvelope();
        Assert.Equal(WorkflowErrorCode.MobileShareLocked, afterLock.GetProperty("code").GetInt32());

        // 管理端分页可见锁定记录。
        var page = await (await adminClient.GetAsync("/api/v1/workflow/mobile-share/page?Current=1&Size=20")).ReadEnvelope();
        Assert.Equal(0, page.GetProperty("code").GetInt32());
        var row = Assert.Single(page.GetProperty("data").GetProperty("items").EnumerateArray());
        Assert.Equal((int)WfMobileShareStatus.Locked, row.GetProperty("status").GetInt32());

        // 管理员作废新链接后立即可读不可用。
        var revoke = await (await adminClient.PostJson("/api/v1/workflow/mobile-share/revoke", new
        {
            id = msg.ShareLinkId,
        })).ReadEnvelope();
        Assert.Equal(0, revoke.GetProperty("code").GetInt32());
        var revokedEnv = await (await anon.GetAsync("/api/v1/workflow/mobile/envelope")).ReadEnvelope();
        Assert.Equal("revoked", revokedEnv.GetProperty("data").GetProperty("state").GetString());
    }

    [Fact]
    public async Task Required_editable_node_field_blocks_mobile_approve_and_hints_desktop()
    {
        var delivery = new CapturingDelivery();
        using var factory = CreateEnabledFactory(delivery);

        var (starter, approver) = await SeedUsersAsync(factory, "mob-form");
        var starterClient = await LoginClientAsync(factory, starter.Account);
        var approverClient = await LoginClientAsync(factory, approver.Account);
        await SetMobilePrefAsync(approverClient, true);

        var (defId, _) = await PublishModelAsync(factory, "节点补录流程", SingleApproverModel(approver.Id, requireExtraField: true));
        var (formInstanceId, _) = await StartInstanceAsync(starterClient, defId, "FORM-1", new { amount = 300, budgetCode = "TMP" });
        // 模拟历史/外部流程实例到达审批节点时，节点要求补录的必填可编辑字段仍为空。
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            await db.Updateable<WfInstance>()
                .SetColumns(i => new WfInstance { VariablesJson = "{\"amount\":300}" })
                .Where(i => i.Id == formInstanceId)
                .ExecuteCommandAsync();
        }

        var msg = Assert.Single(delivery.Messages);
        var anon = CreateMobileClient(factory, msg.ShareToken);
        var unlocked = await (await anon.PostJson("/api/v1/workflow/mobile/unlock", new { accessCode = msg.AccessCode })).ReadEnvelope();
        Assert.Equal(0, unlocked.GetProperty("code").GetInt32());
        Assert.True(unlocked.GetProperty("data").GetProperty("envelope").GetProperty("pending").GetProperty("requiresDesktopForm").GetBoolean());

        var ticket = unlocked.GetProperty("data").GetProperty("unlockTicket").GetString()!;
        anon.DefaultRequestHeaders.Add(WfMobilePublicController.UnlockTicketHeader, ticket);
        var decide = await (await anon.PostJson("/api/v1/workflow/mobile/decide", new
        {
            action = "approve",
            comment = "尝试移动端直接同意",
            requestId = "mob-form-block",
        })).ReadEnvelope();
        Assert.Equal(WorkflowErrorCode.MobileFormInputRequired, decide.GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task Email_delivery_hides_amounts_and_includes_code_and_link()
    {
        var sender = new CapturingEmailSender();
        var delivery = new EmailWfMobileShareDelivery(sender, NullLogger<EmailWfMobileShareDelivery>.Instance);

        await delivery.DeliverAsync(new WfMobileShareDeliveryContext
        {
            ShareLinkId = 1,
            InstanceId = 2,
            TaskId = 3,
            ActorId = 4,
            UserId = 5,
            AssigneeName = "王总",
            AssigneeEmail = "boss@example.test",
            DefinitionName = "差旅报销<script>",
            BusinessKey = "EXP-9",
            NodeName = "财务终审",
            StarterName = "张三",
            ShareToken = "token-abc",
            ShareUrl = "https://approval.example.test/m/approve#t=token-abc",
            AccessCode = "0427",
            ExpiresAtUtc = DateTime.UtcNow.AddHours(24),
            IsManualReminder = true,
        });

        var mail = Assert.Single(sender.Sent);
        Assert.Equal(["boss@example.test"], mail.To);
        Assert.Contains("0427", mail.Subject);
        Assert.Contains("0 4 2 7", mail.HtmlBody);
        Assert.Contains("https://approval.example.test/m/approve#t=token-abc", mail.HtmlBody);
        Assert.DoesNotContain("<script>", mail.HtmlBody);
        Assert.Contains("&lt;script&gt;", mail.HtmlBody);
    }

    [Fact]
    public async Task Missing_public_base_url_rejects_send_and_ignores_spoofed_host_header()
    {
        Assert.Throws<ArgumentException>(() => new MobileApprovalOptions
        {
            Enabled = true,
            PublicBaseUrl = null,
        }.Validate());
        Assert.Throws<ArgumentException>(() => new MobileApprovalOptions
        {
            Enabled = true,
            PublicBaseUrl = "   ",
        }.Validate());
        Assert.Throws<ArgumentException>(() => new MobileApprovalOptions
        {
            Enabled = true,
            PublicBaseUrl = "https://approval.example.test/?a=1",
        }.Validate());

        var missingDelivery = new CapturingDelivery();
        using (var missingFactory = CreateEnabledFactory(missingDelivery, publicBaseUrl: null))
        {
            var (starter, approver) = await SeedUsersAsync(missingFactory, "mob-nourl");
            var starterClient = await LoginClientAsync(missingFactory, starter.Account);
            var approverClient = await LoginClientAsync(missingFactory, approver.Account);
            await SetMobilePrefAsync(approverClient, true);

            var (defId, _) = await PublishModelAsync(missingFactory, "无基址流程", SingleApproverModel(approver.Id, requireExtraField: false));
            var (instanceId, taskId) = await StartInstanceAsync(starterClient, defId, "NOURL-1", new { amount = 100 });

            using var spoofedReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/workflow/mobile-share/send")
            {
                Content = JsonContent.Create(new { instanceId, taskId }),
            };
            spoofedReq.Headers.Host = "evil.attacker.test";
            var sendEnv = await (await starterClient.SendAsync(spoofedReq)).ReadEnvelope();
            Assert.Equal(WorkflowErrorCode.MobileApprovalDisabled, sendEnv.GetProperty("code").GetInt32());
            Assert.Equal("publicBaseUrlMissing", sendEnv.GetProperty("args").GetProperty("reason").GetString());
            Assert.Empty(missingDelivery.Messages);

            using var scope = missingFactory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var count = await db.Queryable<WfMobileShareLink>().CountAsync();
            Assert.Equal(0, count);
        }

        var okDelivery = new CapturingDelivery();
        using (var okFactory = CreateEnabledFactory(okDelivery, cooldownMinutes: 0, publicBaseUrl: BaseUrl))
        {
            var (starter, approver) = await SeedUsersAsync(okFactory, "mob-host");
            var starterClient = await LoginClientAsync(okFactory, starter.Account);
            var approverClient = await LoginClientAsync(okFactory, approver.Account);
            await SetMobilePrefAsync(approverClient, true);

            var (defId, _) = await PublishModelAsync(okFactory, "防伪Host流程", SingleApproverModel(approver.Id, requireExtraField: false));
            var (instanceId, taskId) = await StartInstanceAsync(starterClient, defId, "HOST-1", new { amount = 100 });
            okDelivery.Messages.Clear();

            using var spoofedReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/workflow/mobile-share/send")
            {
                Content = JsonContent.Create(new { instanceId, taskId }),
            };
            spoofedReq.Headers.Host = "evil.attacker.test";
            var sendEnv = await (await starterClient.SendAsync(spoofedReq)).ReadEnvelope();
            Assert.Equal(0, sendEnv.GetProperty("code").GetInt32());

            var msg = Assert.Single(okDelivery.Messages);
            Assert.StartsWith($"{BaseUrl}/m/approve#t=", msg.ShareUrl);
            Assert.DoesNotContain("evil.attacker.test", msg.ShareUrl, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static WorkflowAppFactory CreateEnabledFactory(
        CapturingDelivery delivery,
        int maxFailures = 5,
        int cooldownMinutes = 5,
        string? publicBaseUrl = BaseUrl) => new()
    {
        Overrides = services =>
        {
            services.RemoveAll<WorkflowOptions>();
            services.AddSingleton(new WorkflowOptions
            {
                MobileApproval = new MobileApprovalOptions
                {
                    Enabled = true,
                    PublicBaseUrl = publicBaseUrl,
                    RoutePath = "/m/approve",
                    ExpireHours = 24,
                    MaxVerifyFailures = maxFailures,
                    UnlockSessionMinutes = 15,
                    SendCooldownMinutes = cooldownMinutes,
                    AutoIssueOnTaskAssigned = true,
                },
            });
            services.RemoveAll<IWfMobileShareDelivery>();
            services.AddSingleton<IWfMobileShareDelivery>(delivery);
        },
    };

    private static HttpClient CreateMobileClient(WorkflowAppFactory factory, string shareToken)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(WfMobilePublicController.ShareTokenHeader, shareToken);
        return client;
    }

    private static async Task SetMobilePrefAsync(HttpClient client, bool enabled)
    {
        var response = await client.PutAsJsonAsync("/api/v1/workflow/mobile-share/preference", new { enabled });
        var env = await response.ReadEnvelope();
        Assert.Equal(0, env.GetProperty("code").GetInt32());
        Assert.Equal(enabled, env.GetProperty("data").GetProperty("userEnabled").GetBoolean());
    }

    private static async Task<(long Id, string Account)> SeedUserAsync(WorkflowAppFactory factory, string prefix)
    {
        using var scope = factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<IUserService>();
        var suffix = Guid.NewGuid().ToString("N")[..6];
        var account = $"{prefix}-{suffix}";
        var added = await users.AddAsync(new AddUserInput
        {
            Account = account,
            Password = Password,
            Name = $"用户{suffix}",
            Email = $"{account}@example.test",
            Enabled = true,
            OrgId = 1,
        });
        return (added.Id, account);
    }

    private static async Task<((long Id, string Account) Starter, (long Id, string Account) Approver)> SeedUsersAsync(
        WorkflowAppFactory factory, string prefix)
    {
        var starter = await SeedUserAsync(factory, $"{prefix}-s");
        var approver = await SeedUserAsync(factory, $"{prefix}-a");
        return (starter, approver);
    }

    private static async Task<long> InsertFileAsync(
        WorkflowAppFactory factory, long ownerId, string originalName, string ext, long sizeBytes)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        var id = scope.ServiceProvider.GetRequiredService<IIdGenerator>().NextId();
        await db.Insertable(new SysFile
        {
            Id = id,
            OriginalName = originalName,
            StoragePath = $"mobile-test/{id}{ext}",
            Extension = ext,
            SizeBytes = sizeBytes,
            CreateUserId = ownerId,
        }).ExecuteCommandAsync();
        return id;
    }

    private static async Task<HttpClient> LoginClientAsync(
        WorkflowAppFactory factory, string account, string password = Password)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", await client.LoginToken(account, password));
        return client;
    }

    private static async Task<(long DefId, int Version)> PublishModelAsync(
        WorkflowAppFactory factory, string name, object model)
    {
        var admin = await LoginClientAsync(factory, "superAdmin", "Test@123456");
        var add = await (await admin.PostJson("/api/v1/workflow/definition/add", new
        {
            name,
            groupName = "移动端",
            model,
        })).ReadEnvelope();
        Assert.Equal(0, add.GetProperty("code").GetInt32());
        var defId = add.GetProperty("data").GetInt64();
        var pub = await (await admin.PostJson("/api/v1/workflow/definition/publish", new { id = defId })).ReadEnvelope();
        Assert.Equal(0, pub.GetProperty("code").GetInt32());
        return (defId, pub.GetProperty("data").GetInt32());
    }

    private static async Task<(long InstanceId, long TaskId)> StartInstanceAsync(
        HttpClient client, long definitionId, string businessKey, object variables)
    {
        var env = await (await client.PostJson("/api/v1/workflow/instance/start", new
        {
            definitionId,
            businessKey,
            variablesJson = JsonSerializer.Serialize(variables),
        })).ReadEnvelope();
        Assert.Equal(0, env.GetProperty("code").GetInt32());
        var data = env.GetProperty("data");
        return (data.GetProperty("instanceId").GetInt64(), data.GetProperty("createdTaskId").GetInt64());
    }

    private static object TwoApproverModel(long userA, long userB, bool allowMobile, bool withAttachment = false)
    {
        var fields = new List<object>
        {
            new { key = "amount", label = "报销金额", type = "money", required = true },
            new { key = "reason", label = "事由", type = "text", required = true },
            new { key = "secretNote", label = "内部备注", type = "text", required = false },
        };
        var perms = new List<object>
        {
            new { field = "amount", access = "readonly" },
            new { field = "reason", access = "readonly" },
            new { field = "secretNote", access = "hidden" },
        };
        if (withAttachment)
        {
            fields.Add(new { key = "receipt", label = "发票", type = "attachment", required = false });
            fields.Add(new { key = "hiddenDoc", label = "保密附件", type = "attachment", required = false });
            perms.Add(new { field = "receipt", access = "readonly" });
            perms.Add(new { field = "hiddenDoc", access = "hidden" });
        }

        return new
        {
            version = 1,
            formSchema = new { version = 1, fields },
            root = new
            {
                id = "start",
                type = "start",
                name = "发起",
                props = new { initiatorScope = Array.Empty<object>() },
                next = new
                {
                    id = "boss",
                    type = "approval",
                    name = "总经理审批",
                    props = new
                    {
                        assignee = new
                        {
                            provider = "user",
                            @params = new Dictionary<string, object> { ["userIds"] = new[] { userA, userB } },
                        },
                        mode = "any",
                        returnPolicy = "prev",
                        allowMobileApproval = allowMobile,
                        formPerms = perms,
                    },
                    next = new
                    {
                        id = "after",
                        type = "approval",
                        name = "归档复核",
                        props = new
                        {
                            assignee = new
                            {
                                provider = "user",
                                @params = new Dictionary<string, object> { ["userIds"] = new[] { userA } },
                            },
                            mode = "any",
                            allowMobileApproval = false,
                            deduplicateAdjacentApprovers = false,
                        },
                        next = (object?)null,
                    },
                },
            },
        };
    }

    private static object SingleApproverModel(long userId, bool requireExtraField)
    {
        var fields = new List<object>
        {
            new { key = "amount", label = "金额", type = "money", required = true },
        };
        var perms = new List<object>
        {
            new { field = "amount", access = "readonly" },
        };
        if (requireExtraField)
        {
            fields.Add(new { key = "budgetCode", label = "预算科目", type = "text", required = true });
            perms.Add(new { field = "budgetCode", access = "editable" });
        }

        return new
        {
            version = 1,
            formSchema = new { version = 1, fields },
            root = new
            {
                id = "start",
                type = "start",
                name = "发起",
                props = new { initiatorScope = Array.Empty<object>() },
                next = new
                {
                    id = "approve",
                    type = "approval",
                    name = "审批",
                    props = new
                    {
                        assignee = new
                        {
                            provider = "user",
                            @params = new Dictionary<string, object> { ["userIds"] = new[] { userId } },
                        },
                        mode = "any",
                        returnPolicy = "prev",
                        formPerms = perms,
                    },
                    next = (object?)null,
                },
            },
        };
    }

    private sealed class CapturingDelivery : IWfMobileShareDelivery
    {
        public List<WfMobileShareDeliveryContext> Messages { get; } = [];

        public Task DeliverAsync(WfMobileShareDeliveryContext context, CancellationToken cancellationToken = default)
        {
            Messages.Add(context);
            return Task.CompletedTask;
        }
    }

    private sealed class CapturingEmailSender : IEmailSender
    {
        public List<EmailMessage> Sent { get; } = [];

        public Task SendAsync(string to, string subject, string htmlBody, CancellationToken cancellationToken = default) =>
            SendAsync(new EmailMessage { To = [to], Subject = subject, HtmlBody = htmlBody }, cancellationToken);

        public Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
        {
            Sent.Add(message);
            return Task.CompletedTask;
        }
    }
}
