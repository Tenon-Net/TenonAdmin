using System.Text.Json;
using Microsoft.Extensions.Logging;
using SqlSugar;
using TenonAdmin.Core;
using TenonAdmin.Services;
using TenonAdmin.SqlSugar;

namespace TenonAdmin.Workflow;

public partial class WfInstanceService
{
    /// <summary>
    /// 流程图回放:取最后一次向后跳转之后的 <see cref="WfHistoryEventType.NodeEnter"/> 节点。
    /// 重提/拒绝/退回会让同一节点反复进出;丢掉 cutoff 会把回退前旧路径一起点亮。
    /// </summary>
    protected virtual IReadOnlyList<string> CollectVisitedNodeIds(IReadOnlyList<WfHistory> events)
    {
        var pathsByToken = new Dictionary<long, List<string>>();
        var tokenOrder = new List<long>();

        List<string> PathFor(long tokenId)
        {
            if (!pathsByToken.TryGetValue(tokenId, out var list))
            {
                list = [];
                pathsByToken[tokenId] = list;
                tokenOrder.Add(tokenId);
            }

            return list;
        }

        static string? ExtractPayloadString(string? payloadJson, string propertyName)
        {
            if (string.IsNullOrWhiteSpace(payloadJson))
                return null;
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(payloadJson);
                if (doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
                    && doc.RootElement.TryGetProperty(propertyName, out var prop)
                    && prop.ValueKind == System.Text.Json.JsonValueKind.String)
                {
                    return prop.GetString();
                }
            }
            catch (System.Text.Json.JsonException)
            {
            }

            return null;
        }

        static long? ExtractPayloadInt64(string? payloadJson, string propertyName)
        {
            if (string.IsNullOrWhiteSpace(payloadJson))
                return null;
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(payloadJson);
                if (doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
                    && doc.RootElement.TryGetProperty(propertyName, out var prop)
                    && prop.TryGetInt64(out var val))
                {
                    return val;
                }
            }
            catch (System.Text.Json.JsonException)
            {
            }

            return null;
        }

        foreach (var e in events)
        {
            var tokenKey = e.TokenId ?? 0;
            switch (e.EventType)
            {
                case WfHistoryEventType.TaskReturned:
                case WfHistoryEventType.InstanceResubmitted:
                    pathsByToken.Clear();
                    tokenOrder.Clear();
                    break;

                case WfHistoryEventType.ParallelCancelled:
                {
                    var childTokenId = ExtractPayloadInt64(e.PayloadJson, "childTokenId");
                    if (childTokenId.HasValue)
                        pathsByToken.Remove(childTokenId.Value);
                    break;
                }

                case WfHistoryEventType.TakeBack:
                {
                    var targetId = ExtractPayloadString(e.PayloadJson, "targetNodeId") ?? e.NodeId;
                    var path = PathFor(tokenKey);
                    var idx = string.IsNullOrWhiteSpace(targetId) ? -1 : path.IndexOf(targetId);
                    if (idx >= 0)
                        path.RemoveRange(idx, path.Count - idx);
                    else
                        path.Clear();
                    break;
                }

                case WfHistoryEventType.RejectRouted:
                {
                    var targetId = ExtractPayloadString(e.PayloadJson, "targetNodeId");
                    var path = PathFor(tokenKey);
                    var idx = string.IsNullOrWhiteSpace(targetId) ? -1 : path.IndexOf(targetId);
                    if (idx >= 0)
                        path.RemoveRange(idx, path.Count - idx);
                    else
                        path.Clear();
                    break;
                }

                case WfHistoryEventType.NodeEnter:
                {
                    if (string.IsNullOrWhiteSpace(e.NodeId))
                        break;
                    var path = PathFor(tokenKey);
                    if (!path.Contains(e.NodeId, StringComparer.Ordinal))
                        path.Add(e.NodeId);
                    break;
                }
            }
        }

        var visited = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tokenId in tokenOrder)
        {
            if (!pathsByToken.TryGetValue(tokenId, out var path))
                continue;
            foreach (var nodeId in path)
            {
                if (seen.Add(nodeId))
                    visited.Add(nodeId);
            }
        }

        return visited;
    }

    protected virtual WfHisTaskOutput MapHisTask(WfHisTask h) => new()
    {
        Id = h.Id,
        TaskId = h.TaskId,
        TokenId = h.TokenId,
        NodeVisitId = h.NodeVisitId,
        NodeId = h.NodeId,
        NodeName = h.NodeName,
        UserId = h.UserId,
        ActorId = h.ActorId,
        Action = h.Action,
        Comment = h.Comment,
        OriginalUserId = h.OriginalUserId,
        DelegationRuleId = h.DelegationRuleId,
        DelegationScopeOrgId = h.DelegationScopeOrgId,
        TransferToUserId = h.TransferToUserId,
        TargetUserId = h.TargetUserId,
        DurationMs = h.DurationMs,
        CreateTime = h.CreateTime,
    };

    /// <summary>批量解析运行时需要展示的用户姓名，避免按办理人逐条查询。</summary>
    protected virtual async Task<IReadOnlyDictionary<long, string>> ResolveUserDisplayNamesAsync(
        IReadOnlyCollection<long> userIds,
        CancellationToken cancellationToken)
    {
        if (userIds.Count == 0)
            return new Dictionary<long, string>();

        var ids = userIds.Distinct().ToList();
        var rows = await instances.Db.Queryable<SysUser>()
            .Where(user => ids.Contains(user.Id))
            .Select(user => new { user.Id, user.Name })
            .ToListAsync(cancellationToken);
        return rows
            .Where(user => !string.IsNullOrWhiteSpace(user.Name))
            .ToDictionary(user => user.Id, user => user.Name);
    }

    /// <summary>投影当前审批任务的实际办理人。</summary>
    protected virtual WfTaskParticipantOutput MapTaskParticipant(
        WfTaskActor actor,
        IReadOnlyDictionary<long, string> userNames) => new()
    {
        ActorId = actor.Id,
        UserId = actor.UserId,
        DisplayName = userNames.GetValueOrDefault(actor.UserId),
        OriginalUserId = actor.OriginalUserId,
        OriginalDisplayName = actor.OriginalUserId is { } originalUserId
            ? userNames.GetValueOrDefault(originalUserId)
            : null,
        Status = actor.Status,
        Sort = actor.Sort,
        ActivatedTime = actor.ActivatedTime,
    };

    /// <summary>把持久态签核模式映射为公开模型的字符串枚举。</summary>
    protected virtual WfApprovalMode MapApprovalMode(WfSignMode mode) => mode switch
    {
        WfSignMode.All => WfApprovalMode.All,
        WfSignMode.Sequential => WfApprovalMode.Seq,
        _ => WfApprovalMode.Any,
    };

    /// <summary>从实例绑定版本解析历史审批任务的模式；非审批节点不推测。</summary>
    protected virtual WfApprovalMode? ResolveModelApprovalMode(WfNode? node)
    {
        if (node?.Type != WfNodeType.Approval)
            return null;
        return node.Props?.Mode ?? WfApprovalMode.Any;
    }

    /// <summary>为历史动作补充当前用户目录中的展示名和可靠的自动处理标识。</summary>
    protected virtual WfHisTaskOutput EnrichHisTask(
        WfHisTaskOutput output,
        IReadOnlyDictionary<long, string> userNames,
        bool isAutomatic) => output with
    {
        OperatorName = userNames.GetValueOrDefault(output.UserId),
        IsAutomatic = isAutomatic,
        OriginalUserName = output.OriginalUserId is { } originalUserId
            ? userNames.GetValueOrDefault(originalUserId)
            : null,
        TransferToUserName = output.TransferToUserId is { } transferToUserId
            ? userNames.GetValueOrDefault(transferToUserId)
            : null,
        TargetUserName = output.TargetUserId is { } targetUserId
            ? userNames.GetValueOrDefault(targetUserId)
            : null,
    };

    /// <summary>
    /// 组合历史动作与 TaskCreated 事件生成已结束任务锚点。事件必须属于当前实例查询结果，且载荷版本与
    /// taskId 形状均受校验；旧 HisTask 只有 TaskId 时仍保留，token 可为空。
    /// </summary>
    protected virtual IReadOnlyList<PastTaskAnchor> BuildPastTaskAnchors(
        IReadOnlyList<WfHisTask> his,
        IReadOnlyList<WfHistory> events,
        IReadOnlyCollection<long> currentTaskIds)
    {
        var currentIds = currentTaskIds.ToHashSet();
        var anchors = new Dictionary<long, PastTaskAnchor>();

        foreach (var item in events.Where(item => item.EventType == WfHistoryEventType.TaskCreated))
        {
            if (!TryReadTaskCreatedPayload(item, out var taskId, out var approvalMode)
                || currentIds.Contains(taskId))
                continue;
            anchors[taskId] = new PastTaskAnchor(
                taskId,
                item.TokenId,
                item.NodeVisitId,
                item.NodeId ?? "",
                null,
                item.CreateTime,
                item.Id,
                approvalMode);
        }

        foreach (var item in his.Where(item => item.TaskId is > 0 && !currentIds.Contains(item.TaskId.Value)))
        {
            var taskId = item.TaskId!.Value;
            if (anchors.TryGetValue(taskId, out var anchor))
            {
                anchors[taskId] = anchor with
                {
                    TokenId = anchor.TokenId ?? item.TokenId,
                    NodeVisitId = anchor.NodeVisitId ?? item.NodeVisitId,
                    NodeId = string.IsNullOrWhiteSpace(anchor.NodeId) ? item.NodeId : anchor.NodeId,
                    NodeName = item.NodeName ?? anchor.NodeName,
                };
                continue;
            }

            anchors[taskId] = new PastTaskAnchor(
                taskId,
                item.TokenId,
                item.NodeVisitId,
                item.NodeId,
                item.NodeName,
                item.CreateTime,
                item.Id);
        }

        return anchors.Values
            .OrderBy(item => item.CreateTime)
            .ThenBy(item => item.SortId)
            .ToList();
    }

    /// <summary>
    /// TaskCompleted 事件与 HisTask 按同一 task/user/action 的序位一一对应；仅事件明确标记 Timeout 时
    /// 标为自动。若旧数据缺事件或数量不一致，则整组保持未知，避免把人工动作误标为自动。
    /// </summary>
    protected virtual IReadOnlySet<long> ResolveAutomaticHisTaskIds(
        IReadOnlyList<WfHisTask> his,
        IReadOnlyList<WfHistory> events)
    {
        var completed = events
            .Where(item => item.EventType == WfHistoryEventType.TaskCompleted)
            .Select(item => TryReadCompletedTaskKey(item, out var key)
                ? (Valid: true, Key: key, Event: item)
                : (Valid: false, Key: default((long TaskId, long UserId, WfTaskAction Action)), Event: item))
            .Where(item => item.Valid)
            .GroupBy(item => item.Key)
            .ToDictionary(
                group => group.Key,
                group => group.OrderBy(item => item.Event.Sequence)
                    .ThenBy(item => item.Event.CreateTime)
                    .ThenBy(item => item.Event.Id)
                    .Select(item => item.Event)
                    .ToList());
        var history = his
            .Where(item => item.TaskId is > 0)
            .GroupBy(item => (item.TaskId!.Value, item.UserId, item.Action))
            .ToDictionary(
                group => group.Key,
                group => group.OrderBy(item => item.CreateTime).ThenBy(item => item.Id).ToList());
        var result = new HashSet<long>();

        foreach (var (key, rows) in history)
        {
            if (!completed.TryGetValue(key, out var matchingEvents) || matchingEvents.Count != rows.Count)
                continue;
            for (var index = 0; index < rows.Count; index++)
            {
                if (matchingEvents[index].ActorType == WfHistoryActorType.Timeout)
                    result.Add(rows[index].Id);
            }
        }

        return result;
    }

    private static bool TryReadPositiveTaskId(WfHistory item, out long taskId)
    {
        taskId = 0;
        if (!TryParsePayload(item, out var document))
            return false;
        using (document)
        {
            return document!.RootElement.ValueKind == JsonValueKind.Object
                   && document.RootElement.TryGetProperty("taskId", out var property)
                   && property.ValueKind == JsonValueKind.Number
                   && property.TryGetInt64(out taskId)
                   && taskId > 0;
        }
    }

    /// <summary>
    /// 读取 TaskCreated 的任务标识及实际签核模式。版本 0/1 的旧载荷允许缺少 signMode，
    /// 此时只建立任务锚点并保留未知模式；类型错误、未知枚举或数值枚举均不采信模式。
    /// </summary>
    protected virtual bool TryReadTaskCreatedPayload(
        WfHistory item,
        out long taskId,
        out WfApprovalMode? approvalMode)
    {
        taskId = 0;
        approvalMode = null;
        if (!TryParsePayload(item, out var document))
            return false;
        using (document)
        {
            var root = document!.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("taskId", out var taskProperty)
                || taskProperty.ValueKind != JsonValueKind.Number
                || !taskProperty.TryGetInt64(out taskId)
                || taskId <= 0)
                return false;

            if (!root.TryGetProperty("signMode", out var modeProperty))
                return true;
            if (modeProperty.ValueKind != JsonValueKind.String)
                return true;

            var signMode = modeProperty.GetString() switch
            {
                nameof(WfSignMode.Any) => WfSignMode.Any,
                nameof(WfSignMode.All) => WfSignMode.All,
                nameof(WfSignMode.Sequential) => WfSignMode.Sequential,
                _ => (WfSignMode?)null,
            };
            if (signMode is not null)
                approvalMode = MapApprovalMode(signMode.Value);
            return true;
        }
    }

    private static bool TryReadCompletedTaskKey(
        WfHistory item,
        out (long TaskId, long UserId, WfTaskAction Action) key)
    {
        key = default;
        if (!TryParsePayload(item, out var document))
            return false;
        using (document)
        {
            var root = document!.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("taskId", out var taskProperty)
                || taskProperty.ValueKind != JsonValueKind.Number
                || !taskProperty.TryGetInt64(out var taskId)
                || taskId <= 0
                || !root.TryGetProperty("userId", out var userProperty)
                || userProperty.ValueKind != JsonValueKind.Number
                || !userProperty.TryGetInt64(out var userId)
                || userId <= 0
                || !root.TryGetProperty("action", out var actionProperty)
                || actionProperty.ValueKind != JsonValueKind.String
                || !Enum.TryParse<WfTaskAction>(actionProperty.GetString(), false, out var action)
                || !Enum.IsDefined(action))
                return false;
            key = (taskId, userId, action);
            return true;
        }
    }

    private static bool TryParsePayload(WfHistory item, out JsonDocument? document)
    {
        document = null;
        if (item.PayloadVersion is not (0 or 1) || string.IsNullOrWhiteSpace(item.PayloadJson))
            return false;
        try
        {
            document = JsonDocument.Parse(item.PayloadJson);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    protected virtual IReadOnlyList<WfParallelForkOutput> MapParallelForks(
        WfModel? model,
        IReadOnlyList<WfToken> runtimeTokens,
        IReadOnlyList<WfParallelArm> runtimeArms,
        IReadOnlyList<WfHistory> events)
    {
        if (runtimeArms.Count == 0) return [];

        var tokenMap = runtimeTokens.ToDictionary(token => token.Id);
        var forkNodeIds = new Dictionary<long, string?>();
        foreach (var item in events.Where(item => item.EventType == WfHistoryEventType.ParallelFork))
        {
            if (string.IsNullOrWhiteSpace(item.PayloadJson)
                || !TryReadForkId(item.PayloadJson, out var forkId))
                continue;
            forkNodeIds[forkId] = item.NodeId;
        }

        var index = model is null ? null : WfModelIndex.Build(model);
        return runtimeArms
            .GroupBy(arm => arm.ForkId)
            .OrderBy(group => group.Key)
            .Select(group =>
            {
                var rows = group.ToList();
                var parent = tokenMap.GetValueOrDefault(rows[0].ParentTokenId);
                var status = rows.Any(row => row.Status == WfParallelArmStatus.Active)
                    ? WfParallelForkStatus.Waiting
                    : rows.All(row => row.Status == WfParallelArmStatus.Completed)
                        ? WfParallelForkStatus.Joined
                        : WfParallelForkStatus.Cancelled;
                var isCurrentFork = parent?.ForkId == group.Key;
                var activeArmCount = rows.Count(row => row.Status == WfParallelArmStatus.Active);
                var nodeId = forkNodeIds.GetValueOrDefault(group.Key);
                var node = nodeId is null ? null : index?.Find(nodeId);
                var armNames = node?.ParallelArms?
                    .Where(arm => !string.IsNullOrWhiteSpace(arm.Id) && !string.IsNullOrWhiteSpace(arm.Name))
                    .GroupBy(arm => arm.Id, StringComparer.Ordinal)
                    .ToDictionary(g => g.Key, g => g.First().Name.Trim(), StringComparer.Ordinal);
                return new WfParallelForkOutput
                {
                    ForkId = group.Key,
                    ParentTokenId = rows[0].ParentTokenId,
                    ParentNodeVisitId = rows[0].ParentNodeVisitId,
                    NodeId = nodeId,
                    NodeName = node?.Name,
                    // 父 token 会被下一次重提复用；旧 fork 不能读取它当前代次的状态。
                    ParentTokenStatus = isCurrentFork
                        ? parent!.Status
                        : status switch
                        {
                            WfParallelForkStatus.Waiting => WfTokenStatus.WaitingJoin,
                            WfParallelForkStatus.Joined => WfTokenStatus.Active,
                            _ => WfTokenStatus.Cancelled,
                        },
                    PendingArmCount = isCurrentFork
                        ? parent!.PendingArmCount ?? activeArmCount
                        : activeArmCount,
                    Status = status,
                    Arms = rows.Select(row =>
                    {
                        var child = row.ChildTokenId is { } childId
                            ? tokenMap.GetValueOrDefault(childId)
                            : null;
                        var childNode = child is null ? null : index?.Find(child.NodeId);
                        return new WfParallelArmOutput
                        {
                            ForkId = row.ForkId,
                            ArmId = row.ArmId,
                            ArmName = armNames?.GetValueOrDefault(row.ArmId),
                            ParentTokenId = row.ParentTokenId,
                            ChildTokenId = row.ChildTokenId,
                            Status = row.Status,
                            ParentNodeVisitId = row.ParentNodeVisitId,
                            ChildEntryNodeVisitId = row.ChildEntryNodeVisitId,
                            CurrentNodeId = child?.NodeId,
                            CurrentNodeName = childNode?.Name,
                            ChildTokenStatus = child?.Status,
                            Reason = row.Reason,
                        };
                    }).ToList(),
                };
            })
            .ToList();
    }

    private static bool TryReadForkId(string payloadJson, out long forkId)
    {
        forkId = 0;
        try
        {
            using var document = JsonDocument.Parse(payloadJson);
            return document.RootElement.TryGetProperty("forkId", out var value)
                   && value.TryGetInt64(out forkId);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    protected virtual WfAiDecisionAuditOutput MapAiDecisionAudit(WfAiDecision row) => new()
    {
        Id = row.Id,
        NodeId = row.NodeId,
        AttemptNo = row.AttemptNo,
        ProviderResultType = row.ProviderResultType,
        Provider = ReadOptionalHash(row.Provider),
        Model = ReadOptionalHash(row.Model),
        InputHash = ReadOptionalHash(row.InputHash),
        PromptVersion = ReadOptionalHash(row.PromptVersion),
        ProposalSchemaVersion = row.ProposalSchemaVersion,
        SchemaValid = row.SchemaValid,
        PolicyVersion = ReadOptionalHash(row.PolicyVersion),
        PolicyClassification = row.PolicyClassification,
        Recommendation = row.Recommendation,
        Confidence = row.Confidence,
        RiskFlags = ReadStringArray(row.RiskFlagsJson),
        EvidenceRefs = ReadEvidenceRefs(row.EvidenceRefsJson),
        LatencyMilliseconds = row.LatencyMilliseconds,
        PromptTokens = row.PromptTokens,
        CompletionTokens = row.CompletionTokens,
        TotalTokens = row.TotalTokens,
        FallbackReason = row.FallbackReason,
        ShadowMode = row.ShadowMode,
        CreateTime = row.CreateTime,
    };

    private static IReadOnlyList<string> ReadStringArray(string? json)
    {
        if (json is null) return [];
        if (string.IsNullOrWhiteSpace(json) || json.Length > MaximumAiAuditJsonCharacters)
            throw AuditIntegrityException();
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
                throw AuditIntegrityException();

            var values = document.RootElement.EnumerateArray().ToArray();
            if (values.Length > AiDecisionProposalParser.MaximumRiskFlagCount
                || values.Any(item => item.ValueKind != JsonValueKind.String
                                      || !AiDecisionEvidence.IsValidContentHash(item.GetString())))
                throw AuditIntegrityException();

            var result = values.Select(item => item.GetString()!).ToArray();
            if (result.Distinct(StringComparer.Ordinal).Count() != result.Length)
                throw AuditIntegrityException();
            return result;
        }
        catch (JsonException)
        {
            throw AuditIntegrityException();
        }
    }

    private static IReadOnlyList<WfAiDecisionEvidenceRefOutput> ReadEvidenceRefs(string? json)
    {
        if (json is null) return [];
        if (string.IsNullOrWhiteSpace(json) || json.Length > MaximumAiAuditJsonCharacters)
            throw AuditIntegrityException();
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
                throw AuditIntegrityException();

            var items = document.RootElement.EnumerateArray().ToArray();
            if (items.Length > AiDecisionProposalParser.MaximumEvidenceCount
                || items.Any(item => !IsValidEvidenceRef(item)))
            {
                throw AuditIntegrityException();
            }

            var result = items
                .Select(item => new WfAiDecisionEvidenceRefOutput
                {
                    Id = item.GetProperty("id").GetString()!,
                    Source = item.GetProperty("source").GetString()!,
                    ContentHash = item.GetProperty("contentHash").GetString()!,
                })
                .ToArray();
            if (result.Select(item => (item.Id, item.Source, item.ContentHash)).Distinct().Count() != result.Length)
                throw AuditIntegrityException();
            return result;
        }
        catch (JsonException)
        {
            throw AuditIntegrityException();
        }
    }

    private static bool IsValidEvidenceRef(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object)
            return false;

        var properties = item.EnumerateObject().ToArray();
        if (properties.Length != 3
            || properties.Select(property => property.Name).Distinct(StringComparer.Ordinal).Count() != 3
            || !item.TryGetProperty("id", out var id)
            || !item.TryGetProperty("source", out var source)
            || !item.TryGetProperty("contentHash", out var hash)
            || id.ValueKind != JsonValueKind.String
            || source.ValueKind != JsonValueKind.String
            || hash.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        return AiDecisionEvidence.IsValidContentHash(id.GetString())
               && AiDecisionEvidence.IsValidContentHash(source.GetString())
               && AiDecisionEvidence.IsValidContentHash(hash.GetString());
    }

    private static string? ReadOptionalHash(string? value)
    {
        if (value is not null && !AiDecisionEvidence.IsValidContentHash(value))
            throw AuditIntegrityException();
        return value;
    }

    private static AdminException AuditIntegrityException() =>
        WorkflowErrorCode.Exception(
            WorkflowErrorCode.OperationFailed,
            new Dictionary<string, object?> { ["reason"] = "aiAuditCorrupt" });
}
