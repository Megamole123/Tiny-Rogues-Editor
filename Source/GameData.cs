using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using AssetsTools.NET;
using AssetsTools.NET.Cpp2IL;
using AssetsTools.NET.Extra;
using LibCpp2IL.Metadata;
using LibCpp2IL.Reflection;

namespace TinyRoguesEditor;

/// <summary>One of the game's data files that the editor reads and can save.</summary>
public class LoadedFile
{
    public string FileName = "";
    public string FullPath = "";
    public AssetsFileInstance Inst = null!;
    public Dictionary<int, AssetTypeReference> Scripts = new();
    public Dictionary<long, Entry> ByPathId = new();
}

/// <summary>One editable object in the game (an enemy, a weapon, an effect...).</summary>
public class Entry
{
    public LoadedFile File = null!;
    public AssetFileInfo Info = null!;
    public string FullClass = "";
    public string ShortClass = "";
    public string Display = "";
    public override string ToString() => Display;
    public (string, long) Key => (File.FileName, Info.PathId);
}

public enum RowKind { Header, Number, Decimal, Bool, Text, Choice, Flags, Link }

/// <summary>One line in the settings table.</summary>
public class Row
{
    public RowKind Kind;
    public string Label = "";
    public string Path = "";
    public Entry Owner = null!;
    public AssetTypeValueField? Field;
    public EnumInfo? Enum;
    public string Note = "";
    /// <summary>For Link rows: the things that can be picked (name, id).</summary>
    public List<(string Name, long Id)>? Choices;
    /// <summary>Optional limits for whole numbers.</summary>
    public long? Min, Max;
    /// <summary>For settings that change several other values at once (e.g. an XP multiplier).</summary>
    public Func<string, string?>? CustomSet;
    /// <summary>Redraw the whole table after a change (other values or notes depend on this one).</summary>
    public bool RedrawAfterChange;

    public string ChoiceName(long id)
    {
        foreach (var (n, i) in Choices!) if (i == id) return n;
        return id == 0 ? "(none)" : $"Unknown (#{id})";
    }
}

public class EnumInfo
{
    public List<(string Name, long Value)> Values = new();
    public bool IsFlags;

    public string NameOf(long v)
    {
        foreach (var (n, val) in Values) if (val == v) return n;
        return $"Unknown (#{v})";
    }

    public string DescribeFlags(long v)
    {
        if (v == 0) return Values.FirstOrDefault(x => x.Value == 0).Name ?? "None";
        var parts = Values.Where(x => x.Value != 0 && (v & x.Value) == x.Value).Select(x => Pretty.Words(x.Name)).ToList();
        return parts.Count == 0 ? "" : string.Join(" + ", parts);
    }
}

public class Category
{
    public string Name = "";
    public string Help = "";
    public List<Entry> Entries = new();
    public override string ToString() => $"{Name}  ({Entries.Count})";
}

public static class Pretty
{
    public static string Words(string s)
    {
        if (string.IsNullOrEmpty(s)) return s;
        if (s.StartsWith("m_")) s = s[2..];
        s = s.Replace('_', ' ');
        s = Regex.Replace(s, "(?<=[a-z0-9])(?=[A-Z])", " ");
        s = Regex.Replace(s, "(?<=[A-Za-z])(?=[0-9])", " ");
        s = Regex.Replace(s, @"\s+", " ").Trim();
        return s.Length > 0 ? char.ToUpper(s[0]) + s[1..] : s;
    }
}

public partial class GameData
{
    public static readonly string[] FilesToLoad = { "resources.assets", "sharedassets0.assets", "sharedassets2.assets" };
    public const string BackupFolderName = "Tiny Rogues Editor Backup";

    public string GameFolder { get; }
    public string DataFolder => Path.Combine(GameFolder, "Tiny Rogues_Data");
    public string BackupFolder => Path.Combine(DataFolder, BackupFolderName);

    readonly AssetsManager am = new();
    bool generatorReady;
    public List<LoadedFile> Files = new();
    public List<Category> Categories = new();

    // Objects being edited (kept in memory until saved or undone).
    readonly Dictionary<(string, long), AssetTypeValueField> fieldCache = new();
    // Edited values: (object, path) -> original text.
    public readonly Dictionary<((string, long), string), string> Changes = new();
    readonly HashSet<(string, long)> dirtyObjects = new();

    public GameData(string gameFolder) { GameFolder = gameFolder; }

    // ---------------------------------------------------------------- loading

    public void Load(Action<string> progress)
    {
        if (!generatorReady)
        {
            progress("Reading game code (this takes a few seconds)...");
            string tpk = Path.Combine(AppContext.BaseDirectory, "classdata.tpk");
            am.LoadClassPackage(tpk);
            am.UseTemplateFieldCache = true;
            am.UseMonoTemplateFieldCache = true;
            var found = FindCpp2IlFiles.Find(DataFolder);
            if (!found.success) throw new Exception("Could not find the game's code files (GameAssembly.dll / global-metadata.dat).");
            asmPath = found.asmPath;
            am.MonoTempGenerator = new Cpp2IlTempGenerator(found.metaPath, found.asmPath);
        }

        Files.Clear();
        sameKindCache.Clear();
        foreach (var name in FilesToLoad)
        {
            string p = Path.Combine(DataFolder, name);
            if (!System.IO.File.Exists(p)) continue;
            progress($"Opening {name}...");
            var inst = am.LoadAssetsFile(p, true);
            if (!generatorReady)
            {
                am.LoadClassDatabaseFromPackage(inst.file.Metadata.UnityVersion);
            }
            var lf = new LoadedFile { FileName = name, FullPath = p, Inst = inst };
            lf.Scripts = AssetHelper.GetAssetsFileScriptInfos(am, inst);
            foreach (var info in inst.file.GetAssetsOfType(AssetClassID.MonoBehaviour))
            {
                var e = new Entry { File = lf, Info = info };
                ushort idx = info.GetScriptIndex(inst.file);
                if (idx != 0xffff && lf.Scripts.TryGetValue(idx, out var r))
                {
                    e.ShortClass = r.ClassName;
                    e.FullClass = string.IsNullOrEmpty(r.Namespace) ? r.ClassName : r.Namespace + "." + r.ClassName;
                }
                lf.ByPathId[info.PathId] = e;
            }
            Files.Add(lf);
            if (!generatorReady)
            {
                // The first read builds the code-based field lists; do it now so later reads are fast.
                var first = lf.ByPathId.Values.FirstOrDefault();
                if (first != null) GetFields(first);
                generatorReady = true;
            }
        }

        progress("Sorting everything into categories...");
        BuildCategories();
        progress("Reading the mastery settings...");
        LoadCodeValues();
    }

    public AssetTypeValueField GetFields(Entry e)
    {
        if (fieldCache.TryGetValue(e.Key, out var bf)) return bf;
        bf = am.GetBaseField(e.File.Inst, e.Info);
        fieldCache[e.Key] = bf;
        return bf;
    }

    /// <summary>Reads an object without keeping it in the edit cache.</summary>
    AssetTypeValueField Peek(Entry e) => fieldCache.TryGetValue(e.Key, out var bf) ? bf : am.GetBaseField(e.File.Inst, e.Info);

    readonly Dictionary<(string, long), string> goNameCache = new();
    string GameObjectName(Entry e, AssetTypeValueField bf)
    {
        var go = bf["m_GameObject"];
        if (go.IsDummy) return "";
        long pid = go["m_PathID"].AsLong;
        if (pid == 0 || go["m_FileID"].AsInt != 0) return "";
        if (goNameCache.TryGetValue((e.File.FileName, pid), out var n)) return n;
        try
        {
            var info = e.File.Inst.file.GetAssetInfo(pid);
            n = info == null ? "" : am.GetBaseField(e.File.Inst, info)["m_Name"].AsString;
        }
        catch { n = ""; }
        goNameCache[(e.File.FileName, pid)] = n;
        return n;
    }

    static string Str(AssetTypeValueField bf, string name)
    {
        var f = bf[name];
        if (f.IsDummy || f.Value == null || f.Value.ValueType != AssetValueType.String) return "";
        return f.AsString?.Trim() ?? "";
    }

    /// <summary>Removes the game's text formatting codes (like &lt;rainbow&gt; or //) from a name for the lists.</summary>
    static string CleanName(string s)
    {
        s = Regex.Replace(s, "<[^>]*>", "");
        s = s.Replace("//", "").Replace("##", "");
        return Regex.Replace(s, @"\s+", " ").Trim();
    }

    static bool Flag(AssetTypeValueField bf, string name)
    {
        var f = bf[name];
        if (f.IsDummy || f.Value == null) return false;
        return Convert.ToInt64(f.Value.AsObject is bool b ? (b ? 1 : 0) : f.Value.AsObject) != 0;
    }

    string NameFor(Entry e, AssetTypeValueField bf, params string[] fields)
    {
        foreach (var f in fields)
        {
            var s = Str(bf, f);
            if (s.Length > 0) return s;
        }
        var m = Str(bf, "m_Name");
        if (m.Length > 0) return m;
        var go = GameObjectName(e, bf);
        return go.Length > 0 ? go : $"{Pretty.Words(e.ShortClass)} #{e.Info.PathId}";
    }

    void BuildCategories()
    {
        Categories.Clear();
        choiceCache.Clear();
        var all =Files.SelectMany(f => f.ByPathId.Values).ToList();

        Category Make(string name, string help) { var c = new Category { Name = name, Help = help }; Categories.Add(c); return c; }

        var enemies = Make("Enemies", "Regular monsters. Change health, armor, movement speed, weaknesses and resistances.");
        var bosses = Make("Bosses", "Boss monsters. Change health, armor and speed. Attack patterns are under \"Boss & Enemy Attacks\".");
        var attacks = Make("Boss & Enemy Attacks", "Individual attacks used by bosses and monsters, grouped by who uses them: number of bullets, spread, speed, delays and more.");
        var weapons = Make("Weapons", "Every weapon. The \"Attack\" section holds damage (min/max), projectile count and stat scaling.");
        var equipment = Make("Equipment", "Armor, rings, amulets and so on. Change hearts, armor, mana, evades and the effects they give.");
        var consumables = Make("Consumables", "Potions, food, scrolls and other usable items.");
        var traits = Make("Traits", "Traits you can pick when you level up, and the effects they give.");
        var classes = Make("Character Classes", "Starting stats for each playable class. Use the drop-downs at the top (Starting Weapon, Starting Equipment, Active Skill, Passive Ability) to change what a class starts with.");
        var skills = Make("Class Active Skills", "The skill each class activates with its skill button: mana cost, recharge, cooldown, cast time, and the attack (damage, area) behind it. The class that uses it is shown in brackets.");
        var abilities = Make("Class Passive Abilities", "The always-on ability of each class and the effects behind it.");
        var enchants = Make("Weapon Enchantments", "Enchantments that can be applied to weapons.");
        var companions = Make("Companions", "Pets and summoned helpers.");
        var statusEffects = Make("Status Effects", "Burning, poison, freeze, buffs, debuffs and similar effects: durations and strengths.");
        var setBonuses = Make("Set Bonuses", "Bonuses for wearing several pieces of the same equipment set.");
        var perks = Make("Permanent Upgrades", "Meta-progression perks that carry over between runs.");

        var duplicateNames = new Dictionary<Category, List<(Entry e, string alt)>>();
        void Add(Category c, Entry e, string display, string alt)
        {
            e.Display = CleanName(display);
            if (e.Display.Length == 0) e.Display = $"{Pretty.Words(e.ShortClass)} #{e.Info.PathId}";
            alt = CleanName(alt);
            c.Entries.Add(e);
            if (!duplicateNames.TryGetValue(c, out var l)) duplicateNames[c] = l = new();
            l.Add((e, alt));
        }

        var graphNames = new Dictionary<(string, long), string>();
        foreach (var e in all)
        {
            if (e.FullClass == "") continue;
            AssetTypeValueField bf;
            try
            {
                switch (e.FullClass)
                {
                    case "Enemies.Enemy":
                        bf = Peek(e);
                        Add(Flag(bf, "isBoss") ? bosses : enemies, e, NameFor(e, bf, "enemyName"), GameObjectName(e, bf));
                        break;
                    case "Weapons.Weapon":
                        bf = Peek(e); Add(weapons, e, NameFor(e, bf, "weaponName"), Str(bf, "m_Name")); break;
                    case "Combat.Equipment.Equipment":
                        bf = Peek(e); Add(equipment, e, NameFor(e, bf, "itemName"), Str(bf, "m_Name")); break;
                    case "Items.Consumables.Consumable":
                        bf = Peek(e); Add(consumables, e, NameFor(e, bf, "itemName"), Str(bf, "m_Name")); break;
                    case "Traits.Trait":
                        bf = Peek(e); Add(traits, e, NameFor(e, bf, "traitName"), Str(bf, "m_Name")); break;
                    case "Player.PlayerClass":
                        bf = Peek(e); Add(classes, e, NameFor(e, bf), ""); break;
                    case "Weapons.Weapon_Enchantments.WeaponEnchantment":
                        bf = Peek(e); Add(enchants, e, NameFor(e, bf, "enchantmentName", "title"), Str(bf, "m_Name")); break;
                    case "Companions.Companion":
                        bf = Peek(e); Add(companions, e, NameFor(e, bf, "companionName"), GameObjectName(e, bf)); break;
                    case "Combat.Equipment.SetBonus":
                        bf = Peek(e); Add(setBonuses, e, NameFor(e, bf, "setName", "title"), Str(bf, "m_Name")); break;
                    case "Meta_Perk_Tree.System.MetaPerk":
                        bf = Peek(e); Add(perks, e, NameFor(e, bf, "title", "perkName"), Str(bf, "m_Name")); break;
                    default:
                        if (IsActiveSkill(e))
                        {
                            bf = Peek(e); Add(skills, e, NameFor(e, bf, "skillName"), GameObjectName(e, bf));
                        }
                        else if (e.FullClass.StartsWith("Player.Player_Class_Ability.") && e.ShortClass.EndsWith("Ability"))
                        {
                            bf = Peek(e); Add(abilities, e, NameFor(e, bf, "title"), Str(bf, "m_Name"));
                        }
                        else if (e.FullClass.StartsWith("Combat.Status_Effects.") && e.ShortClass.EndsWith("StatusEffect"))
                        {
                            bf = Peek(e);
                            if (bf["m_GameObject"]["m_PathID"].AsLong == 0)
                                Add(statusEffects, e, NameFor(e, bf, "title", "statusEffectName"), "");
                        }
                        else if (e.FullClass.StartsWith("Behaviour_Graphs.Nodes.") &&
                                 (e.FullClass.Contains(".Attack_Nodes.") || e.FullClass.Contains(".Attacks_Nodes.")))
                        {
                            bf = Peek(e);
                            string graph = "";
                            var g = bf["graph"];
                            if (!g.IsDummy && g["m_FileID"].AsInt == 0)
                            {
                                long gid = g["m_PathID"].AsLong;
                                if (!graphNames.TryGetValue((e.File.FileName, gid), out graph!))
                                {
                                    graph = e.File.ByPathId.TryGetValue(gid, out var ge) ? Str(Peek(ge), "m_Name") : "";
                                    graphNames[(e.File.FileName, gid)] = graph;
                                }
                            }
                            string node = Str(bf, "m_Name");
                            if (node.Length == 0) node = Pretty.Words(e.ShortClass);
                            Add(attacks, e, (graph.Length > 0 ? Pretty.Words(graph) + "  ›  " : "") + node, $"#{e.Info.PathId}");
                        }
                        break;
                }
            }
            catch
            {
                // An object that can't be read is simply left out of the lists.
            }
        }

        // Make duplicate names distinguishable.
        foreach (var (cat, list) in duplicateNames)
        {
            foreach (var grp in list.GroupBy(x => x.e.Display, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            {
                int i = 0;
                foreach (var (e, alt) in grp)
                {
                    i++;
                    string extra = alt.Length > 0 && !alt.Equals(e.Display, StringComparison.OrdinalIgnoreCase) ? alt : $"#{i}";
                    e.Display = $"{e.Display}  ({extra})";
                }
            }
            // Still-equal names (same alt) get a number.
            foreach (var grp in list.GroupBy(x => x.e.Display, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            {
                int i = 0;
                foreach (var (e, _) in grp) e.Display = $"{e.Display} #{++i}";
            }
        }

        // Show which classes use each active skill, e.g. "Frost Nova  (Wizard)".
        var users = new Dictionary<(string, long), List<string>>();
        foreach (var cls in classes.Entries)
        {
            try
            {
                var ptr = Peek(cls)["skillPrefab"];
                if (ptr.IsDummy || ptr["m_FileID"].AsInt != 0) continue;
                var key = (cls.File.FileName, ptr["m_PathID"].AsLong);
                if (!users.TryGetValue(key, out var l)) users[key] = l = new();
                l.Add(cls.Display);
            }
            catch { }
        }
        foreach (var s in skills.Entries)
            if (users.TryGetValue(s.Key, out var l))
                s.Display = $"{s.Display}  ({string.Join(", ", l)})";

        foreach (var c in Categories)
            c.Entries.Sort((a, b) => string.Compare(a.Display, b.Display, StringComparison.OrdinalIgnoreCase));
        Categories.RemoveAll(c => c.Entries.Count == 0);
    }

    // ---------------------------------------------------------------- building the table of values

    static readonly HashSet<string> HiddenFields = new()
    {
        "m_GameObject", "m_Enabled", "m_Script", "m_Name", "m_EditorHideFlags", "m_EditorClassIdentifier",
        "ports", "graph", "references", "serializationData", "SerializationData", "position",
        // Loot-weighting hints: only affect what the game likes to offer you; hidden to keep things simple.
        "weightEffects"
    };

    static readonly string[] SiblingClasses = { "Combat.Actor", "Enemies.ContactDamage", "Behaviour_Graphs.Components.EnrageHandler" };

    static readonly Regex FollowPattern = new("(Effect|Stat|AttackActionDefinition|ClassAbility|SetBonus|Reaction|Mechanism|Trigger|Condition|Modifier|Bonus)", RegexOptions.Compiled);
    static readonly HashSet<string> NoFollowClasses = new()
    {
        "Weapons.Weapon", "Combat.Equipment.Equipment", "Items.Consumables.Consumable", "Traits.Trait", "Player.PlayerClass",
        "Behaviour_Graphs.BehaviourGraph"
    };

    const int MaxArrayItems = 40;
    const int MaxLinkedObjects = 40;

    public List<Row> BuildRows(Entry main)
    {
        if (main.File.FileName == CodeFileName) return MasteryRows();
        var rows = new List<Row>();
        var visited = new HashSet<(string, long)> { main.Key };
        var queue = new List<(Entry e, string title, int depth)>();

        // Main object first.
        rows.Add(new Row { Kind = RowKind.Header, Label = "Main settings", Owner = main });
        var links = new List<(Entry, string)>();
        AddObjectRows(main, rows, links);
        // Put the "swap" drop-downs (Active Skill, Passive Ability) at the top where they're easy to find.
        var swapRows = rows.Where(r => r.Kind == RowKind.Link).ToList();
        rows.RemoveAll(r => r.Kind == RowKind.Link);
        rows.InsertRange(1, swapRows);

        // Other important parts on the same monster (combat stats, contact damage, enrage).
        try
        {
            var bf = GetFields(main);
            var go = bf["m_GameObject"];
            if (!go.IsDummy && go["m_PathID"].AsLong != 0 && go["m_FileID"].AsInt == 0)
            {
                var goInfo = main.File.Inst.file.GetAssetInfo(go["m_PathID"].AsLong);
                var goBf = goInfo == null ? null : am.GetBaseField(main.File.Inst, goInfo);
                var comps = goBf?["m_Component"]["Array"];
                if (comps != null && !comps.IsDummy)
                {
                    foreach (var c in comps.Children)
                    {
                        var ptr = c["component"];
                        if (ptr.IsDummy || ptr["m_FileID"].AsInt != 0) continue;
                        if (main.File.ByPathId.TryGetValue(ptr["m_PathID"].AsLong, out var sib) && sib != main &&
                            SiblingClasses.Contains(sib.FullClass) && visited.Add(sib.Key))
                        {
                            queue.Add((sib, Pretty.Words(sib.ShortClass) switch
                            {
                                "Actor" => "Combat stats",
                                "Contact Damage" => "Touch damage (when you bump into it)",
                                "Enrage Handler" => "Enrage (boss rage phase)",
                                var s => s
                            }, 1));
                        }
                    }
                }
            }
        }
        catch { }

        foreach (var (e, via) in links)
            if (visited.Add(e.Key)) queue.Add((e, LinkTitle(e, via), 1));

        for (int qi = 0; qi < queue.Count && qi < MaxLinkedObjects; qi++)
        {
            var (e, title, depth) = queue[qi];
            rows.Add(new Row { Kind = RowKind.Header, Label = title, Owner = e });
            var sub = new List<(Entry, string)>();
            AddObjectRows(e, rows, sub);
            if (depth < 3)
                foreach (var (le, via) in sub)
                    if (visited.Add(le.Key)) queue.Add((le, LinkTitle(le, via), depth + 1));
        }

        // Drop section headings that ended up with nothing under them.
        var result = new List<Row>();
        for (int i = 0; i < rows.Count; i++)
        {
            if (rows[i].Kind == RowKind.Header && (i + 1 >= rows.Count || rows[i + 1].Kind == RowKind.Header)) continue;
            result.Add(rows[i]);
        }
        return result;
    }

    string LinkTitle(Entry e, string via)
    {
        string name = "";
        try
        {
            var bf = GetFields(e);
            if (IsActiveSkill(e)) return $"Active Skill: {CleanName(Str(bf, "skillName"))}";
            if (e.FullClass.StartsWith("Player.Player_Class_Ability.")) return $"Passive Ability: {CleanName(Str(bf, "title"))}";
            name = Str(bf, "m_Name");
        }
        catch { }
        string kind = e.ShortClass.EndsWith("AttackActionDefinition") ? "Attack" : Pretty.Words(e.ShortClass);
        return name.Length > 0 ? $"{kind}: {name}" : $"{kind} ({via})";
    }

    void AddObjectRows(Entry e, List<Row> rows, List<(Entry, string)> links)
    {
        AssetTypeValueField bf;
        try { bf = GetFields(e); }
        catch { rows.Add(new Row { Kind = RowKind.Header, Label = "(this part could not be read)", Owner = e }); return; }

        var typeDef = TypeHelp.Root(e.FullClass);
        foreach (var child in bf.Children)
        {
            if (HiddenFields.Contains(child.FieldName)) continue;
            AddField(e, child, TypeHelp.FieldType(typeDef, child.FieldName), Pretty.Words(child.FieldName), child.FieldName, rows, links);
        }
    }

    void AddField(Entry owner, AssetTypeValueField f, Il2CppTypeReflectionData? cs, string label, string path,
                  List<Row> rows, List<(Entry, string)> links)
    {
        string t = f.TemplateField.Type;

        // Links to other objects: show linked game-logic objects (effects, attacks...) as their own sections.
        if (t.StartsWith("PPtr<"))
        {
            var fid = f["m_FileID"]; var pid = f["m_PathID"];
            if (fid.IsDummy || pid.IsDummy || fid.AsInt != 0) return;

            // Some links can be swapped with a drop-down (e.g. which active skill a class has).
            if (owner.FullClass == "Player.PlayerClass" && SwappableLinks.TryGetValue(f.FieldName, out var swap))
                AddSwapRow(owner, pid, swap.label, path, swap, rows);
            if (pid.AsLong == 0) return;
            if (owner.File.ByPathId.TryGetValue(pid.AsLong, out var target) && ShouldFollow(target))
                links.Add((target, label));
            return;
        }
        if (t is "NodePort" or "NodePortDictionary" or "EventBehaviourPort" or "managedReference" or "ManagedReferencesRegistry") return;

        // Lists.
        var arr = f["Array"];
        // Lists of swappable things (e.g. a class's starting equipment): one drop-down per item.
        if (!arr.IsDummy && owner.FullClass == "Player.PlayerClass" && SwappableLinks.TryGetValue(f.FieldName, out var listSwap))
        {
            int n = 0;
            foreach (var item in arr.Children)
            {
                n++;
                var ipid = item["m_PathID"]; var ifid = item["m_FileID"];
                if (ipid.IsDummy || ifid.IsDummy || ifid.AsInt != 0) continue;
                AddSwapRow(owner, ipid, $"{listSwap.label} #{n}", $"{path}[{n - 1}]", listSwap, rows);
            }
            return;
        }
        if (!arr.IsDummy && f.Value?.ValueType != AssetValueType.String)
        {
            var elem = TypeHelp.Element(cs);
            int i = 0;
            foreach (var item in arr.Children)
            {
                if (i >= MaxArrayItems) break;
                i++;
                AddField(owner, item, elem, $"{label} #{i}", $"{path}[{i - 1}]", rows, links);
            }
            return;
        }
        if (f.TemplateField.IsArray)
        {
            if (f.Value?.ValueType == AssetValueType.ByteArray) return;
            var elem = TypeHelp.Element(cs);
            int i = 0;
            foreach (var item in f.Children)
            {
                if (i >= MaxArrayItems) break;
                i++;
                AddField(owner, item, elem, $"{label} #{i}", $"{path}[{i - 1}]", rows, links);
            }
            return;
        }

        // Single values.
        if (f.Value != null && f.Children.Count == 0)
        {
            var row = MakeValueRow(owner, f, cs, label, path);
            if (row != null) rows.Add(row);
            return;
        }

        // Groups of values (e.g. "Damage Range" with min and max).
        var def = cs?.baseType;
        bool minMax = (t is "Vector2" or "Vector2Int") && Regex.IsMatch(f.FieldName, "(?i)range|count|projectiles|amount|minmax");
        foreach (var child in f.Children)
        {
            if (HiddenFields.Contains(child.FieldName)) continue;
            string sub = child.FieldName;
            if (minMax) sub = sub == "x" ? "min" : sub == "y" ? "max" : sub;
            string childLabel = minMax ? $"{label} ({sub})" : $"{label} › {Pretty.Words(sub)}";
            if (f.FieldName == "data" || f.FieldName == "Base") childLabel = label.Length > 0 ? $"{label} › {Pretty.Words(sub)}" : Pretty.Words(sub);
            AddField(owner, child, TypeHelp.FieldType(def, child.FieldName), childLabel, path + "." + child.FieldName, rows, links);
        }
    }

    static readonly Dictionary<string, (string category, string label, string note)> SwappableLinks = new()
    {
        ["weapon"] = ("Weapons", "Starting Weapon", "Pick the weapon this class starts with"),
        ["skillPrefab"] = ("Class Active Skills", "Active Skill", "Pick a different skill to give this class"),
        ["classAbility"] = ("Class Passive Abilities", "Passive Ability", "Pick a different passive ability to give this class"),
        ["startingEquipment"] = ("Equipment", "Starting Equipment", "Pick an item. Safest to keep the same kind shown in [brackets]"),
        ["starterConsumables"] = ("Consumables", "Starting Consumable", "Pick a consumable this class starts with"),
    };

    readonly Dictionary<(string category, string file), List<(string Name, long Id)>> choiceCache = new();

    void AddSwapRow(Entry owner, AssetTypeValueField pathIdField, string label, string path,
                    (string category, string label, string note) swap, List<Row> rows)
    {
        var choices = ChoicesFor(swap.category, owner.File);
        if (choices == null) return;
        rows.Add(new Row
        {
            Kind = RowKind.Link, Owner = owner, Field = pathIdField, Label = label, Path = path + ".m_PathID",
            Choices = choices, Note = swap.note
        });
    }

    List<(string Name, long Id)>? ChoicesFor(string category, LoadedFile file)
    {
        if (choiceCache.TryGetValue((category, file.FileName), out var list)) return list;
        var cat = Categories.FirstOrDefault(c => c.Name == category);
        if (cat == null) return null;
        list = new();
        // For equipment, show what kind of item it is, e.g. "Amethyst Ring  [Ring]".
        var kinds = category == "Equipment"
            ? TypeHelp.Enum(TypeHelp.FieldType(TypeHelp.Root("Combat.Equipment.Equipment"), "equipmentType"))
            : null;
        foreach (var x in cat.Entries.Where(x => x.File == file))
        {
            string name = x.Display;
            if (kinds != null)
            {
                try { name += $"  [{Pretty.Words(kinds.NameOf(Peek(x)["equipmentType"].AsInt))}]"; } catch { }
            }
            list.Add((name, x.Info.PathId));
        }
        choiceCache[(category, file.FileName)] = list;
        return list;
    }

    static bool IsActiveSkill(Entry e) =>
        e.FullClass.StartsWith("Skill_System.Skill_Behaviours.") ||
        (e.FullClass.StartsWith("Skill_System.") && e.ShortClass.EndsWith("SkillBehaviour"));

    bool ShouldFollow(Entry target)
    {
        if (IsActiveSkill(target)) return true;
        if (target.FullClass.Length == 0 || NoFollowClasses.Contains(target.FullClass)) return false;
        if (target.FullClass.StartsWith("Behaviour_Graphs.") || target.FullClass.StartsWith("Audio.")) return false;
        if (!FollowPattern.IsMatch(target.ShortClass)) return false;
        try
        {
            // Only data objects, not things placed inside a level/prefab.
            return GetFields(target)["m_GameObject"]["m_PathID"].AsLong == 0;
        }
        catch { return false; }
    }

    Row? MakeValueRow(Entry owner, AssetTypeValueField f, Il2CppTypeReflectionData? cs, string label, string path)
    {
        var vt = f.Value!.ValueType;
        var row = new Row { Owner = owner, Field = f, Label = label, Path = path };
        string? csName = cs?.baseType?.FullName;
        var en = TypeHelp.Enum(cs);

        switch (vt)
        {
            case AssetValueType.String:
                row.Kind = RowKind.Text; row.Note = "Text"; break;
            case AssetValueType.Bool:
                row.Kind = RowKind.Bool; row.Note = "Yes / No"; break;
            case AssetValueType.Float:
            case AssetValueType.Double:
                row.Kind = RowKind.Decimal; row.Note = "Number (decimals allowed)"; break;
            case AssetValueType.Int8: case AssetValueType.UInt8:
            case AssetValueType.Int16: case AssetValueType.UInt16:
            case AssetValueType.Int32: case AssetValueType.UInt32:
            case AssetValueType.Int64: case AssetValueType.UInt64:
                if (csName == "System.Boolean") { row.Kind = RowKind.Bool; row.Note = "Yes / No"; }
                else if (en != null && en.IsFlags) { row.Kind = RowKind.Flags; row.Enum = en; }
                else if (en != null) { row.Kind = RowKind.Choice; row.Enum = en; row.Note = "Choose from list"; }
                else { row.Kind = RowKind.Number; row.Note = "Whole number"; }
                break;
            default:
                return null;
        }
        return row;
    }

    // ---------------------------------------------------------------- reading and changing values

    public static string ValueText(AssetTypeValueField f)
    {
        var v = f.Value!;
        return v.ValueType switch
        {
            AssetValueType.String => f.AsString,
            AssetValueType.Bool => f.AsBool ? "1" : "0",
            AssetValueType.Float => f.AsFloat.ToString("R", CultureInfo.InvariantCulture),
            AssetValueType.Double => f.AsDouble.ToString("R", CultureInfo.InvariantCulture),
            AssetValueType.UInt64 => f.AsULong.ToString(CultureInfo.InvariantCulture),
            _ => Convert.ToInt64(v.AsObject, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture)
        };
    }

    public static long IntValue(AssetTypeValueField f) =>
        f.Value!.ValueType == AssetValueType.Bool ? (f.AsBool ? 1 : 0) : Convert.ToInt64(f.Value.AsObject, CultureInfo.InvariantCulture);

    public static bool TryParseNumber(string text, out double d)
    {
        text = text.Trim();
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out d) && double.IsFinite(d)
            || double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out d) && double.IsFinite(d);
    }

    /// <summary>Changes a value. Returns an error message, or null if it worked.</summary>
    public string? SetValue(Row row, string text)
    {
        if (row.CustomSet != null) return row.CustomSet(text);
        var f = row.Field!;
        string before = ValueText(f);
        var vt = f.Value!.ValueType;
        try
        {
            if (vt == AssetValueType.String)
            {
                f.AsString = text;
            }
            else if (vt is AssetValueType.Float or AssetValueType.Double)
            {
                if (!TryParseNumber(text, out double d)) return $"\"{text}\" is not a number.";
                if (vt == AssetValueType.Float) f.AsFloat = (float)d; else f.AsDouble = d;
            }
            else
            {
                if (!TryParseNumber(text, out double d)) return $"\"{text}\" is not a number.";
                if (d != Math.Floor(d)) return "This setting only accepts whole numbers (no decimals).";
                long l = (long)d;
                if (row.Min.HasValue && row.Max.HasValue && (l < row.Min || l > row.Max)) return Range(row.Min.Value, row.Max.Value);
                switch (vt)
                {
                    case AssetValueType.Bool: f.AsBool = l != 0; break;
                    case AssetValueType.Int8: if (l < sbyte.MinValue || l > sbyte.MaxValue) return Range(sbyte.MinValue, sbyte.MaxValue); f.AsSByte = (sbyte)l; break;
                    case AssetValueType.UInt8: if (l < 0 || l > byte.MaxValue) return Range(0, byte.MaxValue); f.AsByte = (byte)l; break;
                    case AssetValueType.Int16: if (l < short.MinValue || l > short.MaxValue) return Range(short.MinValue, short.MaxValue); f.AsShort = (short)l; break;
                    case AssetValueType.UInt16: if (l < 0 || l > ushort.MaxValue) return Range(0, ushort.MaxValue); f.AsUShort = (ushort)l; break;
                    case AssetValueType.Int32: if (l < int.MinValue || l > int.MaxValue) return Range(int.MinValue, int.MaxValue); f.AsInt = (int)l; break;
                    case AssetValueType.UInt32: if (l < 0 || l > uint.MaxValue) return Range(0, uint.MaxValue); f.AsUInt = (uint)l; break;
                    case AssetValueType.Int64: f.AsLong = l; break;
                    case AssetValueType.UInt64: if (l < 0) return Range(0, long.MaxValue); f.AsULong = (ulong)l; break;
                    default: return "This kind of value can't be edited.";
                }
            }
        }
        catch (Exception ex) { return "Could not change this value: " + ex.Message; }

        string after = ValueText(f);
        if (after != before)
        {
            var key = (row.Owner.Key, row.Path);
            if (Changes.TryGetValue(key, out var original))
            {
                if (original == after) Changes.Remove(key);
            }
            else Changes[key] = before;
            dirtyObjects.Add(row.Owner.Key);
        }
        return null;
    }

    static string Range(long min, long max) => $"Please enter a whole number between {min} and {max}.";

    public string? OriginalText(Row row) => Changes.TryGetValue((row.Owner.Key, row.Path), out var o) ? o : null;

    public void DiscardChanges()
    {
        foreach (var k in dirtyObjects) fieldCache.Remove(k);
        if (dirtyObjects.Any(k => k.Item1 == CodeFileName)) ReadCodeValues();
        dirtyObjects.Clear();
        Changes.Clear();
    }

    // ---------------------------------------------------------------- saving

    /// <summary>Writes all changes into the game's files. Returns a short report.</summary>
    public string Save(Action<string> progress)
    {
        // Only objects that still differ from the original are written.
        var changedObjects = Changes.Keys.Select(k => k.Item1).ToHashSet();
        if (changedObjects.Count == 0) return "There was nothing to save.";

        // Add them to the permanent list first, so they can be put back after a game update.
        RememberUnsaved();

        var written = new List<(LoadedFile file, string tmp)>();
        foreach (var lf in Files)
        {
            var mine = changedObjects.Where(k => k.Item1 == lf.FileName).ToList();
            if (mine.Count == 0) continue;
            progress($"Writing {lf.FileName}...");
            foreach (var key in mine)
            {
                var entry = lf.ByPathId[key.Item2];
                entry.Info.SetNewData(fieldCache[key]);
            }
            string tmp = lf.FullPath + ".editor-new";
            using (var w = new AssetsFileWriter(tmp))
                lf.Inst.file.Write(w);
            written.Add((lf, tmp));
        }

        // Close the files so they can be replaced.
        am.UnloadAll(false);
        fieldCache.Clear();
        goNameCache.Clear();

        Directory.CreateDirectory(BackupFolder);
        foreach (var (lf, tmp) in written)
        {
            string backup = Path.Combine(BackupFolder, lf.FileName);
            if (!System.IO.File.Exists(backup))
            {
                progress($"Backing up the original {lf.FileName}...");
                System.IO.File.Copy(lf.FullPath, backup);
            }
            System.IO.File.Copy(tmp, lf.FullPath, true);
            System.IO.File.Delete(tmp);
        }
        var names = written.Select(w => w.file.FileName).ToList();
        if (changedObjects.Any(k => k.Item1 == CodeFileName))
        {
            WriteCodeValues(progress);
            names.Add(CodeFileName);
        }
        int n = Changes.Count;
        Changes.Clear();
        dirtyObjects.Clear();
        RememberGameFiles();

        Load(progress);
        return $"Saved {n} change{(n == 1 ? "" : "s")} into {string.Join(", ", names)}.";
    }

    public bool HasBackup => Directory.Exists(BackupFolder) && Directory.GetFiles(BackupFolder).Length > 0;

    public string RestoreBackup(Action<string> progress)
    {
        am.UnloadAll(false);
        fieldCache.Clear();
        goNameCache.Clear();
        Changes.Clear();
        dirtyObjects.Clear();
        var restored = new List<string>();
        foreach (var f in Directory.GetFiles(BackupFolder))
        {
            string name = Path.GetFileName(f);
            progress($"Restoring {name}...");
            System.IO.File.Copy(f, GamePathFor(name), true);
            restored.Add(name);
        }
        ForgetMyChanges("before restore");
        Load(progress);
        return restored.Count == 0 ? "No backup files were found." : $"Restored the original {string.Join(", ", restored)}.";
    }
}

/// <summary>Uses the game's code to find out what kind of value each field holds (yes/no, a list of choices...).</summary>
static class TypeHelp
{
    static readonly Dictionary<string, Il2CppTypeDefinition?> roots = new();
    static readonly Dictionary<string, EnumInfo> enums = new();

    public static Il2CppTypeDefinition? Root(string fullName)
    {
        if (roots.TryGetValue(fullName, out var d)) return d;
        try { d = LibCpp2IlReflection.GetTypeByFullName(fullName); } catch { d = null; }
        return roots[fullName] = d;
    }

    public static Il2CppTypeReflectionData? FieldType(Il2CppTypeDefinition? def, string name)
    {
        try
        {
            for (int guard = 0; def != null && guard < 30; guard++)
            {
                var f = def.Fields?.FirstOrDefault(x => x.Name == name);
                if (f != null) return f.FieldType;
                def = def.BaseType?.baseType;
            }
        }
        catch { }
        return null;
    }

    public static Il2CppTypeReflectionData? Element(Il2CppTypeReflectionData? rd)
    {
        if (rd == null) return null;
        if (rd.isArray) return rd.arrayType;
        if (rd.isGenericType && rd.genericParams?.Length == 1) return rd.genericParams[0];
        return null;
    }

    public static EnumInfo? Enum(Il2CppTypeReflectionData? rd)
    {
        try
        {
            var d = rd?.baseType;
            if (d == null || !d.IsEnumType) return null;
            if (enums.TryGetValue(d.FullName!, out var ei)) return ei;
            ei = new EnumInfo();
            foreach (var f in d.Fields!)
            {
                if (f.Name == "value__") continue;
                var v = f.DefaultValue?.Value;
                if (v == null) continue;
                ei.Values.Add((f.Name!, Convert.ToInt64(v, CultureInfo.InvariantCulture)));
            }
            var nonZero = ei.Values.Where(x => x.Value != 0).Select(x => x.Value).ToList();
            bool powersOfTwo = nonZero.Count >= 3 && nonZero.All(x => x > 0 && (x & (x - 1)) == 0);
            bool contiguous = nonZero.Count > 0 && nonZero.Max() == nonZero.Count;
            ei.IsFlags = powersOfTwo && !contiguous && nonZero.Max() >= 8;
            enums[d.FullName!] = ei;
            return ei;
        }
        catch { return null; }
    }
}
