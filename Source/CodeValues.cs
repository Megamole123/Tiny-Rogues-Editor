using System.Globalization;
using AssetsTools.NET;
using Iced.Intel;
using LibCpp2IL;
using LibCpp2IL.Metadata;
using LibCpp2IL.Reflection;

namespace TinyRoguesEditor;

/// <summary>One number written directly into the game's code (GameAssembly.dll) that the editor can change.</summary>
class CodeValue
{
    public string Path = "";
    /// <summary>Where the number is stored in the file. The value written there is the shown value × Factor.</summary>
    public List<(long Offset, int Size, long Factor)> Sites = new();
    public long Min, Max;
    public AssetTypeValueField Field = null!;
}

/// <summary>
/// The mastery system lives in the game's code, not its data files. The editor finds the exact numbers by decoding
/// the game's own functions each time it starts, and only offers them if everything looks exactly as expected.
/// </summary>
public partial class GameData
{
    public const string CodeFileName = "GameAssembly.dll";
    public const string MasteryCategoryName = "Mastery & Perk Points";
    const string MasteryClass = "Meta_Perk_Tree.System.MasteryUtility";

    string asmPath = "";
    LoadedFile? codeFile;
    Entry? masteryEntry;
    readonly List<CodeValue> codeValues = new();
    /// <summary>Why the mastery settings are not available (empty if they are).</summary>
    public string CodeNote { get; private set; } = "";

    string GamePathFor(string fileName) =>
        fileName == CodeFileName ? Path.Combine(GameFolder, fileName) : Path.Combine(DataFolder, fileName);

    CodeValue? CodeValueAt(string path) => codeValues.FirstOrDefault(v => v.Path == path);

    // ---------------------------------------------------------------- finding the numbers

    void LoadCodeValues()
    {
        codeValues.Clear();
        masteryEntry = null;
        codeFile = null;
        CodeNote = "";
        try
        {
            var util = LibCpp2IlReflection.GetTypeByFullName(MasteryClass);
            if (util == null) { CodeNote = "The game's mastery code was not found."; return; }
            byte[] file = File.ReadAllBytes(asmPath);

            // Mastery levels: the game fills a list with one number per level, each written twice in the code.
            var cctor = DecodeMethod(file, util, ".cctor", 32000);
            var slow = cctor.Where(x => x.Ins.Mnemonic == Mnemonic.Mov && x.Ins.Op0Kind == OpKind.Register &&
                                        x.Ins.Op0Register == Register.EDX && x.Ins.Op1Kind == OpKind.Immediate32).ToList();
            var fast = cctor.Where(x => x.Ins.Mnemonic == Mnemonic.Mov && x.Ins.Op0Kind == OpKind.Memory &&
                                        x.Ins.MemoryDisplacement64 == 0x20 && x.Ins.MemoryIndexScale == 4 &&
                                        x.Ins.Op1Kind == OpKind.Immediate32).ToList();
            if (slow.Count == 0 || slow.Count != fast.Count ||
                slow.Zip(fast).Any(p => p.First.Ins.Immediate32 != p.Second.Ins.Immediate32 || (int)p.First.Ins.Immediate32 <= 0))
            {
                CodeNote = "The game's mastery code looks different than expected (maybe after a game update).";
                return;
            }
            for (int i = 0; i < slow.Count; i++)
            {
                codeValues.Add(new CodeValue
                {
                    Path = $"masteryXp[{i}]", Min = 1, Max = 10_000_000,
                    Sites = { (slow[i].ImmAt, 4, 1), (fast[i].ImmAt, 4, 1) }
                });
            }

            // Paragon levels (after the last mastery level): level n costs (base + n) × step.
            var conv = DecodeMethod(file, util, "ConvertTotalEXPToParagonLevel", 400);
            var next = DecodeMethod(file, util, "GetParagonXPToNextLevel", 64);
            int iMov = conv.FindIndex(x => x.Ins.Mnemonic == Mnemonic.Mov && x.Ins.Op0Kind == OpKind.Register && x.Ins.Op1Kind == OpKind.Immediate32);
            int iAdd = iMov < 0 ? -1 : conv.FindIndex(iMov, x => x.Ins.Mnemonic == Mnemonic.Add && x.Ins.Op0Kind == OpKind.Register &&
                                                                  x.Ins.Op0Register == conv[iMov].Ins.Op0Register && x.Ins.Op1Kind == OpKind.Immediate8to32);
            int iLea = next.FindIndex(x => x.Ins.Mnemonic == Mnemonic.Lea);
            int iMul = next.FindIndex(x => x.Ins.Mnemonic == Mnemonic.Imul && x.Ins.Op2Kind == OpKind.Immediate8to32);
            if (iMov >= 0 && iAdd >= 0 && iLea >= 0 && iMul >= 0)
            {
                long step = conv[iAdd].Ins.Immediate8to32;
                long baseLevels = (long)next[iLea].Ins.MemoryDisplacement64;
                if (step > 0 && baseLevels > 0 && baseLevels < 1000 &&
                    next[iMul].Ins.Immediate8to32 == step && conv[iMov].Ins.Immediate32 == baseLevels * step &&
                    conv[iAdd].Co.ImmediateSize == 1 && next[iMul].Co.ImmediateSize == 1)
                {
                    codeValues.Add(new CodeValue
                    {
                        Path = "paragonXpStep", Min = 1, Max = 127,
                        Sites = { (conv[iAdd].ImmAt, 1, 1), (next[iMul].ImmAt, 1, 1), (conv[iMov].ImmAt, 4, baseLevels) }
                    });
                }
            }

            ReadCodeValues(file);
            codeFile = new LoadedFile { FileName = CodeFileName, FullPath = asmPath };
            masteryEntry = new Entry
            {
                File = codeFile, Info = new AssetFileInfo { PathId = 1 },
                FullClass = "GameCode.Mastery", ShortClass = "Mastery", Display = "Mastery XP and paragon levels"
            };
            codeFile.ByPathId[1] = masteryEntry;
            Categories.Add(new Category
            {
                Name = MasteryCategoryName,
                Help = "How much XP each mastery level costs. You get 1 perk point per mastery level. " +
                       "These numbers are inside the game's code file, which is backed up before saving.",
                Entries = { masteryEntry }
            });
        }
        catch (Exception ex)
        {
            codeValues.Clear();
            masteryEntry = null;
            CodeNote = "Could not read the game's mastery code: " + ex.Message;
        }
    }

    record struct Decoded(Instruction Ins, ConstantOffsets Co, long Raw)
    {
        public long ImmAt => Raw + Co.ImmediateOffset;
    }

    static List<Decoded> DecodeMethod(byte[] file, Il2CppTypeDefinition type, string name, int maxBytes)
    {
        var list = new List<Decoded>();
        var m = type.Methods?.FirstOrDefault(x => x.Name == name);
        if (m == null || m.MethodPointer == 0) return list;
        ulong va = m.MethodPointer;
        long raw = LibCpp2IlMain.Binary!.MapVirtualAddressToRaw(va);
        if (raw <= 0 || raw >= file.Length) return list;
        var reader = new ByteArrayCodeReader(file, (int)raw, (int)Math.Min(maxBytes, file.Length - raw));
        var dec = Decoder.Create(64, reader);
        dec.IP = va;
        while (reader.CanReadByte)
        {
            var ins = dec.Decode();
            if (ins.IsInvalid) break;
            list.Add(new Decoded(ins, dec.GetConstantOffsets(ins), raw + (long)(ins.IP - va)));
            if (ins.Mnemonic == Mnemonic.Int3) break;
        }
        return list;
    }

    static long ReadSite(byte[] file, (long Offset, int Size, long Factor) s) =>
        s.Size == 1 ? (sbyte)file[s.Offset] : BitConverter.ToInt32(file, (int)s.Offset);

    /// <summary>Reads the current numbers from the file (also used to undo unsaved changes).</summary>
    void ReadCodeValues(byte[]? file = null)
    {
        if (codeValues.Count == 0) return;
        file ??= File.ReadAllBytes(asmPath);
        foreach (var v in codeValues)
        {
            var first = v.Sites[0];
            long value = ReadSite(file, first) / first.Factor;
            v.Field = new AssetTypeValueField
            {
                Value = new AssetTypeValue(AssetValueType.Int32, (int)value),
                Children = new List<AssetTypeValueField>()
            };
        }
    }

    // ---------------------------------------------------------------- the rows shown in the editor

    /// <summary>The game's own value for a setting, before any change made with the editor.</summary>
    string GameOriginal(CodeValue v)
    {
        if (masteryEntry != null && Changes.TryGetValue((masteryEntry.Key, v.Path), out var o)) return o;
        var saved = MyChanges.Changes.FirstOrDefault(c => c.File == CodeFileName && c.Path == v.Path);
        return saved?.Original ?? ValueText(v.Field);
    }

    List<Row> MasteryRows()
    {
        var rows = new List<Row>();
        var levels = codeValues.Where(v => v.Path.StartsWith("masteryXp[")).ToList();
        rows.Add(new Row { Kind = RowKind.Header, Owner = masteryEntry!, Label = $"Mastery levels  ({levels.Count} levels, 1 perk point each)" });

        long sumNow = levels.Sum(v => IntValue(v.Field));
        long sumOrig = levels.Sum(v => long.Parse(GameOriginal(v), CultureInfo.InvariantCulture));
        double ratio = sumOrig > 0 ? Math.Round((double)sumNow / sumOrig, 2) : 1;
        rows.Add(new Row
        {
            Kind = RowKind.Decimal, Owner = masteryEntry!, Path = "masteryXpMultiplier",
            Label = "XP cost multiplier (all levels)",
            Field = new AssetTypeValueField { Value = new AssetTypeValue(AssetValueType.Float, (float)ratio), Children = new() },
            Note = "Changes every level's normal cost at once: 0.5 = half the XP, 2 = twice the XP, 1 = normal",
            CustomSet = ApplyMasteryMultiplier, RedrawAfterChange = true
        });

        long total = 0;
        for (int i = 0; i < levels.Count; i++)
        {
            total += IntValue(levels[i].Field);
            rows.Add(new Row
            {
                Kind = RowKind.Number, Owner = masteryEntry!, Field = levels[i].Field, Path = levels[i].Path,
                Label = $"XP for level {i + 1}", Min = levels[i].Min, Max = levels[i].Max, RedrawAfterChange = true,
                Note = $"Whole number. Total XP to reach level {i + 1}: {total:N0}"
            });
        }

        var paragon = CodeValueAt("paragonXpStep");
        if (paragon != null)
        {
            long baseLevels = paragon.Sites.Last().Factor;
            rows.Add(new Row { Kind = RowKind.Header, Owner = masteryEntry!, Label = "Paragon levels  (after the last mastery level)" });
            rows.Add(new Row
            {
                Kind = RowKind.Number, Owner = masteryEntry!, Field = paragon.Field, Path = paragon.Path,
                Label = "Paragon XP step", Min = paragon.Min, Max = paragon.Max,
                Note = $"Paragon level n costs ({baseLevels} + n) × this. Now the first costs {baseLevels * IntValue(paragon.Field):N0} XP. 1 to 127"
            });
        }
        return rows;
    }

    string? ApplyMasteryMultiplier(string text)
    {
        if (!TryParseNumber(text, out double m)) return $"\"{text}\" is not a number.";
        if (m <= 0 || m > 100) return "Please enter a multiplier above 0 and at most 100 (for example 0.5 or 2).";
        foreach (var v in codeValues.Where(v => v.Path.StartsWith("masteryXp[")))
        {
            long orig = long.Parse(GameOriginal(v), CultureInfo.InvariantCulture);
            long value = Math.Clamp((long)Math.Round(orig * m), v.Min, v.Max);
            var err = SetValue(new Row { Owner = masteryEntry!, Field = v.Field, Path = v.Path, Min = v.Min, Max = v.Max },
                               value.ToString(CultureInfo.InvariantCulture));
            if (err != null) return err;
        }
        return null;
    }

    // ---------------------------------------------------------------- saving

    /// <summary>Writes the numbers into the game's code file, keeping a backup of the original.</summary>
    void WriteCodeValues(Action<string> progress)
    {
        progress($"Writing {CodeFileName}...");
        string tmp = asmPath + ".editor-new";
        File.Copy(asmPath, tmp, true);
        using (var fs = new FileStream(tmp, FileMode.Open, FileAccess.ReadWrite))
        {
            foreach (var v in codeValues)
            {
                long shown = IntValue(v.Field);
                foreach (var (offset, size, factor) in v.Sites)
                {
                    long w = shown * factor;
                    byte[] bytes;
                    if (size == 1)
                    {
                        if (w < sbyte.MinValue || w > sbyte.MaxValue) throw new Exception($"{v.Path} value {shown} is out of range.");
                        bytes = new[] { (byte)(sbyte)w };
                    }
                    else
                    {
                        if (w < int.MinValue || w > int.MaxValue) throw new Exception($"{v.Path} value {shown} is out of range.");
                        bytes = BitConverter.GetBytes((int)w);
                    }
                    fs.Position = offset;
                    fs.Write(bytes);
                }
            }
        }
        Directory.CreateDirectory(BackupFolder);
        string backup = Path.Combine(BackupFolder, CodeFileName);
        if (!File.Exists(backup))
        {
            progress($"Backing up the original {CodeFileName}...");
            File.Copy(asmPath, backup);
        }
        File.Copy(tmp, asmPath, true);
        File.Delete(tmp);
    }
}
