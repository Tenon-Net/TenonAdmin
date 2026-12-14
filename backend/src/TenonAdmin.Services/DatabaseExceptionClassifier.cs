namespace TenonAdmin.Services;

/// <summary>跨数据库驱动识别唯一键冲突和取消。取消优先于冲突。</summary>
internal static class DatabaseExceptionClassifier
{
    /// <summary>只按驱动结构化错误码识别主键或唯一约束冲突。</summary>
    public static bool IsDuplicateKey(Exception ex)
    {
        if (IsCancellation(ex))
            return false;
        for (var e = ex; e is not null; e = e.InnerException)
        {
            switch (e)
            {
                case MySqlConnector.MySqlException my when my.Number == 1062:
                case Npgsql.PostgresException pg when pg.SqlState == "23505":
                case Microsoft.Data.SqlClient.SqlException ms when ms.Number is 2627 or 2601:
                case Microsoft.Data.Sqlite.SqliteException lite when lite.SqliteExtendedErrorCode is 1555 or 2067:
                    return true;
            }
        }
        return false;
    }

    /// <summary>检查异常链与聚合异常的全部分支，取消后由调用方原样抛出。</summary>
    public static bool IsCancellation(Exception ex)
    {
        // 遍历完整结构:InnerException 链 + AggregateException 的全部分支(不只首个)。
        // 用引用去重防环,并限制节点数防止病态深度。
        const int maxNodes = 256;
        var seen = new HashSet<Exception>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<Exception>();
        pending.Push(ex);
        while (pending.Count > 0 && seen.Count < maxNodes)
        {
            var e = pending.Pop();
            if (!seen.Add(e))
                continue;
            if (e is OperationCanceledException)
                return true;
            if (e is AggregateException agg)
            {
                foreach (var inner in agg.InnerExceptions)
                    if (inner is not null) pending.Push(inner);
            }
            else if (e.InnerException is { } next)
            {
                pending.Push(next);
            }
        }
        return false;
    }
}
