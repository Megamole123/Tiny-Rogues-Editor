using Iced.Intel;
using static Iced.Intel.AssemblerRegisters;

namespace TinyRoguesEditor;

/// <summary>
/// Where the game's code fills its list of mastery levels (one "add this number" block per level), and the
/// details needed to replace those blocks with a short loop over a table, so the number of levels can change.
/// </summary>
record MasteryRegion
{
    public long StartRaw;
    public ulong StartVA, EndVA, FailVA, AddVA, MethodInfoVA;
    public int VersionDisp, ItemsDisp, SizeDisp, LengthDisp, DataDisp, Info1, Info2, Info3;
    public int Length => (int)(EndVA - StartVA);
}

static class MasteryCode
{
    /// <summary>Marks the editor's own table of mastery levels inside the game's code ("TRE1").</summary>
    public const uint Magic = 0x31455254;
    public const int HeaderSize = 16;   // magic, level count, room for levels, unused
    public const int CodeRoom = 0xC0;   // bytes kept for the loop in front of the table
    public const int MostLevels = 500;

    public static int TableOffset(MasteryRegion r) => (int)(((r.StartVA + CodeRoom + 15) & ~15UL) - r.StartVA);

    public static int Capacity(MasteryRegion r) =>
        Math.Min(MostLevels, (r.Length - TableOffset(r) - HeaderSize) / 4);

    sealed class Bytes : CodeWriter
    {
        public readonly List<byte> List = new();
        public override void WriteByte(byte value) => List.Add(value);
    }

    /// <summary>
    /// The replacement for the list-filling code: for i = 0 .. count-1, list.Add(table[i]) — done exactly the way
    /// the game's own code does it — then continue where the game's code continued. The rest of the space is the table.
    /// </summary>
    public static byte[] Build(MasteryRegion r, int count, IReadOnlyList<int> values)
    {
        int capacity = Capacity(r);
        if (count < 1 || count > capacity || values.Count != capacity) throw new Exception("Wrong number of mastery levels.");
        ulong tableVA = r.StartVA + (ulong)TableOffset(r);

        var a = new Assembler(64);
        var loop = a.CreateLabel();
        var fast = a.CreateLabel();
        var next = a.CreateLabel();
        var done = a.CreateLabel();
        a.xor(eax, eax);
        a.mov(__dword_ptr[rsp + 0x30], eax);                       // i = 0 (kept in this function's own home space)
        a.Label(ref loop);
        a.AddInstruction(Instruction.Create(Code.Lea_r64_m, Register.R9, new MemoryOperand(Register.RIP, (long)tableVA)));
        a.mov(eax, __dword_ptr[rsp + 0x30]);
        a.cmp(eax, __dword_ptr[r9 + 4]);                           // i < level count?
        a.jge(done);
        a.mov(edx, __dword_ptr[r9 + rax * 4 + HeaderSize]);        // the XP for this level
        a.inc(__dword_ptr[rbx + r.VersionDisp]);
        a.mov(rcx, __qword_ptr[rbx + r.ItemsDisp]);
        a.movsxd(r8, __dword_ptr[rbx + r.SizeDisp]);
        a.test(rcx, rcx);
        a.je(r.FailVA);
        a.cmp(r8d, __dword_ptr[rcx + r.LengthDisp]);
        a.jb(fast);
        a.AddInstruction(Instruction.Create(Code.Mov_r64_rm64, Register.RAX, new MemoryOperand(Register.RIP, (long)r.MethodInfoVA)));
        a.mov(rax, __qword_ptr[rax + r.Info1]);
        a.mov(r8, __qword_ptr[rax + r.Info2]);
        a.mov(r8, __qword_ptr[r8 + r.Info3]);
        a.mov(rcx, rbx);
        a.call(r.AddVA);                                           // list is full: the game's own "grow and add"
        a.jmp(next);
        a.Label(ref fast);
        a.lea(eax, __[r8 + 1]);
        a.mov(__dword_ptr[rbx + r.SizeDisp], eax);
        a.mov(__dword_ptr[rcx + r8 * 4 + r.DataDisp], edx);
        a.Label(ref next);
        a.inc(__dword_ptr[rsp + 0x30]);
        a.jmp(loop);
        a.Label(ref done);
        a.jmp(r.EndVA);                                            // carry on with the game's own code

        var w = new Bytes();
        a.Assemble(w, r.StartVA);
        int tableOffset = TableOffset(r);
        if (w.List.Count > tableOffset) throw new Exception("The new mastery code does not fit.");

        var region = new byte[r.Length];
        Array.Fill(region, (byte)0xCC);
        w.List.CopyTo(region);
        BitConverter.GetBytes(Magic).CopyTo(region, tableOffset);
        BitConverter.GetBytes(count).CopyTo(region, tableOffset + 4);
        BitConverter.GetBytes(capacity).CopyTo(region, tableOffset + 8);
        for (int i = 0; i < capacity; i++) BitConverter.GetBytes(values[i]).CopyTo(region, tableOffset + HeaderSize + i * 4);

        Check(region, w.List.Count, r, tableVA);
        return region;
    }

    /// <summary>Decodes the new code again and makes sure every address in it points where it should.</summary>
    static void Check(byte[] region, int codeLength, MasteryRegion r, ulong tableVA)
    {
        var dec = Decoder.Create(64, new ByteArrayCodeReader(region, 0, codeLength));
        dec.IP = r.StartVA;
        bool lea = false, info = false, call = false, end = false, fail = false;
        while (dec.IP < r.StartVA + (ulong)codeLength)
        {
            var ins = dec.Decode();
            if (ins.IsInvalid) throw new Exception("The new mastery code is not valid.");
            if (ins.IsIPRelativeMemoryOperand)
            {
                if (ins.IPRelativeMemoryAddress == tableVA) lea = true;
                else if (ins.IPRelativeMemoryAddress == r.MethodInfoVA) info = true;
                else throw new Exception("The new mastery code points somewhere unexpected.");
            }
            if (ins.IsCallNear) call |= ins.NearBranchTarget == r.AddVA;
            if (ins.IsJmpNear && ins.NearBranchTarget == r.EndVA) end = true;
            if (ins.IsJccShortOrNear && ins.NearBranchTarget == r.FailVA) fail = true;
            if ((ins.IsJmpShortOrNear || ins.IsJccShortOrNear || ins.IsCallNear) &&
                ins.NearBranchTarget != r.EndVA && ins.NearBranchTarget != r.FailVA && ins.NearBranchTarget != r.AddVA &&
                (ins.NearBranchTarget < r.StartVA || ins.NearBranchTarget >= r.StartVA + (ulong)codeLength))
                throw new Exception("The new mastery code jumps somewhere unexpected.");
        }
        if (!(lea && info && call && end && fail)) throw new Exception("The new mastery code is incomplete.");
    }
}
