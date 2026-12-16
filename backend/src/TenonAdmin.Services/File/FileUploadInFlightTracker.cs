using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using TenonAdmin.Core;

namespace TenonAdmin.Services;

/// <summary>
/// 进程内在途上传路径追踪器：按 <see cref="IFileStorage"/> 实例隔离（经 <see cref="ConditionalWeakTable{TKey, TValue}"/> 自动随存储实例回收）。
/// <para>解决“先过期、后落库”慢上传竞态：<c>FileService.PersistAsync</c> 在落盘前登记路径、在落库（或失败补偿删除）完成后释放；
/// <see cref="FileGcService.SweepOrphanFilesAsync"/> 按「先查在途 → 再查库」顺序判定，确保任何在途或刚落库的文件都不会被孤儿扫描误删。</para>
/// </summary>
internal sealed class FileUploadInFlightTracker
{
    private static readonly ConditionalWeakTable<IFileStorage, FileUploadInFlightTracker> Trackers = new();
    private readonly ConcurrentDictionary<string, int> _inFlight = new(StringComparer.Ordinal);

    /// <summary>取得与指定存储实例绑定的在途追踪器。</summary>
    public static FileUploadInFlightTracker ForStorage(IFileStorage storage) =>
        Trackers.GetOrCreateValue(storage);

    /// <summary>登记一条正在落盘/落库的相对路径，释放返回句柄时退出在途状态。</summary>
    public IDisposable Enter(string relativePath)
    {
        var key = Normalize(relativePath);
        _inFlight.AddOrUpdate(key, 1, static (_, count) => count + 1);
        return new Lease(this, key);
    }

    /// <summary>判断指定相对路径当前是否处于在途上传状态。</summary>
    public bool IsInFlight(string relativePath) =>
        _inFlight.TryGetValue(Normalize(relativePath), out var count) && count > 0;

    private void Exit(string key)
    {
        while (_inFlight.TryGetValue(key, out var current))
        {
            if (current <= 1)
            {
                if (_inFlight.TryRemove(new KeyValuePair<string, int>(key, current)))
                    return;
            }
            else if (_inFlight.TryUpdate(key, current - 1, current))
            {
                return;
            }
        }
    }

    internal static string Normalize(string relativePath) =>
        relativePath.Replace('\\', '/').TrimStart('/');

    private sealed class Lease(FileUploadInFlightTracker owner, string key) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                owner.Exit(key);
        }
    }
}
