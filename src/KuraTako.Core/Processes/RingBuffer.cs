namespace KuraTako.Core.Processes;

/// <summary>Fixed-capacity FIFO that overwrites its oldest element. Not thread-safe.</summary>
public sealed class RingBuffer<T>
{
    private readonly T[] _items;
    private int _head;

    public RingBuffer(int capacity)
    {
        Capacity = Math.Max(1, capacity);
        _items = new T[Capacity];
    }

    public int Capacity { get; }
    public int Count { get; private set; }

    public void Add(T item)
    {
        if (Count < Capacity)
        {
            _items[(_head + Count) % Capacity] = item;
            Count++;
        }
        else
        {
            _items[_head] = item;
            _head = (_head + 1) % Capacity;
        }
    }

    public void AddRange(IEnumerable<T> items)
    {
        foreach (var item in items) Add(item);
    }

    public void Clear()
    {
        Array.Clear(_items);
        _head = 0;
        Count = 0;
    }

    public List<T> ToList()
    {
        var list = new List<T>(Count);
        for (var i = 0; i < Count; i++) list.Add(_items[(_head + i) % Capacity]);
        return list;
    }
}
