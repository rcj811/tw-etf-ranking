using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace TwEtf.Core;

/// <summary>
/// 記錄看過的每一檔 ETF（首次出現日、最後出現日），每次更新後比對，
/// 找出新上市（新增）與下市／消失（刪除）的 ETF。
/// </summary>
public class EtfRegistry
{
    public class Entry
    {
        public string Code { get; set; } = "";
        public string Name { get; set; } = "";
        public DateTime FirstSeen { get; set; }
        public DateTime LastSeen { get; set; }
        public bool Initial { get; set; }   // 第一次建立名冊時就存在（不算新增）
    }

    readonly string file;
    public Dictionary<string, Entry> Items { get; private set; } = new(StringComparer.OrdinalIgnoreCase);

    public EtfRegistry(string file)
    {
        this.file = file;
        try { if (File.Exists(file)) Items = (JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(file)) ?? new()).ToDictionary(e => e.Code, StringComparer.OrdinalIgnoreCase); } catch { }
    }

    /// <summary>以最新清單更新名冊；回傳本次新出現與消失的 ETF</summary>
    public (List<Entry> Added, List<Entry> Removed) Update(IEnumerable<EtfInfo> current, DateTime today)
    {
        bool first = Items.Count == 0;
        var cur = current.ToList();
        var added = new List<Entry>();
        foreach (var e in cur)
        {
            if (!Items.TryGetValue(e.Code, out var x))
            {
                x = Items[e.Code] = new Entry { Code = e.Code, Name = e.Name, FirstSeen = today, LastSeen = today, Initial = first };
                if (!first) added.Add(x);
            }
            else { x.LastSeen = today; x.Name = e.Name; }
        }
        var codes = new HashSet<string>(cur.Select(e => e.Code), StringComparer.OrdinalIgnoreCase);
        var removed = Items.Values.Where(x => !codes.Contains(x.Code) && x.LastSeen >= today.AddDays(-1) && x.LastSeen < today).ToList();
        Save();
        return (added, removed);
    }

    /// <summary>近 N 天新增（不含建立名冊當下就有的）</summary>
    public List<Entry> RecentlyAdded(DateTime today, int days) =>
        Items.Values.Where(x => !x.Initial && x.FirstSeen >= today.AddDays(-days)).OrderByDescending(x => x.FirstSeen).ToList();

    /// <summary>近 N 天消失（下市、清算或暫時抓不到）</summary>
    public List<Entry> RecentlyRemoved(DateTime today, int days) =>
        Items.Count == 0 ? new() : Items.Values.Where(x => x.LastSeen < LastUpdate && x.LastSeen >= today.AddDays(-days)).OrderByDescending(x => x.LastSeen).ToList();

    /// <summary>最近一次更新名冊的日期</summary>
    public DateTime LastUpdate => Items.Count == 0 ? DateTime.MinValue : Items.Values.Max(x => x.LastSeen);

    void Save()
    {
        try { File.WriteAllText(file, JsonSerializer.Serialize(Items.Values.OrderBy(x => x.Code).ToList())); } catch { }
    }
}
