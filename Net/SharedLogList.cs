using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MultipleHornetsMod.Core;

namespace MultipleHornetsMod.Net;

/// <summary>
/// Remembers on disk which session logs were shared with which host, and up to where. An open entry (end -1) belongs to
/// a session that still runs or crashed: all of that log is for the host.
/// </summary>
internal sealed class SharedLogList
{
    private readonly string _path;
    private readonly List<(string Name, string Host, long End)> _entries = new();

    public SharedLogList(string path)
    {
        _path = path;
        try
        {
            if (!File.Exists(path)) return;
            foreach (var line in File.ReadAllLines(path))
            {
                var parts = line.Split('|');
                if (parts.Length == 3 && LogShare.IsLogName(parts[0]) && long.TryParse(parts[2], out var end)) _entries.Add((parts[0], parts[1], end));
            }
        }
        catch (Exception e)
        {
            Log.Warn($"Could not read the list of shared logs: {e.Message}");
        }
    }

    public IEnumerable<string> Names => _entries.Select(entry => entry.Name).Distinct();

    public bool TryGetEnd(string name, string host, out long end)
    {
        var index = _entries.FindIndex(entry => entry.Name == name && entry.Host == host);
        end = index < 0 ? 0 : _entries[index].End;
        return index >= 0;
    }

    public void Open(string name, string host)
    {
        if (TryGetEnd(name, host, out var end) && end < 0) return;
        _entries.RemoveAll(entry => entry.Name == name && entry.Host == host);
        _entries.Add((name, host, -1));
        Save();
    }

    public void Close(string name, long end)
    {
        for (var i = 0; i < _entries.Count; i++)
        {
            if (_entries[i].Name == name && _entries[i].End < 0) _entries[i] = (name, _entries[i].Host, end);
        }

        Save();
    }

    public void Remove(string name, string host)
    {
        if (_entries.RemoveAll(entry => entry.Name == name && entry.Host == host) > 0) Save();
    }

    private void Save()
    {
        try
        {
            File.WriteAllLines(_path, _entries.Select(entry => $"{entry.Name}|{entry.Host}|{entry.End}"));
        }
        catch (Exception e)
        {
            Log.Warn($"Could not save the list of shared logs: {e.Message}");
        }
    }
}
