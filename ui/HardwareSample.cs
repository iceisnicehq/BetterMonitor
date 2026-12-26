// TrafficMonitor V1.86 reports bytes, bytes per second, percentages, GHz
// and Celsius. The original taskbar/animation mapping is an unchanged prefix.
using System;
using System.Globalization;
using System.IO.MemoryMappedFiles;
using System.Threading;

namespace BetterMonitor
{
    internal sealed class HardwareSample
    {
        internal const int Offset = IconPublisher.MapSize;
        internal const int MapBytes = Offset + 128;
        // The native tray extension follows the original sensor block.
        internal const int TrayMapBytes = MapBytes + 12 + 128*2;
        internal static void SetCompactTray(MemoryMappedViewAccessor view, bool enabled)
        {
            if (view.Capacity >= TrayMapBytes) view.Write(MapBytes, enabled ? 1 : 0);
        }
        internal const int Up = 0, Down = 1, Cpu = 2, Ram = 3, Gpu = 4, CpuTemp = 5, GpuTemp = 6,
            DiskTemp = 7, BoardTemp = 8, Disk = 9, Frequency = 10, Sent = 11, Received = 12;
        private readonly double[] _values = new double[13];
        internal ulong Total, Available;
        internal int Sequence;
        internal double this[int index] { get { return _values[index]; } }

        internal static bool Fresh(MemoryMappedViewAccessor view, uint now)
        {
            if (view == null || view.Capacity < MapBytes) return false;
            uint stamp = view.ReadUInt32(Offset + 4);
            return view.ReadInt32(Offset) != 0 && unchecked(now - stamp) <= 15000;
        }

        internal static HardwareSample Read(MemoryMappedViewAccessor view, int previous)
        {
            if (view == null || view.Capacity < MapBytes) return null;
            int seq = view.ReadInt32(Offset);
            if (seq == 0 || seq == previous || (seq & 1) != 0) return null;
            Thread.MemoryBarrier();
            var value = new HardwareSample { Sequence = seq };
            view.ReadArray(Offset + 8,value._values,0,13);
            value.Total = view.ReadUInt64(Offset + 112); value.Available = view.ReadUInt64(Offset + 120);
            Thread.MemoryBarrier();
            return view.ReadInt32(Offset) == seq ? value : null;
        }

        internal static bool Percent(double value) { return value >= 0 && value <= 100; }
        internal static bool Temperature(double value) { return value > 0 && value <= 200; }
        internal static string Degrees(double value)
        {
            return Temperature(value) ? ((int)value).ToString(CultureInfo.CurrentCulture) + " °C" : "";
        }

        private static readonly string[] Units = { "B","KB","MB","GB","TB","PB" };
        internal static string Bytes(double value)
        {
            if (!(value >= 0) || Double.IsInfinity(value)) return "–";
            int unit = 0;
            while (value >= 1024 && unit < Units.Length - 1) { value /= 1024; ++unit; }
            return value.ToString(unit == 0 ? "0" : value >= 100 ? "0.#" : "0.##",CultureInfo.CurrentCulture) + " " + Units[unit];
        }

        internal string Memory()
        {
            if (Total == 0 || Available > Total) return "";
            double factor = Total >= 1073741824 ? 1073741824d : 1048576d;
            return ((Total-Available)/factor).ToString("0.##",CultureInfo.CurrentCulture) + " / " +
                (Total/factor).ToString("0.##",CultureInfo.CurrentCulture) + (factor > 1048576 ? " GB" : " MB");
        }
    }
}
