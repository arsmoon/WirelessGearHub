using System;
using System.Collections.Generic;

namespace WirelessGearHub.Services;

public sealed class BatteryStabilizer
{
    private sealed class Entry
    {
        public int Committed;
        public int Pending;
        public int PendingCount;
        public string PendingSource = string.Empty;
        public string Source = string.Empty;
    }

    private readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);

    public bool IsPinnedSource(string slotKey, string source)
    {
        if (!string.IsNullOrEmpty(source) && _entries.TryGetValue(slotKey, out var entry))
            return string.Equals(entry.Source, source, StringComparison.OrdinalIgnoreCase);
        return false;
    }

    public int? Stabilize(string slotKey, int? raw, string source, bool enabled, bool freshConnection = false)
    {
        if (!raw.HasValue) return null;
        int clamped = Math.Clamp(raw.Value, 0, 100);
        string src = source ?? string.Empty;

        if (freshConnection || !enabled || !_entries.TryGetValue(slotKey, out var entry))
        {
            _entries[slotKey] = new Entry { Committed = clamped, Source = src };
            return clamped;
        }

        if (Math.Abs(clamped - entry.Committed) <= 2)
        {
            entry.Committed = clamped;
            entry.Source = src;
            entry.PendingCount = 0;
            return entry.Committed;
        }

        if (entry.PendingCount > 0 && Math.Abs(clamped - entry.Pending) <= 1 &&
            string.Equals(src, entry.PendingSource, StringComparison.OrdinalIgnoreCase))
        {
            entry.PendingCount++;
            if (entry.PendingCount >= 2)
            {
                entry.Committed = clamped;
                entry.Source = src;
                entry.PendingCount = 0;
                return entry.Committed;
            }
        }
        else
        {
            entry.Pending = clamped;
            entry.PendingSource = src;
            entry.PendingCount = 1;
        }

        return entry.Committed;
    }

    public void Clear() => _entries.Clear();
}
