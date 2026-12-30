using System.Collections;

namespace TenonAdmin.Tests;

/// <summary>
/// 供 OpenTelemetry <c>AddInMemoryExporter</c> 使用的线程安全收集器：
/// OpenTelemetry 的 Listener 为进程级共享，xUnit 并行测试或后台服务会并发向导出集合 <see cref="Add"/>，
/// 使用普通 <see cref="List{T}"/> 既可能损坏内部数组，也会在断言遍历时抛
/// <see cref="InvalidOperationException"/>（Collection was modified）。
/// 本实现写路径加锁、枚举返回独立快照，避免并发写与遍历冲突。
/// </summary>
internal sealed class InMemoryTelemetryCollection<T> : ICollection<T>
{
    private readonly Lock _gate = new();
    private readonly List<T> _items = [];

    public int Count
    {
        get
        {
            lock (_gate) return _items.Count;
        }
    }

    public bool IsReadOnly => false;

    public void Add(T item)
    {
        lock (_gate) _items.Add(item);
    }

    public void Clear()
    {
        lock (_gate) _items.Clear();
    }

    public bool Contains(T item)
    {
        lock (_gate) return _items.Contains(item);
    }

    public void CopyTo(T[] array, int arrayIndex)
    {
        lock (_gate) _items.CopyTo(array, arrayIndex);
    }

    public bool Remove(T item)
    {
        lock (_gate) return _items.Remove(item);
    }

    public IEnumerator<T> GetEnumerator()
    {
        T[] snapshot;
        lock (_gate) snapshot = [.. _items];
        return ((IEnumerable<T>)snapshot).GetEnumerator();
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
