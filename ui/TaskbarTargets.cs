using System;
using System.Drawing;
using System.IO.MemoryMappedFiles;
using System.Threading;

namespace BetterMonitor
{
    // One entry for each native ItemKind. The original two-rectangle header
    // remains readable when a newer companion runs with an older DLL.
    internal struct TaskbarTarget
    {
        internal Rectangle Bounds;
        internal int CenterX, RingMetrics;
        internal uint Age;
        internal bool Valid { get { return !Bounds.IsEmpty; } }
        internal bool Fresh { get { return Valid && Age <= 1200; } }
    }

    internal sealed class TaskbarTargets
    {
        internal const int Quota = 0, Active = 1, Status = 2, Count = 3;
        private const int Start = HardwareSample.TrayMapBytes, RowBytes = 32;
        internal const int MapBytes = Start + Count * RowBytes + 4;
        private readonly TaskbarTarget[] _items = new TaskbarTarget[Count];
        private int _clicked = -1;
        internal TaskbarTarget this[int kind] { get { return _items[kind]; } }

        internal bool Refresh(MemoryMappedViewAccessor view, uint now)
        {
            bool extended = view.Capacity >= MapBytes;
            _clicked = extended ? view.ReadInt32(MapBytes - 4) : -1;
            bool any = false;
            for (int kind = 0; kind < _items.Length; ++kind) {
                _items[kind] = Read(view, kind, now, extended);
                any |= _items[kind].Fresh;
            }
            return any;
        }

        private static TaskbarTarget Read(MemoryMappedViewAccessor view, int kind, uint now, bool extended)
        {
            if (!extended && kind == Status) return new TaskbarTarget();
            int offset = extended ? Start + kind * RowBytes : (kind == Quota ? 32 : 64);
            int guard = offset + (extended ? 28 : 16);
            int before = view.ReadInt32(guard);
            if (before == 0 || (extended && (before & 1) != 0)) return new TaskbarTarget();
            Thread.MemoryBarrier();
            Rectangle bounds = Rectangle.FromLTRB(view.ReadInt32(offset),view.ReadInt32(offset+4),
                                                  view.ReadInt32(offset+8),view.ReadInt32(offset+12));
            uint tick = unchecked((uint)view.ReadInt32(offset+16));
            int center = extended ? view.ReadInt32(offset+20) : (kind == Quota ? view.ReadInt32(60) : 0);
            int metrics = extended ? view.ReadInt32(offset+24) : (kind == Quota ? view.ReadInt32(84) : 0);
            Thread.MemoryBarrier();
            if (before != view.ReadInt32(guard) || bounds.Width < 1 || bounds.Height < 1 ||
                bounds.Width > 2000 || bounds.Height > 300) return new TaskbarTarget();
            // The producer can draw between the poll's clock sample and the read.
            int age = unchecked((int)(now - tick));
            return new TaskbarTarget { Bounds = bounds, CenterX = center, RingMetrics = metrics,
                Age = age < 0 && age >= -100 ? 0u : unchecked(now - tick) };
        }

        internal TaskbarTarget Hit(int x, int y)
        {
            TaskbarTarget best = new TaskbarTarget();
            foreach (var item in _items)
                if (item.Fresh && item.Bounds.Contains(x, y) && (!best.Valid || item.Age < best.Age)) best = item;
            return best;
        }

        internal TaskbarTarget Anchor(bool click)
        {
            if (click && _clicked >= 0 && _clicked < _items.Length && _items[_clicked].Valid)
                return _items[_clicked];
            if (_items[Status].Fresh) return _items[Status];
            if (_items[Quota].Fresh) return _items[Quota];
            if (_items[Active].Fresh) return _items[Active];
            TaskbarTarget last = new TaskbarTarget();
            foreach (var item in _items)
                if (item.Valid && (!last.Valid || item.Age < last.Age)) last = item;
            return last;
        }
    }
}
