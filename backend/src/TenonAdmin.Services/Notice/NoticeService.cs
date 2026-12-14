using SqlSugar;
using TenonAdmin.Core;
using TenonAdmin.SqlSugar;

namespace TenonAdmin.Services;

/// <summary>
/// <see cref="INoticeService"/> 默认实现。通知按接收目标可见，不带机构范围。
/// 每用户已读状态记 <see cref="SysNoticeRead"/>。未读数在库中实时统计，避免发布或标记已读后的缓存滞后。
/// </summary>
public class NoticeService(
    IRepository<SysNotice> notices,
    IRepository<SysNoticeRead> reads,
    IRepository<SysNoticeReceiver> receivers,
    IRbacService rbac,
    ICurrentUser currentUser,
    IRealtimePublisher? realtime = null,
    // QA25.2:定向发布前校验接收目标存在性(角色/用户),尾随可选——消费者子类省略也能编译(§5.3);
    // 未注入时(如手工构造的旧测试)跳过校验,行为与批次前一致。
    IRepository<SysUser>? users = null,
    IRepository<SysRole>? roles = null) : INoticeService
{
    private const int ReadBatchSize = 128;

    /// <summary>当前登录用户 Id(用户端端点均 <c>[ActiveSession]</c> 保证已认证;缺失按令牌失效处理)。</summary>
    private long CurrentUserId
    {
        get
        {
            AdminException.ThrowIf(currentUser.UserId is null, ErrorCode.TokenInvalid);
            return currentUser.UserId!.Value;
        }
    }

    /// <summary>
    /// "当前用户可见"的通知查询:全体广播 + 定向到我角色/我本人的。
    /// <para>角色仍由 <see cref="IRbacService.GetUserRoleIdsAsync"/> 决定。
    /// 使用接收目标的存在性判断，用户同时持有多个命中角色时也只得到一条通知。</para>
    /// </summary>
    protected virtual async Task<ISugarQueryable<SysNotice>> VisibleToMeAsync(long me)
    {
        var myRoleIds = (await rbac.GetUserRoleIdsAsync(me)).ToList();
        return notices.AsQueryable()
            .Where(n => n.ReceiverType == ReceiverType.All ||
                SqlFunc.Subqueryable<SysNoticeReceiver>()
                    .EnableTableFilter()
                    .Where(r => r.NoticeId == n.Id &&
                        ((n.ReceiverType == ReceiverType.Role && myRoleIds.Contains(r.ReceiverId))
                         || (n.ReceiverType == ReceiverType.User && r.ReceiverId == me)))
                    .Any());
    }

    /// <summary>筛选尚无有效已读回执的通知，沿用回执的全局过滤器。</summary>
    protected virtual ISugarQueryable<SysNotice> FilterUnread(ISugarQueryable<SysNotice> visible, long userId) =>
        visible.Where(n => SqlFunc.Subqueryable<SysNoticeRead>()
            .EnableTableFilter()
            .Where(r => r.NoticeId == n.Id && r.UserId == userId)
            .NotAny());

    /// <inheritdoc />
    public virtual async Task<long> PublishAsync(NoticePublishInput input)
    {
        // 定向发布(非全体广播)必须先过关:目标非空 + 全部真实存在(启用中、未删除)。
        // 在插入通知本体<b>之前</b>校验并整体拒绝——避免插了通知却一个接收目标都没落地(或落了假目标)的半成品状态(QA25.2)。
        List<long> targetIds = [];
        if (input.ReceiverType != ReceiverType.All)
        {
            targetIds = (input.ReceiverIds ?? []).Distinct().ToList();
            AdminException.ThrowIf(targetIds.Count == 0, ErrorCode.NoticeReceiverRequired);
            await EnsureReceiversExistAsync(input.ReceiverType, targetIds);
        }

        var entity = new SysNotice
        {
            Title = input.Title,
            Content = input.Content,
            Type = input.Type,
            ReceiverType = input.ReceiverType,
        };
        await notices.InsertAsync(entity);
        // 定向发送:每个目标(角色 Id 或用户 Id)写一行接收目标;全体广播不写行。
        if (targetIds.Count > 0)
        {
            var rows = targetIds
                .Select(rid => new SysNoticeReceiver { NoticeId = entity.Id, ReceiverId = rid })
                .ToList();
            await receivers.InsertRangeAsync(rows);
        }
        // 实时推送(开启时):发布即广播 notice-changed,各端立刻自查未读角标(替代最长 30s 轮询延迟)。
        // ponytail: 广播让各端自查未读数。并发量大时可按接收目标缩小推送范围。
        if (realtime is not null)
            await realtime.NotifyAllAsync("notice-changed");
        return entity.Id;
    }

    /// <summary>
    /// 校验定向发布的接收目标全部真实存在(保守语义:启用中 + 未删除——全局软删过滤器已排除已删行)。
    /// 未注入对应仓储(消费者精简子类)时跳过,行为与批次前一致(不阻断发布)。
    /// </summary>
    protected virtual async Task EnsureReceiversExistAsync(ReceiverType type, IReadOnlyCollection<long> targetIds)
    {
        if (type == ReceiverType.Role)
        {
            if (roles is null) return;
            var existing = await roles.AsQueryable()
                .Where(r => targetIds.Contains(r.Id) && r.Enabled)
                .Select(r => r.Id).ToListAsync();
            AdminException.ThrowIf(targetIds.Except(existing).Any(), ErrorCode.NoticeReceiverNotFound);
        }
        else if (type == ReceiverType.User)
        {
            if (users is null) return;
            var existing = await users.AsQueryable()
                .Where(u => targetIds.Contains(u.Id) && u.Enabled)
                .Select(u => u.Id).ToListAsync();
            AdminException.ThrowIf(targetIds.Except(existing).Any(), ErrorCode.NoticeReceiverNotFound);
        }
    }

    /// <inheritdoc />
    public virtual async Task<PagedList<SysNotice>> PageAsync(NoticePageInput input) =>
        await notices.AsQueryable()
            .WhereIF(!string.IsNullOrEmpty(input.Title), n => n.Title.Contains(input.Title!))
            .WhereIF(input.Type.HasValue, n => n.Type == input.Type!.Value)
            .OrderBy(n => n.CreateTime, OrderByType.Desc)
            .ToPagedListAsync(input.Current, input.Size);

    /// <inheritdoc />
    public virtual async Task DeleteAsync(long id)
    {
        var notice = await notices.GetByIdAsync(id);
        AdminException.ThrowIf(notice is null, ErrorCode.NoticeNotFound);
        await notices.DeleteAsync(id);
        // 已读回执行为无害孤儿,不清理:未读统计只看"活通知里没读过的",删掉的通知自然不计。
    }

    /// <inheritdoc />
    public virtual async Task<PagedList<NoticeMineItem>> PageMineAsync(NoticePageInput input)
    {
        var me = CurrentUserId;
        var visible = await VisibleToMeAsync(me);
        if (input.OnlyUnread == true)
            visible = FilterUnread(visible, me);

        var page = await visible
            .WhereIF(!string.IsNullOrEmpty(input.Title), n => n.Title.Contains(input.Title!))
            .WhereIF(input.Type.HasValue, n => n.Type == input.Type!.Value)
            .OrderByDescending(n => n.CreateTime)
            .OrderByDescending(n => n.Id)
            .ToPagedListAsync(input.Current, input.Size);

        HashSet<long> readSet = [];
        if (input.OnlyUnread != true && page.Items.Count > 0)
        {
            var pageIds = page.Items.Select(n => n.Id).ToList();
            readSet = [.. await reads.AsQueryable()
                .Where(r => r.UserId == me && pageIds.Contains(r.NoticeId))
                .Select(r => r.NoticeId).ToListAsync()];
        }

        return new PagedList<NoticeMineItem>
        {
            Current = page.Current,
            Size = page.Size,
            Total = page.Total,
            Items = page.Items.Select(n => new NoticeMineItem
            {
                Id = n.Id,
                Title = n.Title,
                Content = n.Content,
                Type = n.Type,
                PublishTime = n.CreateTime,
                IsRead = readSet.Contains(n.Id),
            }).ToList(),
        };
    }

    /// <inheritdoc />
    public virtual async Task<int> UnreadCountAsync()
    {
        var me = CurrentUserId;
        return await FilterUnread(await VisibleToMeAsync(me), me).CountAsync();
    }

    /// <inheritdoc />
    public virtual async Task MarkReadAsync(long noticeId)
    {
        var me = CurrentUserId;
        // 必须先确认这条对当前用户可见:否则任何人可对任意 Id 写已读回执(污染表 / 日后被定向到自己时已是「已读」)。
        var visible = await VisibleToMeAsync(me);
        AdminException.ThrowIf(
            !await visible.AnyAsync(n => n.Id == noticeId),
            ErrorCode.NoticeNotFound);
        await InsertReadIfAbsentAsync(me, noticeId);
    }

    /// <inheritdoc />
    public virtual async Task MarkAllReadAsync()
    {
        var me = CurrentUserId;
        var unread = FilterUnread(await VisibleToMeAsync(me), me);
        long? beforeId = null;
        while (true)
        {
            var ids = await unread.Clone()
                .WhereIF(beforeId.HasValue, n => n.Id < beforeId.GetValueOrDefault())
                .OrderByDescending(n => n.Id)
                .Select(n => n.Id)
                .Take(ReadBatchSize)
                .ToListAsync();
            if (ids.Count == 0)
                return;

            await InsertReadBatchAsync(me, ids);
            if (ids.Count < ReadBatchSize)
                return;
            beforeId = ids[^1];
        }
    }

    /// <summary>经仓储写入回执，一次写入有限条数以保留发号和审计填充。</summary>
    protected virtual async Task InsertReadBatchAsync(long userId, IReadOnlyList<long> noticeIds)
    {
        var rows = noticeIds.Select(id => new SysNoticeRead { UserId = userId, NoticeId = id }).ToList();
        try
        {
            await reads.InsertRangeAsync(rows);
        }
        catch (Exception ex) when (DatabaseExceptionClassifier.IsDuplicateKey(ex))
        {
            // 并发标记可能抢先写入同一回执。复核这一批，补齐仍未写入的项。
            foreach (var noticeId in noticeIds)
                await InsertReadIfAbsentAsync(userId, noticeId);
        }
    }

    /// <summary>已有回执时保持幂等。遇到唯一键冲突时，确认该用户的回执已写入后才忽略。</summary>
    protected virtual async Task InsertReadIfAbsentAsync(long userId, long noticeId)
    {
        Task<bool> HasReceiptAsync() =>
            reads.AsQueryable().AnyAsync(r => r.UserId == userId && r.NoticeId == noticeId);

        if (await HasReceiptAsync())
            return;

        try
        {
            await reads.InsertAsync(new SysNoticeRead { UserId = userId, NoticeId = noticeId });
        }
        catch (Exception ex) when (DatabaseExceptionClassifier.IsDuplicateKey(ex))
        {
            if (!await HasReceiptAsync())
                throw;
        }
    }
}
