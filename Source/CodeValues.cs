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
    /// <summary>For mastery levels: which level (0 = the first). -1 for other settings.</summary>
    public int Level = -1;
    /// <summary>The value of a setting that is not in the file yet (Sites is empty), such as an extra mastery level.</summary>
    public long Default;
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
    const string LevelCountPath = "masteryLevelCount";
    const long MostLevelXp = 10_000_000;

    string asmPath = "";
    LoadedFile? codeFile;
    Entry? masteryEntry;
    readonly List<CodeValue> codeValues = new();
    /// <summary>The game's own list-filling code, which is replaced when the number of levels changes (null if it can't be).</summary>
    MasteryRegion? masteryRegion;
    /// <summary>True if the file already has the editor's table of levels instead of the game's own code.</summary>
    bool masteryTableInFile;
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
        masteryRegion = null;
        masteryTableInFile = false;
        CodeNote = "";
        try
        {
            var util = LibCpp2IlReflection.GetTypeByFullName(MasteryClass);
            if (util == null) { CodeNote = "The game's mastery code was not found."; return; }
            byte[] file = File.ReadAllBytes(asmPath);

            // Mastery levels: the game fills a list with one number per level (or the editor's table replaced that code).
            var cctor = DecodeMethod(file, util, ".cctor", 32000);
            var levels = GameLevels(file, cctor) ?? EditorLevels(file, cctor);
            if (levels == null)
            {
                CodeNote = "The game's mastery code looks different than expected (maybe after a game update).";
                return;
            }
            codeValues.AddRange(levels);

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
                Help = "How many mastery levels there are and how much XP each costs. You get 1 perk point per mastery level. " +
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

    static CodeValue LevelValue(int i) => new() { Path = $"masteryXp[{i}]", Level = i, Min = 1, Max = MostLevelXp };

    /// <summary>The game's own code: one "add this number" block per level, each number written twice.</summary>
    List<CodeValue>? GameLevels(byte[] file, List<Decoded> cctor)
    {
        var slow = cctor.Where(x => x.Ins.Mnemonic == Mnemonic.Mov && x.Ins.Op0Kind == OpKind.Register &&
                                    x.Ins.Op0Register == Register.EDX && x.Ins.Op1Kind == OpKind.Immediate32).ToList();
        var fast = cctor.Where(x => x.Ins.Mnemonic == Mnemonic.Mov && x.Ins.Op0Kind == OpKind.Memory &&
                                    x.Ins.MemoryDisplacement64 == 0x20 && x.Ins.MemoryIndexScale == 4 &&
                                    x.Ins.Op1Kind == OpKind.Immediate32).ToList();
        if (slow.Count == 0 || slow.Count != fast.Count ||
            slow.Zip(fast).Any(p => p.First.Ins.Immediate32 != p.Second.Ins.Immediate32 || (int)p.First.Ins.Immediate32 <= 0))
            return null;

        var list = new List<CodeValue>();
        for (int i = 0; i < slow.Count; i++)
        {
            var v = LevelValue(i);
            v.Sites.Add((slow[i].ImmAt, 4, 1));
            v.Sites.Add((fast[i].ImmAt, 4, 1));
            list.Add(v);
        }

        // The number of levels can only change if the code is exactly as expected.
        masteryRegion = FindMasteryRegion(cctor, slow, fast);
        if (masteryRegion == null) return list;
        int capacity = MasteryCode.Capacity(masteryRegion);
        long last = (int)slow[^1].Ins.Immediate32;
        for (int i = slow.Count; i < capacity; i++)
        {
            var v = LevelValue(i);
            v.Default = Math.Min(last + 100L * (i - slow.Count + 1), MostLevelXp); // extra levels: 100 XP more each
            list.Add(v);
        }
        list.Add(new CodeValue { Path = LevelCountPath, Min = 1, Max = capacity, Default = slow.Count });
        return list;
    }

    /// <summary>Finds the list-filling blocks and checks every instruction of the first one.</summary>
    static MasteryRegion? FindMasteryRegion(List<Decoded> c, List<Decoded> slow, List<Decoded> fast)
    {
        static bool RipLoad(Instruction i) => i.Mnemonic == Mnemonic.Mov && i.Op0Kind == OpKind.Register &&
                                              i.Op0Register == Register.RAX && i.Op1Kind == OpKind.Memory && i.IsIPRelativeMemoryOperand;
        static bool Mem(Instruction i, int op, Register reg, Register b) =>
            i.GetOpKind(op) == OpKind.Memory && i.MemoryBase == b && i.MemoryIndex == Register.None &&
            (reg == Register.None || i.GetOpRegister(1 - op) == reg && i.GetOpKind(1 - op) == OpKind.Register);

        int n = slow.Count;
        var groups = c.Select((d, i) => (d, i)).Where(p => RipLoad(p.d.Ins))
                      .GroupBy(p => p.d.Ins.IPRelativeMemoryAddress).Where(g => g.Count() == n).ToList();
        if (groups.Count != 1) return null;
        int i0 = groups[0].First().i;
        int iEnd = c.IndexOf(fast[^1]) + 1;
        if (i0 < 1 || i0 + 14 >= c.Count || iEnd <= i0 || iEnd >= c.Count) return null;
        Instruction I(int k) => c[i0 + k].Ins;

        var guard = c[i0 - 1].Ins;
        bool ok =
            guard.Mnemonic == Mnemonic.Je &&
            I(1).Mnemonic == Mnemonic.Inc && Mem(I(1), 0, Register.None, Register.RBX) &&
            I(2).Mnemonic == Mnemonic.Mov && Mem(I(2), 1, Register.RCX, Register.RBX) &&
            I(3).Mnemonic == Mnemonic.Movsxd && Mem(I(3), 1, Register.RDX, Register.RBX) &&
            I(4).Mnemonic == Mnemonic.Test && I(4).Op0Register == Register.RCX && I(4).Op1Register == Register.RCX &&
            I(5).Mnemonic == Mnemonic.Je && I(5).NearBranchTarget == guard.NearBranchTarget &&
            I(6).Mnemonic == Mnemonic.Cmp && Mem(I(6), 1, Register.EDX, Register.RCX) &&
            I(7).Mnemonic == Mnemonic.Jb &&
            I(8).Mnemonic == Mnemonic.Mov && Mem(I(8), 1, Register.RAX, Register.RAX) &&
            c[i0 + 9] == slow[0] &&
            I(10).Mnemonic == Mnemonic.Mov && I(10).Op0Register == Register.RCX && I(10).Op1Register == Register.RBX &&
            I(11).Mnemonic == Mnemonic.Mov && Mem(I(11), 1, Register.R8, Register.RAX) &&
            I(12).Mnemonic == Mnemonic.Mov && Mem(I(12), 1, Register.R8, Register.R8) &&
            I(13).Mnemonic == Mnemonic.Call && I(13).Op0Kind == OpKind.NearBranch64 &&
            fast[0].Ins.MemoryBase == Register.RCX && fast[0].Ins.MemoryIndex == Register.RDX;
        if (!ok) return null;

        var r = new MasteryRegion
        {
            StartRaw = c[i0].Raw, StartVA = I(0).IP, EndVA = c[iEnd].Ins.IP,
            FailVA = guard.NearBranchTarget, AddVA = I(13).NearBranchTarget, MethodInfoVA = I(0).IPRelativeMemoryAddress,
            VersionDisp = (int)I(1).MemoryDisplacement64, ItemsDisp = (int)I(2).MemoryDisplacement64,
            SizeDisp = (int)I(3).MemoryDisplacement64, LengthDisp = (int)I(6).MemoryDisplacement64,
            DataDisp = (int)fast[0].Ins.MemoryDisplacement64,
            Info1 = (int)I(8).MemoryDisplacement64, Info2 = (int)I(11).MemoryDisplacement64, Info3 = (int)I(12).MemoryDisplacement64
        };
        if (c[iEnd].Raw - r.StartRaw != r.Length) return null;

        // Nothing outside the blocks may jump into the middle of them.
        for (int k = 0; k < c.Count; k++)
        {
            if (k >= i0 && k < iEnd) continue;
            var ins = c[k].Ins;
            if ((ins.IsJmpShortOrNear || ins.IsJccShortOrNear) && ins.NearBranchTarget > r.StartVA && ins.NearBranchTarget < r.EndVA)
                return null;
        }
        return MasteryCode.Capacity(r) > n ? r : null;
    }

    /// <summary>The editor's own table of levels, written by an earlier save.</summary>
    List<CodeValue>? EditorLevels(byte[] file, List<Decoded> cctor)
    {
        foreach (var d in cctor)
        {
            var ins = d.Ins;
            if (ins.Mnemonic != Mnemonic.Lea || ins.Op0Register != Register.R9 || !ins.IsIPRelativeMemoryOperand) continue;
            long raw = LibCpp2IlMain.Binary!.MapVirtualAddressToRaw(ins.IPRelativeMemoryAddress);
            if (raw <= 0 || raw + MasteryCode.HeaderSize > file.Length || BitConverter.ToUInt32(file, (int)raw) != MasteryCode.Magic) continue;
            int count = BitConverter.ToInt32(file, (int)raw + 4), capacity = BitConverter.ToInt32(file, (int)raw + 8);
            if (capacity < 1 || capacity > MasteryCode.MostLevels || count < 1 || count > capacity ||
                raw + MasteryCode.HeaderSize + 4L * capacity > file.Length) return null;

            var list = new List<CodeValue>();
            for (int i = 0; i < capacity; i++)
            {
                var v = LevelValue(i);
                v.Sites.Add((raw + MasteryCode.HeaderSize + 4L * i, 4, 1));
                list.Add(v);
            }
            list.Add(new CodeValue { Path = LevelCountPath, Min = 1, Max = capacity, Sites = { (raw + 4, 4, 1) } });
            masteryTableInFile = true;
            return list;
        }
        return null;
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
            long value = v.Default;
            if (v.Sites.Count > 0) value = ReadSite(file, v.Sites[0]) / v.Sites[0].Factor;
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
        // A change saved earlier remembers the game's own value; an unsaved one only the value before it.
        var saved = MyChanges.Changes.FirstOrDefault(c => c.File == CodeFileName && c.Path == v.Path);
        if (saved != null) return saved.Original;
        if (masteryEntry != null && Changes.TryGetValue((masteryEntry.Key, v.Path), out var o)) return o;
        return ValueText(v.Field);
    }

    List<Row> MasteryRows()
    {
        var rows = new List<Row>();
        var levels = VisibleLevels();
        rows.Add(new Row { Kind = RowKind.Header, Owner = masteryEntry!, Label = $"Mastery levels  ({levels.Count} levels, 1 perk point each)" });

        var countValue = CodeValueAt(LevelCountPath);
        if (countValue != null)
        {
            rows.Add(new Row
            {
                Kind = RowKind.Number, Owner = masteryEntry!, Field = countValue.Field, Path = countValue.Path,
                Label = "Highest mastery level", Min = countValue.Min, Max = countValue.Max, RedrawAfterChange = true,
                Note = $"Normally {GameOriginal(countValue)}. 1 to {countValue.Max}. 1 perk point per level. " +
                       "New levels cost 100 XP more than the one before (change them below)"
            });
        }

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

    /// <summary>The levels the game will have: the first "Highest mastery level" of them.</summary>
    List<CodeValue> VisibleLevels()
    {
        var all = codeValues.Where(v => v.Level >= 0).OrderBy(v => v.Level);
        var count = CodeValueAt(LevelCountPath);
        return (count == null ? all.Where(v => v.Sites.Count > 0) : all.Take((int)IntValue(count.Field))).ToList();
    }

    string? ApplyMasteryMultiplier(string text)
    {
        if (!TryParseNumber(text, out double m)) return $"\"{text}\" is not a number.";
        if (m <= 0 || m > 100) return "Please enter a multiplier above 0 and at most 100 (for example 0.5 or 2).";
        foreach (var v in VisibleLevels())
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

        // The game's own code holds exactly its own levels. Anything else (another number of levels, or values for
        // levels it doesn't have) needs that code replaced by a loop over the editor's table.
        bool replaceCode = masteryRegion != null && !masteryTableInFile &&
                           codeValues.Any(v => v.Sites.Count == 0 && IntValue(v.Field) != v.Default);
        using (var fs = new FileStream(tmp, FileMode.Open, FileAccess.ReadWrite))
        {
            if (replaceCode)
            {
                var r = masteryRegion!;
                var values = codeValues.Where(v => v.Level >= 0).OrderBy(v => v.Level).Select(v => (int)IntValue(v.Field)).ToList();
                byte[] code = MasteryCode.Build(r, (int)IntValue(CodeValueAt(LevelCountPath)!.Field), values);
                fs.Position = r.StartRaw;
                fs.Write(code);
            }
            foreach (var v in codeValues)
            {
                if (replaceCode && (v.Level >= 0 || v.Path == LevelCountPath)) continue; // already in the new code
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
