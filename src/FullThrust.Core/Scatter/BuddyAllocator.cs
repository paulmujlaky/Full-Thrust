using System.Numerics;

namespace FullThrust.Core.Scatter;

// Power-of-two ranges within a fixed pool, split and merged in pairs; allocation free after construction.
public sealed class BuddyAllocator {

    private readonly int _minOrder;
    private readonly int _maxOrder;

    // Free lists per order, doubly linked through the first unit of each free block (in minimum-block units).
    private readonly int[] _heads;
    private readonly int[] _next;
    private readonly int[] _previous;
    private readonly sbyte[] _freeOrder;

    public BuddyAllocator(int capacityOrder, int minOrder) {

        if (minOrder < 0 || capacityOrder < minOrder || capacityOrder > 30) {

            throw new ArgumentOutOfRangeException(nameof(capacityOrder));

        }

        _minOrder = minOrder;
        _maxOrder = capacityOrder;

        var units = 1 << (capacityOrder - minOrder);

        _heads = new int[capacityOrder + 1];
        _next = new int[units];
        _previous = new int[units];
        _freeOrder = new sbyte[units];

        Array.Fill(_heads, -1);
        Array.Fill(_freeOrder, (sbyte)-1);

        Push(0, capacityOrder);

        Free = Capacity;

    }

    public int Capacity => 1 << _maxOrder;

    public int Free { get; private set; }

    // The order a request of this many items rounds up to.
    public int OrderFor(int count) {

        var order = count <= 1 ? 0 : 32 - BitOperations.LeadingZeroCount((uint)(count - 1));

        return Math.Max(order, _minOrder);

    }

    // Offset of a block of 2^order items, or -1 when no block that large is free.
    public int Allocate(int order) {

        if (order < _minOrder || order > _maxOrder) {

            return -1;

        }

        var found = order;

        while (found <= _maxOrder && _heads[found] < 0) {

            found++;

        }

        if (found > _maxOrder) {

            return -1;

        }

        var unit = _heads[found];

        Remove(unit, found);

        while (found > order) {

            found--;
            Push(unit + (1 << (found - _minOrder)), found);

        }

        Free -= 1 << order;

        return unit << _minOrder;

    }

    public void Release(int offset, int order) {

        var unit = offset >> _minOrder;

        Free += 1 << order;

        while (order < _maxOrder) {

            var buddy = unit ^ (1 << (order - _minOrder));

            if (_freeOrder[buddy] != order) {

                break;

            }

            Remove(buddy, order);
            unit = Math.Min(unit, buddy);
            order++;

        }

        Push(unit, order);

    }

    private void Push(int unit, int order) {

        var head = _heads[order];

        _next[unit] = head;
        _previous[unit] = -1;
        _freeOrder[unit] = (sbyte)order;

        if (head >= 0) {

            _previous[head] = unit;

        }

        _heads[order] = unit;

    }

    private void Remove(int unit, int order) {

        var next = _next[unit];
        var previous = _previous[unit];

        if (previous >= 0) {

            _next[previous] = next;

        } else {

            _heads[order] = next;

        }

        if (next >= 0) {

            _previous[next] = previous;

        }

        _freeOrder[unit] = -1;

    }

}
