using System.Text.Json;
using System.Text.RegularExpressions;
using AssetsTools.NET;
using AssetsTools.NET.Extra;

namespace TinyRoguesEditor;

/// <summary>One change the user saved, described so it can be found again after a game update.</summary>
public class SavedChange
{
    public string Item { get; set; } = "";        // name shown in the editor (for people reading the file)
    public string File { get; set; } = "";
    public long PathId { get; set; }
    public string Class { get; set; } = "";
    public string Name { get; set; } = "";
    public int Nth { get; set; }                   // which one, if several objects share Class + Name
    public string Path { get; set; } = "";
    public string Value { get; set; } = "";
    public string Original { get; set; } = "";
    // For picked items (starting weapon, skill...): what was picked, found again by name.
    public string? LinkClass { get; set; }
    public string? LinkName { get; set; }
    public int LinkNth { get; set; }
}

public class MyChangesFile
{
    public int Version { get; set; } = 1;
    public string Note { get; set; } = "Your Tiny Rogues Editor changes. The editor puts these back after game updates.";
    public List<SavedChange> Changes { get; set; } = new();
    /// <summary>Size and date of the game files as the editor last left them; a difference means Steam replaced them.</summary>
    public Dictionary<string, string> GameFiles { get; set; } = new();
}

public enum GameFilesState { Unchanged, FirstTime, Replaced }

public partial class GameData
{
    public static string SettingsFolder => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TinyRoguesEditor");
    public string MyChangesPath { get; set; } = System.IO.Path.Combine(SettingsFolder, "my-changes.json");

    MyChangesFile? myChanges;
    public MyChangesFile MyChanges => myChanges ??= ReadMyChanges();

    static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    MyChangesFile ReadMyChanges()
    {
        try
        {
            if (System.IO.File.Exists(MyChangesPath))
                return JsonSerializer.Deserialize<MyChangesFile>(System.IO.File.ReadAllText(MyChangesPath)) ?? new();
        }
        catch
        {
            // A damaged list is kept aside rather than overwritten.
            try { System.IO.File.Copy(MyChangesPath, MyChangesPath + ".damaged", true); } catch { }
        }
        return new();
    }

    void WriteMyChanges()
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(MyChangesPath)!);
        string tmp = MyChangesPath + ".tmp";
        System.IO.File.WriteAllText(tmp, JsonSerializer.Serialize(MyChanges, JsonOpts));
        System.IO.File.Move(tmp, MyChangesPath, true);
    }

    /// <summary>Keeps a dated copy of the list before it is cleared.</summary>
    void ArchiveMyChanges(string why)
    {
        if (MyChanges.Changes.Count == 0 || !System.IO.File.Exists(MyChangesPath)) return;
        try
        {
            string name = $"my-changes ({why} {DateTime.Now:yyyy-MM-dd HH-mm}).json";
            System.IO.File.Copy(MyChangesPath, System.IO.Path.Combine(System.IO.Path.GetDirectoryName(MyChangesPath)!, name), true);
        }
        catch { }
    }

    Dictionary<string, string> CurrentFingerprints()
    {
        var d = new Dictionary<string, string>();
        foreach (var name in FilesToLoad.Append(CodeFileName))
        {
            var fi = new FileInfo(GamePathFor(name));
            if (fi.Exists) d[name] = $"{fi.Length}|{fi.LastWriteTimeUtc.Ticks}";
        }
        return d;
    }

    void RememberGameFiles()
    {
        MyChanges.GameFiles = CurrentFingerprints();
        WriteMyChanges();
    }

    // ---------------------------------------------------------------- finding objects again

    readonly Dictionary<(string file, string cls), List<(Entry e, string name)>> sameKindCache = new();

    string SignatureName(Entry e)
    {
        try
        {
            var bf = Peek(e);
            var n = Str(bf, "m_Name");
            return n.Length > 0 ? n : GameObjectName(e, bf);
        }
        catch { return ""; }
    }

    List<(Entry e, string name)> SameKind(LoadedFile lf, string cls)
    {
        if (sameKindCache.TryGetValue((lf.FileName, cls), out var l)) return l;
        l = lf.ByPathId.Values.Where(x => x.FullClass == cls).OrderBy(x => x.Info.PathId)
            .Select(x => (x, SignatureName(x))).ToList();
        return sameKindCache[(lf.FileName, cls)] = l;
    }

    (string cls, string name, int nth) Signature(Entry e)
    {
        if (e.File.FileName == CodeFileName) return (e.FullClass, "", 0);
        var list = SameKind(e.File, e.FullClass);
        string name = list.FirstOrDefault(x => x.e == e).name ?? "";
        int nth = list.Where(x => x.name == name).Select(x => x.e).ToList().IndexOf(e);
        return (e.FullClass, name, Math.Max(nth, 0));
    }

    Entry? Locate(string file, long pathId, string cls, string name, int nth)
    {
        var lf = Files.FirstOrDefault(f => f.FileName == file);
        if (lf == null) return null;
        var matches = SameKind(lf, cls).Where(x => x.name == name).Select(x => x.e).ToList();
        if (lf.ByPathId.TryGetValue(pathId, out var same) && matches.Contains(same)) return same;
        if (matches.Count == 0) return null;
        return nth < matches.Count ? matches[nth] : matches.Count == 1 ? matches[0] : null;
    }

    /// <summary>Finds a value inside an object from a path like "stats.damage[2].amount".</summary>
    static AssetTypeValueField? Resolve(AssetTypeValueField root, string path)
    {
        var cur = root;
        foreach (var seg in path.Split('.'))
        {
            var m = Regex.Match(seg, @"^(.*?)((?:\[\d+\])*)$");
            cur = cur[m.Groups[1].Value];
            if (cur == null || cur.IsDummy) return null;
            foreach (Match im in Regex.Matches(m.Groups[2].Value, @"\[(\d+)\]"))
            {
                int i = int.Parse(im.Groups[1].Value);
                var arr = cur["Array"];
                var kids = !arr.IsDummy ? arr.Children : cur.TemplateField.IsArray ? cur.Children : null;
                if (kids == null || i >= kids.Count) return null;
                cur = kids[i];
            }
        }
        return cur;
    }

    // ---------------------------------------------------------------- keeping the list up to date

    void Remember(Entry e, string path, string original, string value)
    {
        var list = MyChanges.Changes;
        var old = list.FirstOrDefault(c => c.File == e.File.FileName && c.PathId == e.Info.PathId && c.Path == path);
        string? oldItem = null;
        if (old != null) { original = old.Original; oldItem = old.Item; list.Remove(old); }
        if (value == original) return; // changed back to how the game had it

        var (cls, name, nth) = Signature(e);
        var c = new SavedChange
        {
            Item = oldItem ?? (e.Display.Length > 0 ? e.Display : name), File = e.File.FileName, PathId = e.Info.PathId,
            Class = cls, Name = name, Nth = nth, Path = path, Value = value, Original = original
        };
        if (path.EndsWith("m_PathID") && long.TryParse(value, out var target) && target != 0 &&
            e.File.ByPathId.TryGetValue(target, out var te))
        {
            var ts = Signature(te);
            (c.LinkClass, c.LinkName, c.LinkNth) = ts;
        }
        list.Add(c);
    }

    /// <summary>Called by Save before the files are written: adds the unsaved changes to the list.</summary>
    void RememberUnsaved()
    {
        foreach (var ((key, path), original) in Changes)
        {
            if (key.Item1 == CodeFileName)
            {
                var cv = CodeValueAt(path);
                if (cv != null && masteryEntry != null) Remember(masteryEntry, path, original, ValueText(cv.Field));
                continue;
            }
            var lf = Files.First(f => f.FileName == key.Item1);
            var e = lf.ByPathId[key.Item2];
            var f = Resolve(fieldCache[key], path);
            if (f?.Value == null) continue;
            Remember(e, path, original, ValueText(f));
        }
    }

    // ---------------------------------------------------------------- after a game update

    /// <summary>
    /// Compares the game files with how the editor last left them. If Steam replaced them (a game update or
    /// "verify files"), the old backup is replaced with a copy of the new original files.
    /// </summary>
    public GameFilesState CheckGameFiles(Action<string> progress)
    {
        var now = CurrentFingerprints();
        if (MyChanges.GameFiles.Count == 0)
        {
            // First time with this version of the editor: changes saved earlier are only in the game files.
            if (MyChanges.Changes.Count == 0 && HasBackup)
            {
                progress("Making a list of the changes you saved before...");
                try { ImportFromBackup(); } catch { }
            }
            RememberGameFiles();
            return GameFilesState.FirstTime;
        }
        // Only files Steam actually replaced count (a game update may replace just some of them).
        // Files the list didn't know yet (added in a newer editor version) are simply remembered.
        var replaced = now.Where(kv => MyChanges.GameFiles.TryGetValue(kv.Key, out var v) && v != kv.Value)
                          .Select(kv => kv.Key).ToList();
        if (replaced.Count == 0)
        {
            if (now.Keys.Any(k => !MyChanges.GameFiles.ContainsKey(k))) RememberGameFiles();
            return GameFilesState.Unchanged;
        }

        // Those files are fresh from Steam: they are the new originals.
        foreach (var name in replaced)
        {
            string b = System.IO.Path.Combine(BackupFolder, name);
            if (!System.IO.File.Exists(b)) continue;
            progress($"Backing up the new {name}...");
            System.IO.File.Copy(GamePathFor(name), b, true);
        }
        if (!MyChanges.Changes.Any(c => replaced.Contains(c.File))) { RememberGameFiles(); return GameFilesState.Unchanged; }
        return GameFilesState.Replaced;
    }

    /// <summary>Forgets the saved list (a copy is kept next to it) and accepts the game files as they are.</summary>
    public void ForgetMyChanges(string why)
    {
        ArchiveMyChanges(why);
        MyChanges.Changes.Clear();
        RememberGameFiles();
    }

    /// <summary>Puts every change from the list back into the game. Returns a short report.</summary>
    public string ReapplyMyChanges(Action<string> progress)
    {
        progress("Putting your changes back...");
        var failed = new List<string>();
        int ok = 0;
        foreach (var c in MyChanges.Changes.ToList())
        {
            string what = $"{c.Item}: {Pretty.Words(c.Path.Split('.').Last(p => p != "m_PathID"))}";
            Entry? e;
            AssetTypeValueField? f;
            CodeValue? cv = null;
            if (c.File == CodeFileName)
            {
                what = $"Mastery: {Pretty.Words(c.Path)}";
                cv = CodeValueAt(c.Path);
                e = cv == null ? null : masteryEntry;
                f = cv?.Field;
            }
            else
            {
                e = Locate(c.File, c.PathId, c.Class, c.Name, c.Nth);
                f = e == null ? null : Resolve(GetFields(e), c.Path);
            }
            if (e == null || f?.Value == null) { failed.Add(what + " (no longer in the game)"); continue; }

            string value = c.Value;
            if (c.LinkClass != null)
            {
                var t = Locate(c.File, long.TryParse(c.Value, out var tp) ? tp : 0, c.LinkClass, c.LinkName ?? "", c.LinkNth);
                if (t == null) { failed.Add(what + $" ({c.LinkName} is no longer in the game)"); continue; }
                value = t.Info.PathId.ToString();
            }

            string before = ValueText(f);
            c.PathId = e.Info.PathId;
            if (before == value) { ok++; continue; }
            var err = SetValue(new Row { Owner = e, Field = f, Path = c.Path, Min = cv?.Min, Max = cv?.Max }, value);
            if (err != null) { failed.Add($"{what} ({err})"); continue; }
            c.Original = before; // the updated game's own value
            c.Value = value;
            ok++;
        }

        if (Changes.Count > 0) Save(progress);
        else RememberGameFiles();
        string report = $"Put back {ok} of your {ok + failed.Count} changes.";
        if (failed.Count > 0)
        {
            report += "\n\nThese could not be put back because the game changed:\n• " +
                      string.Join("\n• ", failed.Take(15)) + (failed.Count > 15 ? $"\n• ...and {failed.Count - 15} more" : "");
        }
        return report;
    }

    // ---------------------------------------------------------------- changes saved before the list existed

    /// <summary>Compares the backup (original game files) with the current files and lists every difference.</summary>
    int ImportFromBackup()
    {
        int found = 0;
        foreach (var lf in Files)
        {
            string bpath = System.IO.Path.Combine(BackupFolder, lf.FileName);
            if (!System.IO.File.Exists(bpath)) continue;
            // Read on its own (not through the loader, which would mix it up with the current file of the same name).
            using var stream = System.IO.File.OpenRead(bpath);
            var old = new AssetsFile();
            old.Read(new AssetsFileReader(stream));
            try
            {
                var cur = lf.Inst.file;
                var differing = new List<(Entry e, AssetFileInfo oldInfo)>();
                foreach (var e in lf.ByPathId.Values)
                {
                    var oi = old.GetAssetInfo(e.Info.PathId);
                    if (oi == null) return 0; // backup is from a different game version
                    if (!SameBytes(cur, e.Info, old, oi)) differing.Add((e, oi));
                }
                if (differing.Count > 2000) return 0; // too different to be edits: a different game version

                foreach (var (e, oi) in differing)
                {
                    var diffs = new List<(string path, string original, string value)>();
                    var template = am.GetTemplateBaseField(lf.Inst, e.Info);
                    var origFields = template.MakeValue(old.Reader, oi.GetAbsoluteByteOffset(old));
                    Walk(am.GetBaseField(lf.Inst, e.Info), origFields, "", diffs);
                    foreach (var (path, original, value) in diffs) { Remember(e, path, original, value); found++; }
                }
            }
            finally { old.Close(); }
        }
        return found;
    }

    static bool SameBytes(AssetsFile a, AssetFileInfo ai, AssetsFile b, AssetFileInfo bi)
    {
        if (ai.ByteSize != bi.ByteSize) return false;
        lock (a.Reader) lock (b.Reader)
        {
            a.Reader.Position = ai.GetAbsoluteByteOffset(a);
            var x = a.Reader.ReadBytes((int)ai.ByteSize);
            b.Reader.Position = bi.GetAbsoluteByteOffset(b);
            var y = b.Reader.ReadBytes((int)bi.ByteSize);
            return x.AsSpan().SequenceEqual(y);
        }
    }

    static void Walk(AssetTypeValueField now, AssetTypeValueField orig, string path, List<(string, string, string)> diffs)
    {
        if (orig == null || orig.IsDummy) return;
        var vt = now.Value?.ValueType;
        if (vt == AssetValueType.ByteArray) return;
        if (now.Value != null && (now.Children.Count == 0 || vt == AssetValueType.String))
        {
            if (orig.Value == null || orig.Value.ValueType != vt) return;
            string a = ValueText(now), b = ValueText(orig);
            if (a != b && path.Length > 0) diffs.Add((path, b, a));
            return;
        }
        var arr = now["Array"];
        if (!arr.IsDummy || now.TemplateField.IsArray)
        {
            var kidsNow = !arr.IsDummy ? arr.Children : now.Children;
            var oarr = orig["Array"];
            var kidsOrig = !oarr.IsDummy ? oarr.Children : orig.Children;
            for (int i = 0; i < Math.Min(kidsNow.Count, kidsOrig.Count); i++)
                Walk(kidsNow[i], kidsOrig[i], $"{path}[{i}]", diffs);
            return;
        }
        foreach (var child in now.Children)
            Walk(child, orig[child.FieldName], path.Length == 0 ? child.FieldName : $"{path}.{child.FieldName}", diffs);
    }
}
