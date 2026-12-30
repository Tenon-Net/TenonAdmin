using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.IdentityModel.Tokens;
using SqlSugar;
using TenonAdmin.Core;
using TenonAdmin.Services;
using TenonAdmin.SqlSugar;

namespace TenonAdmin.Workflow;

/// <summary>
/// <see cref="IWfMobileApprovalService"/> 默认实现。
/// 关键不变量：对外凭证采用 24 字节 CSPRNG 随机串（库中仅存 SHA-256 哈希），4 位提取码加盐哈希落库；
/// 任何未解锁请求与过期/撤销/锁定请求均不返回金额、表单字段或附件；写操作一律委托 <see cref="IWfTaskService"/> 并补记来源审计。
/// </summary>
public class WfMobileApprovalService(
    WorkflowOptions options,
    IWfTaskService taskService,
    IWfMobileShareDelivery delivery,
    IWfMobileSummaryProvider summaryProvider,
    IRepository<WfMobileShareLink> shareLinks,
    IRepository<WfMobileUserPref> userPrefs,
    IRepository<WfInstance> instances,
    IRepository<WfDefinition> definitions,
    IRepository<WfDefinitionVersion> versions,
    IRepository<WfTask> tasks,
    IRepository<WfTaskActor> actors,
    IRepository<WfHisTask> hisTasks,
    IRepository<WfHistory> histories,
    TimeProvider timeProvider,
    ICurrentUser? currentUser = null,
    IPermissionProvider? permissions = null) : IWfMobileApprovalService
{
    private const int TokenRandomBytes = 24;
    private const int UnlockTicketBytes = 24;
    private const int SaltBytes = 12;
    private const int MaxUnlockCasRetries = 3;

    private MobileApprovalOptions MobileOptions => options.MobileApproval;

    /// <inheritdoc />
    public virtual async Task<WfMobileUserPrefOutput> GetPreferenceAsync(
        long userId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var pref = await userPrefs.AsQueryable()
            .Where(p => p.UserId == userId)
            .FirstAsync(cancellationToken);
        return new WfMobileUserPrefOutput
        {
            HostEnabled = MobileOptions.Enabled,
            UserEnabled = pref?.Enabled == true,
        };
    }

    /// <inheritdoc />
    public virtual async Task<WfMobileUserPrefOutput> SetPreferenceAsync(
        long userId,
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (userId <= 0)
            throw new AdminException(ErrorCode.TokenInvalid);

        var existing = await userPrefs.AsQueryable()
            .ClearFilter<ISoftDelete>()
            .Where(p => p.UserId == userId)
            .FirstAsync(cancellationToken);
        if (existing is not null)
        {
            existing.Enabled = enabled;
            existing.IsDelete = false;
            await userPrefs.Db.Updateable(existing)
                .UpdateColumns(p => new { p.Enabled, p.IsDelete, p.UpdateTime, p.UpdateUserId })
                .ExecuteCommandAsync(cancellationToken);
        }
        else
        {
            await userPrefs.InsertAsync(new WfMobileUserPref
            {
                UserId = userId,
                Enabled = enabled,
            });
        }

        return new WfMobileUserPrefOutput
        {
            HostEnabled = MobileOptions.Enabled,
            UserEnabled = enabled,
        };
    }

    /// <inheritdoc />
    public virtual async Task<WfMobileEligibilityOutput> EvaluateEligibilityAsync(
        long taskId,
        long userId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var hostEnabled = MobileOptions.Enabled;
        if (taskId <= 0 || userId <= 0)
        {
            return new WfMobileEligibilityOutput { HostEnabled = hostEnabled };
        }

        var loaded = await LoadTaskBundleAsync(taskId, cancellationToken);
        if (loaded is null || loaded.Instance.Status != WfInstanceStatus.Running)
        {
            return new WfMobileEligibilityOutput { HostEnabled = hostEnabled };
        }

        var nodeAllowed = IsNodeMobileAllowed(loaded.Node);
        var isPending = await actors.AsQueryable()
            .Where(a => a.TaskId == taskId
                        && a.UserId == userId
                        && a.ActorType == WfActorType.Approver
                        && a.Status == WfActorStatus.Pending)
            .AnyAsync(cancellationToken);
        var userEnabled = await IsUserEnabledForMobileAsync(userId, cancellationToken);

        return new WfMobileEligibilityOutput
        {
            HostEnabled = hostEnabled,
            NodeAllowed = nodeAllowed,
            UserEnabled = userEnabled,
            IsPendingActor = isPending,
            Eligible = hostEnabled && nodeAllowed && userEnabled && isPending,
        };
    }

    /// <inheritdoc />
    public virtual async Task<WfMobileShareIssuedSecret> IssueAsync(
        long taskId,
        long userId,
        long? issuedByUserId = null,
        string? baseUrlOverride = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!MobileOptions.Enabled)
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.MobileApprovalDisabled);

        var trustedBaseUrl = RequireTrustedPublicBaseUrl();

        var loaded = await LoadTaskBundleAsync(taskId, cancellationToken)
            ?? throw WorkflowErrorCode.Exception(WorkflowErrorCode.TaskNotFound);
        if (loaded.Instance.Status != WfInstanceStatus.Running)
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.InstanceStatusConflict);

        if (!IsNodeMobileAllowed(loaded.Node))
        {
            throw WorkflowErrorCode.Exception(
                WorkflowErrorCode.MobileApprovalNotAllowed,
                new Dictionary<string, object?> { ["reason"] = "nodeDisabled" });
        }

        var actor = await actors.AsQueryable()
            .Where(a => a.TaskId == taskId
                        && a.UserId == userId
                        && a.ActorType == WfActorType.Approver
                        && a.Status == WfActorStatus.Pending)
            .FirstAsync(cancellationToken)
            ?? throw WorkflowErrorCode.Exception(
                WorkflowErrorCode.TaskConflict,
                new Dictionary<string, object?> { ["taskId"] = taskId });

        if (!await IsUserEnabledForMobileAsync(userId, cancellationToken))
        {
            throw WorkflowErrorCode.Exception(
                WorkflowErrorCode.MobileApprovalNotAllowed,
                new Dictionary<string, object?> { ["reason"] = "userDisabled" });
        }

        var assignee = await instances.Db.Queryable<SysUser>()
            .Where(u => u.Id == userId && u.Enabled == true)
            .FirstAsync(cancellationToken)
            ?? throw WorkflowErrorCode.Exception(
                WorkflowErrorCode.MobileShareInvalidOrExpired,
                new Dictionary<string, object?> { ["reason"] = "userUnavailable" });

        var starter = await instances.Db.Queryable<SysUser>()
            .Where(u => u.Id == loaded.Instance.StarterUserId)
            .Select(u => new { u.Id, u.Name })
            .FirstAsync(cancellationToken);

        var rawToken = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(TokenRandomBytes));
        var accessCode = RandomNumberGenerator.GetInt32(0, 10_000).ToString("D4");
        var codeSalt = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(SaltBytes));
        var tokenHash = ComputeSha256Hex(rawToken);
        var codeHash = ComputeSaltedCodeHash(codeSalt, accessCode);
        var nowUtc = timeProvider.GetUtcNow().UtcDateTime;
        var expiresAtUtc = nowUtc.AddHours(MobileOptions.ExpireHours);
        var shareUrl = BuildShareUrl(rawToken, trustedBaseUrl);

        var link = new WfMobileShareLink
        {
            Scope = WfMobileShareScope.SingleTask,
            TokenHash = tokenHash,
            CodeSalt = codeSalt,
            CodeHash = codeHash,
            InstanceId = loaded.Instance.Id,
            TaskId = loaded.Task.Id,
            ActorId = actor.Id,
            UserId = userId,
            NodeId = loaded.Task.NodeId,
            Status = WfMobileShareStatus.Active,
            FailedVerifyCount = 0,
            ExpiresAtUtc = expiresAtUtc,
            IssuedByUserId = issuedByUserId,
        };

        await shareLinks.Db.ExecuteInTransactionAsync(async () =>
        {
            await shareLinks.Db.Updateable<WfMobileShareLink>()
                .SetColumns(x => new WfMobileShareLink { Status = WfMobileShareStatus.Superseded })
                .Where(x => x.TaskId == loaded.Task.Id
                            && x.UserId == userId
                            && x.Status == WfMobileShareStatus.Active)
                .ExecuteCommandAsync(cancellationToken);
            await shareLinks.Db.Insertable(link).ExecuteCommandAsync(cancellationToken);
        });

        var context = new WfMobileShareDeliveryContext
        {
            ShareLinkId = link.Id,
            InstanceId = loaded.Instance.Id,
            TaskId = loaded.Task.Id,
            ActorId = actor.Id,
            UserId = userId,
            AssigneeName = assignee.Name,
            AssigneeEmail = assignee.Email,
            AssigneePhone = assignee.Phone,
            DefinitionId = loaded.Version.DefinitionId,
            DefinitionName = loaded.Definition?.Name ?? "",
            BusinessKey = loaded.Instance.BusinessKey,
            NodeId = loaded.Task.NodeId,
            NodeName = loaded.Node.Name,
            StarterUserId = loaded.Instance.StarterUserId,
            StarterName = starter?.Name,
            ShareToken = rawToken,
            ShareUrl = shareUrl,
            AccessCode = accessCode,
            ExpiresAtUtc = expiresAtUtc,
            IsManualReminder = issuedByUserId.HasValue,
        };

        return new WfMobileShareIssuedSecret
        {
            ShareLinkId = link.Id,
            DeliveryContext = context,
        };
    }

    /// <inheritdoc />
    public virtual async Task<WfMobileShareSendOutput> SendAsync(
        WfMobileShareSendInput input,
        long callerUserId,
        string? requestBaseUrl = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!MobileOptions.Enabled)
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.MobileApprovalDisabled);

        _ = RequireTrustedPublicBaseUrl();

        var instance = await instances.AsQueryable()
            .ClearFilter<IOrgScoped>()
            .Where(i => i.Id == input.InstanceId)
            .FirstAsync(cancellationToken)
            ?? throw WorkflowErrorCode.Exception(WorkflowErrorCode.InstanceNotFound);
        if (instance.Status != WfInstanceStatus.Running)
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.InstanceStatusConflict);

        var activeTasks = await tasks.AsQueryable()
            .Where(t => t.InstanceId == instance.Id)
            .WhereIF(input.TaskId is > 0, t => t.Id == input.TaskId!.Value)
            .OrderBy(t => t.Id, OrderByType.Asc)
            .ToListAsync(cancellationToken);
        if (activeTasks.Count == 0)
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.TaskNotFound);

        var taskIds = activeTasks.Select(t => t.Id).ToList();
        var pendingActors = await actors.AsQueryable()
            .Where(a => taskIds.Contains(a.TaskId)
                        && a.ActorType == WfActorType.Approver
                        && a.Status == WfActorStatus.Pending)
            .OrderBy(a => a.Id, OrderByType.Asc)
            .ToListAsync(cancellationToken);

        var isStarter = instance.StarterUserId == callerUserId;
        var isPrivileged = await HasSendOrMonitorPermissionAsync(callerUserId, cancellationToken);
        var callerPending = pendingActors.Where(a => a.UserId == callerUserId).ToList();
        if (!isStarter && !isPrivileged && callerPending.Count == 0)
        {
            throw WorkflowErrorCode.Exception(
                WorkflowErrorCode.InstanceAccessDenied,
                new Dictionary<string, object?> { ["reason"] = "notParticipant" });
        }

        var candidateActors = (isStarter || isPrivileged) ? pendingActors : callerPending;
        if (input.UserId is > 0)
            candidateActors = candidateActors.Where(a => a.UserId == input.UserId.Value).ToList();
        if (candidateActors.Count == 0)
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.TaskConflict);

        var taskMap = activeTasks.ToDictionary(t => t.Id);
        var version = await versions.AsQueryable()
            .Where(v => v.Id == instance.DefinitionVersionId)
            .FirstAsync(cancellationToken)
            ?? throw WorkflowErrorCode.Exception(WorkflowErrorCode.DefinitionVersionNotFound);
        var model = WfModelJson.Deserialize(version.ModelJson)
            ?? throw WorkflowErrorCode.Exception(WorkflowErrorCode.ModelInvalid);
        var modelIndex = WfModelIndex.Build(model);

        var allowedActors = new List<WfTaskActor>();
        var anyNodeAllowed = false;
        var anyUserEnabled = false;
        foreach (var actor in candidateActors)
        {
            if (!taskMap.TryGetValue(actor.TaskId, out var task))
                continue;
            var node = modelIndex.Find(task.NodeId);
            if (!IsNodeMobileAllowed(node))
                continue;
            anyNodeAllowed = true;
            if (!await IsUserEnabledForMobileAsync(actor.UserId, cancellationToken))
                continue;
            anyUserEnabled = true;
            allowedActors.Add(actor);
        }

        if (allowedActors.Count == 0)
        {
            throw WorkflowErrorCode.Exception(
                WorkflowErrorCode.MobileApprovalNotAllowed,
                new Dictionary<string, object?>
                {
                    ["reason"] = !anyNodeAllowed ? "nodeDisabled" : !anyUserEnabled ? "userDisabled" : "notParticipant",
                });
        }

        // 冷却校验放在签发之前：防止多人任务里一半已发、一半撞冷却。
        var cooldown = MobileOptions.SendCooldownMinutes;
        var nowUtc = timeProvider.GetUtcNow().UtcDateTime;
        if (cooldown > 0)
        {
            var cooldownSpan = TimeSpan.FromMinutes(cooldown);
            foreach (var actor in allowedActors)
            {
                var latest = await shareLinks.AsQueryable()
                    .Where(x => x.TaskId == actor.TaskId && x.UserId == actor.UserId)
                    .OrderBy(x => x.Id, OrderByType.Desc)
                    .FirstAsync(cancellationToken);
                if (latest is null) continue;
                var latestUtc = latest.CreateTime.Kind == DateTimeKind.Utc
                    ? latest.CreateTime
                    : latest.CreateTime.ToUniversalTime();
                var elapsed = nowUtc - latestUtc;
                if (elapsed < cooldownSpan)
                {
                    var retryAfterSeconds = Math.Max(1, (int)Math.Ceiling((cooldownSpan - elapsed).TotalSeconds));
                    throw WorkflowErrorCode.Exception(
                        WorkflowErrorCode.MobileShareSendTooSoon,
                        new Dictionary<string, object?> { ["retryAfterSeconds"] = retryAfterSeconds });
                }
            }
        }

        var recipients = new List<string>();
        DateTime expiresAtUtc = nowUtc.AddHours(MobileOptions.ExpireHours);
        foreach (var actor in allowedActors)
        {
            var issued = await IssueAsync(
                actor.TaskId,
                actor.UserId,
                issuedByUserId: callerUserId,
                baseUrlOverride: null,
                cancellationToken);
            await delivery.DeliverAsync(issued.DeliveryContext, cancellationToken);
            expiresAtUtc = issued.DeliveryContext.ExpiresAtUtc;
            recipients.Add(MaskRecipient(issued.DeliveryContext.AssigneeEmail, issued.DeliveryContext.AssigneeName));
        }

        return new WfMobileShareSendOutput
        {
            SentCount = recipients.Count,
            MaskedRecipients = recipients,
            ExpiresAtUtc = expiresAtUtc,
        };
    }

    /// <inheritdoc />
    public virtual async Task<WfMobileEnvelopeOutput> GetEnvelopeAsync(
        string? rawToken,
        string? rawUnlockTicket,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!MobileOptions.Enabled)
            return new WfMobileEnvelopeOutput { State = "disabled" };

        var (link, failState) = await LookupLinkForReadAsync(rawToken, cancellationToken);
        if (link is null)
            return new WfMobileEnvelopeOutput { State = failState! };

        var assignee = await instances.Db.Queryable<SysUser>()
            .Where(u => u.Id == link.UserId && u.Enabled == true)
            .Select(u => new { u.Id, u.Name })
            .FirstAsync(cancellationToken);
        if (assignee is null)
            return new WfMobileEnvelopeOutput { State = "revoked" };

        var instance = await instances.AsQueryable()
            .ClearFilter<IOrgScoped>()
            .Where(i => i.Id == link.InstanceId)
            .FirstAsync(cancellationToken);
        if (instance is null)
            return new WfMobileEnvelopeOutput { State = "invalid" };

        var version = await versions.AsQueryable()
            .Where(v => v.Id == instance.DefinitionVersionId)
            .FirstAsync(cancellationToken);
        var def = version is null
            ? null
            : await definitions.AsQueryable()
                .ClearFilter<IOrgScoped, ISoftDelete>()
                .Where(d => d.Id == version.DefinitionId)
                .FirstAsync(cancellationToken);
        var model = version is null ? null : WfModelJson.Deserialize(version.ModelJson);
        var node = model is null ? null : WfModelIndex.Build(model).Find(link.NodeId);
        var defName = def?.Name ?? "";
        var nodeName = node?.Name ?? link.NodeId;
        var maskedName = MaskDisplayName(assignee.Name);
        var attemptsLeft = Math.Max(0, MobileOptions.MaxVerifyFailures - link.FailedVerifyCount);

        if (!IsUnlockTicketValid(link, rawUnlockTicket, timeProvider.GetUtcNow().UtcDateTime))
        {
            return new WfMobileEnvelopeOutput
            {
                State = "locked",
                DefinitionName = defName,
                NodeName = nodeName,
                MaskedAssigneeName = maskedName,
                ExpiresAtUtc = link.ExpiresAtUtc,
                AttemptsLeft = attemptsLeft,
            };
        }

        return await BuildUnlockedEnvelopeAsync(
            link, instance, version, defName, model, node, nodeName, maskedName, cancellationToken);
    }

    /// <inheritdoc />
    public virtual async Task<WfMobileUnlockOutput> UnlockAsync(
        string? rawToken,
        string? accessCode,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!MobileOptions.Enabled)
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.MobileApprovalDisabled);

        var token = NormalizeToken(rawToken);
        if (token is null)
            throw InvalidLink("invalid");

        var tokenHash = ComputeSha256Hex(token);
        var normalizedCode = accessCode?.Trim() ?? "";
        var codeShapeValid = normalizedCode.Length == 4 && normalizedCode.All(c => c is >= '0' and <= '9');

        for (var attempt = 0; attempt < MaxUnlockCasRetries; attempt++)
        {
            var link = await shareLinks.AsQueryable()
                .Where(x => x.TokenHash == tokenHash)
                .FirstAsync(cancellationToken)
                ?? throw InvalidLink("invalid");

            var nowUtc = timeProvider.GetUtcNow().UtcDateTime;
            EnsureLinkActiveAndUnexpired(link, nowUtc);

            var assigneeEnabled = await instances.Db.Queryable<SysUser>()
                .Where(u => u.Id == link.UserId && u.Enabled == true)
                .AnyAsync(cancellationToken);
            if (!assigneeEnabled)
                throw InvalidLink("userUnavailable");

            var matched = codeShapeValid && VerifySaltedCode(link.CodeSalt, link.CodeHash, normalizedCode);
            if (!matched)
            {
                var currentCount = link.FailedVerifyCount;
                var nextCount = currentCount + 1;
                var locked = nextCount >= MobileOptions.MaxVerifyFailures;
                var nextStatus = locked ? WfMobileShareStatus.Locked : WfMobileShareStatus.Active;
                var affected = await shareLinks.Db.Updateable<WfMobileShareLink>()
                    .SetColumns(x => new WfMobileShareLink
                    {
                        FailedVerifyCount = nextCount,
                        Status = nextStatus,
                    })
                    .Where(x => x.Id == link.Id
                                && x.Status == WfMobileShareStatus.Active
                                && x.FailedVerifyCount == currentCount)
                    .ExecuteCommandAsync(cancellationToken);
                if (affected != 1)
                    continue;

                if (locked)
                    throw WorkflowErrorCode.Exception(WorkflowErrorCode.MobileShareLocked);

                throw WorkflowErrorCode.Exception(
                    WorkflowErrorCode.MobileShareCodeInvalid,
                    new Dictionary<string, object?>
                    {
                        ["attemptsLeft"] = Math.Max(0, MobileOptions.MaxVerifyFailures - nextCount),
                    });
            }

            var unlockTicket = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(UnlockTicketBytes));
            var unlockTicketHash = ComputeSha256Hex(unlockTicket);
            var candidateExpiry = nowUtc.AddMinutes(MobileOptions.UnlockSessionMinutes);
            var unlockExpiresAtUtc = candidateExpiry < link.ExpiresAtUtc ? candidateExpiry : link.ExpiresAtUtc;
            var unlockedAtUtc = link.UnlockedAtUtc ?? nowUtc;

            var updated = await shareLinks.Db.Updateable<WfMobileShareLink>()
                .SetColumns(x => new WfMobileShareLink
                {
                    FailedVerifyCount = 0,
                    UnlockedAtUtc = unlockedAtUtc,
                    UnlockTicketHash = unlockTicketHash,
                    UnlockExpiresAtUtc = unlockExpiresAtUtc,
                })
                .Where(x => x.Id == link.Id && x.Status == WfMobileShareStatus.Active)
                .ExecuteCommandAsync(cancellationToken);
            if (updated != 1)
                throw InvalidLink("revoked");

            var envelope = await GetEnvelopeAsync(token, unlockTicket, cancellationToken);
            return new WfMobileUnlockOutput
            {
                UnlockTicket = unlockTicket,
                UnlockExpiresAtUtc = unlockExpiresAtUtc,
                Envelope = envelope,
            };
        }

        throw WorkflowErrorCode.Exception(WorkflowErrorCode.TaskConflict);
    }

    /// <inheritdoc />
    public virtual async Task<WfMobileEnvelopeOutput> DecideAsync(
        string? rawToken,
        string? rawUnlockTicket,
        WfMobileDecideInput input,
        Action<long, long>? onAuthenticatedActor = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(input);

        if (!MobileOptions.Enabled)
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.MobileApprovalDisabled);

        var token = NormalizeToken(rawToken) ?? throw InvalidLink("invalid");
        var tokenHash = ComputeSha256Hex(token);
        var link = await shareLinks.AsQueryable()
            .Where(x => x.TokenHash == tokenHash)
            .FirstAsync(cancellationToken)
            ?? throw InvalidLink("invalid");

        var nowUtc = timeProvider.GetUtcNow().UtcDateTime;
        EnsureLinkActiveAndUnexpired(link, nowUtc);

        var assigneeEnabled = await instances.Db.Queryable<SysUser>()
            .Where(u => u.Id == link.UserId && u.Enabled == true)
            .AnyAsync(cancellationToken);
        if (!assigneeEnabled)
            throw InvalidLink("userUnavailable");

        if (!IsUnlockTicketValid(link, rawUnlockTicket, nowUtc))
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.MobileShareUnlockRequired);

        // 鉴权通过后立即回传主体身份（不含 sid），确保审计日志记录真实审批人而非匿名。
        onAuthenticatedActor?.Invoke(link.UserId, link.Id);

        var normalizedAction = input.Action?.Trim().ToLowerInvariant() ?? "";
        var taskAction = normalizedAction switch
        {
            "approve" => WfTaskAction.Approve,
            "reject" => WfTaskAction.Reject,
            "return" => WfTaskAction.Return,
            _ => throw WorkflowErrorCode.Exception(
                WorkflowErrorCode.TaskConflict,
                new Dictionary<string, object?> { ["action"] = normalizedAction }),
        };

        var normalizedRequestId = WfWriteCmd.NormalizeRequestId(input.RequestId);

        var instance = await instances.AsQueryable()
            .ClearFilter<IOrgScoped>()
            .Where(i => i.Id == link.InstanceId)
            .FirstAsync(cancellationToken)
            ?? throw WorkflowErrorCode.Exception(WorkflowErrorCode.InstanceNotFound);
        var version = await versions.AsQueryable()
            .Where(v => v.Id == instance.DefinitionVersionId)
            .FirstAsync(cancellationToken)
            ?? throw WorkflowErrorCode.Exception(WorkflowErrorCode.DefinitionVersionNotFound);
        var model = WfModelJson.Deserialize(version.ModelJson)
            ?? throw WorkflowErrorCode.Exception(WorkflowErrorCode.ModelInvalid);
        var node = WfModelIndex.Build(model).Find(link.NodeId)
            ?? throw WorkflowErrorCode.Exception(WorkflowErrorCode.ModelInvalid);

        if (!IsNodeMobileAllowed(node))
        {
            throw WorkflowErrorCode.Exception(
                WorkflowErrorCode.MobileApprovalNotAllowed,
                new Dictionary<string, object?> { ["reason"] = "nodeDisabled" });
        }

        if (taskAction == WfTaskAction.Approve && RequiresDesktopForm(model, node, instance.VariablesJson))
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.MobileFormInputRequired);

        // 提前读取任务锚点，便于完成后写入带 TokenId/NodeVisitId 的来源审计事件。
        var taskSnapshot = await tasks.AsQueryable()
            .Where(t => t.Id == link.TaskId)
            .Select(t => new { t.Id, t.TokenId, t.NodeVisitId })
            .FirstAsync(cancellationToken);

        _ = taskAction switch
        {
            WfTaskAction.Approve => await taskService.ApproveAsync(
                link.TaskId, link.UserId, input.Comment, normalizedRequestId, cancellationToken),
            WfTaskAction.Reject => await taskService.RejectAsync(
                link.TaskId, link.UserId, input.Comment, normalizedRequestId, cancellationToken),
            WfTaskAction.Return => await taskService.ReturnAsync(
                link.TaskId, link.UserId, input.TargetNodeId, input.Comment, normalizedRequestId, cancellationToken),
            _ => throw WorkflowErrorCode.Exception(WorkflowErrorCode.TaskConflict),
        };

        if (link.ConsumedAtUtc is null)
        {
            await shareLinks.Db.Updateable<WfMobileShareLink>()
                .SetColumns(x => new WfMobileShareLink
                {
                    ConsumedAtUtc = nowUtc,
                    ConsumedAction = taskAction,
                })
                .Where(x => x.Id == link.Id && x.ConsumedAtUtc == null)
                .ExecuteCommandAsync(cancellationToken);
        }

        var duplicateAudit = normalizedRequestId is not null
            && await histories.AsQueryable()
                .Where(h => h.InstanceId == link.InstanceId
                            && h.EventType == WfHistoryEventType.MobileShareDecision
                            && h.RequestId == normalizedRequestId)
                .AnyAsync(cancellationToken);
        if (!duplicateAudit)
        {
            await WfHistorySequence.WriteSystemRowAsync(histories.Db, new WfHistory
            {
                InstanceId = link.InstanceId,
                EventType = WfHistoryEventType.MobileShareDecision,
                NodeId = link.NodeId,
                TokenId = taskSnapshot?.TokenId,
                NodeVisitId = taskSnapshot?.NodeVisitId,
                RequestId = normalizedRequestId,
                ActorType = WfHistoryActorType.Human,
                ActorUserId = link.UserId,
                PayloadJson = JsonSerializer.Serialize(new
                {
                    taskId = link.TaskId,
                    shareLinkId = link.Id,
                    action = taskAction.ToString(),
                    source = "shareLink",
                }, WfModelJson.Options),
            }, cancellationToken);
        }

        return await GetEnvelopeAsync(token, rawUnlockTicket, cancellationToken);
    }

    /// <inheritdoc />
    public virtual async Task<PagedList<WfMobileShareItemOutput>> PageLinksAsync(
        WfMobileSharePageInput input,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // 不清除 WfInstance 的 IOrgScoped 过滤器，确保管理端只看到当前机构数据范围。
        var page = await shareLinks.AsQueryable()
            .InnerJoin<WfInstance>((l, i) => l.InstanceId == i.Id)
            .WhereIF(input.InstanceId is > 0, (l, i) => l.InstanceId == input.InstanceId!.Value)
            .WhereIF(input.Status.HasValue, (l, i) => l.Status == input.Status!.Value)
            .OrderBy((l, i) => l.Id, OrderByType.Desc)
            .Select((l, i) => l)
            .ToPagedListAsync(input.Current, input.Size);

        if (page.Items.Count == 0)
        {
            return new PagedList<WfMobileShareItemOutput>
            {
                Current = page.Current,
                Size = page.Size,
                Total = page.Total,
                Items = [],
            };
        }

        var instanceIds = page.Items.Select(x => x.InstanceId).Distinct().ToList();
        var instanceMap = (await instances.AsQueryable()
                .ClearFilter<IOrgScoped>()
                .Where(i => instanceIds.Contains(i.Id))
                .ToListAsync(cancellationToken))
            .ToDictionary(i => i.Id);
        var versionIds = instanceMap.Values.Select(i => i.DefinitionVersionId).Distinct().ToList();
        var versionMap = (await versions.AsQueryable()
                .Where(v => versionIds.Contains(v.Id))
                .ToListAsync(cancellationToken))
            .ToDictionary(v => v.Id);
        var defIds = versionMap.Values.Select(v => v.DefinitionId).Distinct().ToList();
        var defMap = (await definitions.AsQueryable()
                .ClearFilter<IOrgScoped, ISoftDelete>()
                .Where(d => defIds.Contains(d.Id))
                .ToListAsync(cancellationToken))
            .ToDictionary(d => d.Id);
        var userNames = await WfListText.UserNamesAsync(
            instances.Db, page.Items.Select(x => x.UserId), cancellationToken);
        var modelCache = new Dictionary<long, WfModelIndex?>();

        var items = page.Items.Select(row =>
        {
            instanceMap.TryGetValue(row.InstanceId, out var instance);
            var defName = "";
            string? nodeName = null;
            if (instance is not null && versionMap.TryGetValue(instance.DefinitionVersionId, out var ver))
            {
                if (defMap.TryGetValue(ver.DefinitionId, out var def))
                    defName = def.Name;
                if (!modelCache.TryGetValue(ver.Id, out var index))
                {
                    var parsed = WfModelJson.Deserialize(ver.ModelJson);
                    index = parsed is null ? null : WfModelIndex.Build(parsed);
                    modelCache[ver.Id] = index;
                }
                nodeName = index?.Find(row.NodeId)?.Name;
            }

            return new WfMobileShareItemOutput
            {
                Id = row.Id,
                InstanceId = row.InstanceId,
                TaskId = row.TaskId,
                UserId = row.UserId,
                AssigneeName = userNames.GetValueOrDefault(row.UserId),
                NodeId = row.NodeId,
                NodeName = nodeName,
                DefinitionName = defName,
                BusinessKey = instance?.BusinessKey,
                Status = row.Status,
                FailedVerifyCount = row.FailedVerifyCount,
                ExpiresAtUtc = row.ExpiresAtUtc,
                UnlockedAtUtc = row.UnlockedAtUtc,
                ConsumedAtUtc = row.ConsumedAtUtc,
                ConsumedAction = row.ConsumedAction,
                RevokedAtUtc = row.RevokedAtUtc,
                CreateTime = row.CreateTime,
            };
        }).ToList();

        return new PagedList<WfMobileShareItemOutput>
        {
            Current = page.Current,
            Size = page.Size,
            Total = page.Total,
            Items = items,
        };
    }

    /// <inheritdoc />
    public virtual async Task RevokeAsync(
        long id,
        long callerUserId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var link = await shareLinks.AsQueryable()
            .InnerJoin<WfInstance>((l, i) => l.InstanceId == i.Id)
            .Where((l, i) => l.Id == id)
            .Select((l, i) => l)
            .FirstAsync(cancellationToken)
            ?? throw WorkflowErrorCode.Exception(
                WorkflowErrorCode.MobileShareInvalidOrExpired,
                new Dictionary<string, object?> { ["reason"] = "invalid" });

        if (link.Status == WfMobileShareStatus.Revoked)
            return;

        var nowUtc = timeProvider.GetUtcNow().UtcDateTime;
        await shareLinks.Db.Updateable<WfMobileShareLink>()
            .SetColumns(x => new WfMobileShareLink
            {
                Status = WfMobileShareStatus.Revoked,
                RevokedAtUtc = nowUtc,
                RevokedByUserId = callerUserId,
                UnlockTicketHash = null,
                UnlockExpiresAtUtc = null,
            })
            .Where(x => x.Id == link.Id)
            .ExecuteCommandAsync(cancellationToken);
    }

    private async Task<WfMobileEnvelopeOutput> BuildUnlockedEnvelopeAsync(
        WfMobileShareLink link,
        WfInstance instance,
        WfDefinitionVersion? version,
        string defName,
        WfModel? model,
        WfNode? node,
        string nodeName,
        string maskedName,
        CancellationToken cancellationToken)
    {
        var activeTask = instance.Status == WfInstanceStatus.Running
            ? await tasks.AsQueryable().Where(t => t.Id == link.TaskId).FirstAsync(cancellationToken)
            : null;
        var pendingActor = activeTask is null
            ? null
            : await actors.AsQueryable()
                .Where(a => a.Id == link.ActorId
                            && a.TaskId == link.TaskId
                            && a.UserId == link.UserId
                            && a.ActorType == WfActorType.Approver
                            && a.Status == WfActorStatus.Pending)
                .FirstAsync(cancellationToken);

        if (activeTask is not null && pendingActor is not null && model is not null && node is not null && IsNodeMobileAllowed(node))
        {
            var visibleVariables = WfFormRuntime.ProjectVisibleJson(
                model.FormSchema, instance.VariablesJson, node.Props?.FormPerms);
            var summary = await summaryProvider.BuildAsync(new WfMobileSummaryContext
            {
                Instance = instance,
                Task = activeTask,
                Model = model,
                Node = node,
                UserId = link.UserId,
                DefinitionId = version?.DefinitionId ?? 0,
                DefinitionName = defName,
                BusinessKey = instance.BusinessKey,
                VisibleVariablesJson = visibleVariables,
            }, cancellationToken);

            var starter = await instances.Db.Queryable<SysUser>()
                .Where(u => u.Id == instance.StarterUserId)
                .Select(u => new { u.Id, u.Name })
                .FirstAsync(cancellationToken);

            var canReturn = model.AllowReturn && node.Props?.ReturnPolicy is not null;
            var returnTargets = canReturn && node.Props?.ReturnPolicy == WfReturnPolicy.Any
                ? await ResolveReturnTargetsAsync(instance.Id, node.Id, model, cancellationToken)
                : [];

            return new WfMobileEnvelopeOutput
            {
                State = "pending",
                DefinitionName = defName,
                NodeName = nodeName,
                MaskedAssigneeName = maskedName,
                ExpiresAtUtc = link.ExpiresAtUtc,
                Pending = new WfMobilePendingDetailOutput
                {
                    InstanceId = instance.Id,
                    TaskId = activeTask.Id,
                    DefinitionName = defName,
                    BusinessKey = instance.BusinessKey,
                    NodeName = nodeName,
                    StarterName = starter?.Name,
                    TaskCreateTime = activeTask.CreateTime,
                    DueTime = activeTask.DueTime,
                    SummaryFields = summary.Fields,
                    Attachments = summary.Attachments,
                    RequiresDesktopForm = RequiresDesktopForm(model, node, instance.VariablesJson),
                    CanApprove = true,
                    CanReturn = canReturn,
                    CanReject = true,
                    ReturnPolicy = canReturn ? node.Props!.ReturnPolicy : null,
                    ReturnTargets = returnTargets,
                    ButtonLabels = node.Props?.ButtonLabels,
                },
            };
        }

        // 只读精简回执：不暴露他人意见、敏感变量或完整流转历史。
        var myHis = await hisTasks.AsQueryable()
            .Where(h => h.TaskId == link.TaskId && h.UserId == link.UserId)
            .OrderBy(h => h.Id, OrderByType.Desc)
            .FirstAsync(cancellationToken);

        string outcome;
        if (myHis is not null)
            outcome = myHis.Action == WfTaskAction.Return ? "returned" : "actedByMe";
        else if (instance.Status != WfInstanceStatus.Running)
            outcome = "instanceClosed";
        else
            outcome = "handledByOther";

        string? currentNodeSummary = null;
        if (instance.Status == WfInstanceStatus.Running && model is not null)
        {
            var curTask = await tasks.AsQueryable()
                .Where(t => t.InstanceId == instance.Id)
                .OrderBy(t => t.Id, OrderByType.Asc)
                .FirstAsync(cancellationToken);
            if (curTask is not null)
                currentNodeSummary = WfModelIndex.Build(model).Find(curTask.NodeId)?.Name ?? curTask.NodeId;
        }

        return new WfMobileEnvelopeOutput
        {
            State = "receipt",
            DefinitionName = defName,
            NodeName = nodeName,
            MaskedAssigneeName = maskedName,
            ExpiresAtUtc = link.ExpiresAtUtc,
            Receipt = new WfMobileReceiptOutput
            {
                Outcome = outcome,
                MyAction = myHis?.Action,
                ActedAt = myHis?.CreateTime,
                MyComment = myHis?.Comment,
                InstanceStatus = instance.Status,
                CurrentNodeSummary = currentNodeSummary,
            },
        };
    }

    private async Task<IReadOnlyList<WfMobileReturnTargetOutput>> ResolveReturnTargetsAsync(
        long instanceId,
        string currentNodeId,
        WfModel model,
        CancellationToken cancellationToken)
    {
        var walked = await histories.AsQueryable()
            .Where(h => h.InstanceId == instanceId && h.EventType == WfHistoryEventType.NodeEnter)
            .OrderBy(h => h.Id, OrderByType.Asc)
            .Select(h => h.NodeId)
            .ToListAsync(cancellationToken);
        var index = WfModelIndex.Build(model);
        var targets = new List<WfMobileReturnTargetOutput>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var nodeId in walked)
        {
            if (string.IsNullOrWhiteSpace(nodeId) || nodeId == currentNodeId || !seen.Add(nodeId))
                continue;
            var candidate = index.Find(nodeId);
            if (candidate is null || candidate.Type is not (WfNodeType.Start or WfNodeType.Approval))
                continue;
            targets.Add(new WfMobileReturnTargetOutput
            {
                NodeId = candidate.Id,
                NodeName = string.IsNullOrWhiteSpace(candidate.Name) ? candidate.Id : candidate.Name,
            });
        }
        return targets;
    }

    private async Task<TaskBundle?> LoadTaskBundleAsync(long taskId, CancellationToken cancellationToken)
    {
        var task = await tasks.AsQueryable()
            .Where(t => t.Id == taskId)
            .FirstAsync(cancellationToken);
        if (task is null) return null;

        var instance = await instances.AsQueryable()
            .ClearFilter<IOrgScoped>()
            .Where(i => i.Id == task.InstanceId)
            .FirstAsync(cancellationToken);
        if (instance is null) return null;

        var version = await versions.AsQueryable()
            .Where(v => v.Id == instance.DefinitionVersionId)
            .FirstAsync(cancellationToken);
        if (version is null) return null;

        var model = WfModelJson.Deserialize(version.ModelJson);
        var node = model is null ? null : WfModelIndex.Build(model).Find(task.NodeId);
        if (model is null || node is null) return null;

        var def = await definitions.AsQueryable()
            .ClearFilter<IOrgScoped, ISoftDelete>()
            .Where(d => d.Id == version.DefinitionId)
            .FirstAsync(cancellationToken);

        return new TaskBundle(task, instance, version, def, model, node);
    }

    private async Task<(WfMobileShareLink? Link, string? FailState)> LookupLinkForReadAsync(
        string? rawToken,
        CancellationToken cancellationToken)
    {
        var token = NormalizeToken(rawToken);
        if (token is null)
            return (null, "invalid");

        var tokenHash = ComputeSha256Hex(token);
        var link = await shareLinks.AsQueryable()
            .Where(x => x.TokenHash == tokenHash)
            .FirstAsync(cancellationToken);
        if (link is null)
            return (null, "invalid");
        if (link.Status == WfMobileShareStatus.Locked)
            return (null, "lockedOut");
        if (link.Status is WfMobileShareStatus.Revoked or WfMobileShareStatus.Superseded)
            return (null, "revoked");
        if (link.ExpiresAtUtc <= timeProvider.GetUtcNow().UtcDateTime)
            return (null, "expired");
        return (link, null);
    }

    private static void EnsureLinkActiveAndUnexpired(WfMobileShareLink link, DateTime nowUtc)
    {
        if (link.Status == WfMobileShareStatus.Locked)
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.MobileShareLocked);
        if (link.Status == WfMobileShareStatus.Revoked)
            throw InvalidLink("revoked");
        if (link.Status == WfMobileShareStatus.Superseded)
            throw InvalidLink("superseded");
        if (link.ExpiresAtUtc <= nowUtc)
            throw InvalidLink("expired");
    }

    private static AdminException InvalidLink(string reason) =>
        WorkflowErrorCode.Exception(
            WorkflowErrorCode.MobileShareInvalidOrExpired,
            new Dictionary<string, object?> { ["reason"] = reason });

    private async Task<bool> IsUserEnabledForMobileAsync(long userId, CancellationToken cancellationToken)
    {
        var pref = await userPrefs.AsQueryable()
            .Where(p => p.UserId == userId && p.Enabled == true)
            .AnyAsync(cancellationToken);
        return pref;
    }

    private async Task<bool> HasSendOrMonitorPermissionAsync(long userId, CancellationToken cancellationToken)
    {
        if (currentUser?.IsSuperAdmin == true)
            return true;
        if (permissions is null)
            return false;
        var codes = await permissions.GetPermissionCodesAsync(userId, cancellationToken);
        return codes.Contains("GET:/api/v1/workflow/instance/monitor")
               || codes.Contains("POST:/api/v1/workflow/mobile-share/send");
    }

    private static bool IsNodeMobileAllowed(WfNode? node) =>
        node?.Type == WfNodeType.Approval && node.Props?.AllowMobileApproval != false;

    private static bool RequiresDesktopForm(WfModel model, WfNode node, string? variablesJson)
    {
        if (model.FormSchema is null || !string.IsNullOrWhiteSpace(model.FormComponent))
            return false;

        var perms = node.Props?.FormPerms;
        if (perms is null || perms.Count == 0)
            return false;

        Dictionary<string, JsonElement> values = new(StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(variablesJson))
        {
            try
            {
                using var doc = JsonDocument.Parse(variablesJson);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in doc.RootElement.EnumerateObject())
                        values[prop.Name] = prop.Value.Clone();
                }
            }
            catch (JsonException)
            {
                return true;
            }
        }

        foreach (var field in model.FormSchema.Fields)
        {
            if (!field.Required) continue;
            var matches = perms.Where(p => p is not null && p.Field == field.Key).ToArray();
            var explicitlyEditable = matches.Length > 0 && matches.All(p => p.Access == WfFormPermAccess.Editable);
            if (!explicitlyEditable) continue;

            if (!values.TryGetValue(field.Key, out var value) || IsJsonValueEmpty(value))
                return true;
        }

        return false;
    }

    private static bool IsJsonValueEmpty(JsonElement value) =>
        value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
        || value.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(value.GetString())
        || value.ValueKind == JsonValueKind.Array && value.GetArrayLength() == 0;

    private string RequireTrustedPublicBaseUrl()
    {
        if (!MobileApprovalOptions.TryNormalizePublicBaseUrl(MobileOptions.PublicBaseUrl, out var normalized))
        {
            throw WorkflowErrorCode.Exception(
                WorkflowErrorCode.MobileApprovalDisabled,
                new Dictionary<string, object?> { ["reason"] = "publicBaseUrlMissing" });
        }

        return normalized;
    }

    protected virtual string BuildShareUrl(string rawToken, string trustedBaseUrl)
    {
        var route = MobileOptions.RoutePath.StartsWith('/') ? MobileOptions.RoutePath : $"/{MobileOptions.RoutePath}";
        route = route.TrimEnd('/');
        return $"{trustedBaseUrl}{route}#t={Uri.EscapeDataString(rawToken)}";
    }

    private static bool IsUnlockTicketValid(WfMobileShareLink link, string? rawUnlockTicket, DateTime nowUtc)
    {
        if (string.IsNullOrWhiteSpace(rawUnlockTicket)
            || string.IsNullOrWhiteSpace(link.UnlockTicketHash)
            || link.UnlockExpiresAtUtc is not { } expiresUtc
            || expiresUtc <= nowUtc)
        {
            return false;
        }

        var actualHash = ComputeSha256Hex(rawUnlockTicket.Trim());
        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(actualHash),
            Encoding.ASCII.GetBytes(link.UnlockTicketHash));
    }

    private static string? NormalizeToken(string? rawToken)
    {
        if (string.IsNullOrWhiteSpace(rawToken))
            return null;
        var trimmed = rawToken.Trim();
        return trimmed.Length is >= 16 and <= 128 && !trimmed.Any(char.IsControl) ? trimmed : null;
    }

    private static string ComputeSha256Hex(string input) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(input)));

    private static string ComputeSaltedCodeHash(string salt, string code) =>
        ComputeSha256Hex($"{salt}:{code}");

    private static bool VerifySaltedCode(string salt, string expectedHashHex, string code)
    {
        var actualHex = ComputeSaltedCodeHash(salt, code);
        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(actualHex),
            Encoding.ASCII.GetBytes(expectedHashHex));
    }

    private static string MaskDisplayName(string? name)
    {
        var trimmed = name?.Trim() ?? "";
        if (trimmed.Length == 0) return "*";
        if (trimmed.Length == 1) return $"{trimmed}*";
        return $"{trimmed[0]}*";
    }

    private static string MaskRecipient(string? email, string? name)
    {
        var addr = email?.Trim() ?? "";
        var at = addr.IndexOf('@');
        if (at > 0 && at < addr.Length - 1)
            return $"{addr[0]}***{addr[at..]}";
        return MaskDisplayName(name);
    }

    private sealed record TaskBundle(
        WfTask Task,
        WfInstance Instance,
        WfDefinitionVersion Version,
        WfDefinition? Definition,
        WfModel Model,
        WfNode Node);
}
