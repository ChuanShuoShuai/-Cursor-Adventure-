// GVAS（Unreal SaveGame）存档解析与原地改写。
//
// 只支持 UE 5.4+ 的属性标签格式（5.8 / 5.9 存档实测）：
//   标签 = Name(FString) + 类型树(每层 FString + u32 子节点数) + Size(u32) + Flags(u8)
//          [+ ArrayIndex(u32)] [+ PropertyGuid(16B)]，随后是 Size 字节的值。
//   Flags: 0x01 带 ArrayIndex  0x02 带 PropertyGuid  0x10 BoolProperty 的值为 true。
//   类名后多 1 字节（5.4 起）。
// 数组内元素：Struct 直接是子属性列表（以 "None" 结束）；其余是裸标量。
// Map 值：u32(=0) + u32 count + 逐条 key/value。
// EnumProperty / StrProperty / NameProperty 的值是 FString。
//
// 修改器只改「等长的标量」（int / float / bool），所以写回是原地 patch：
// 不增删属性、不改任何 Size 字段，未改动的字节原样保留。

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace CursorAdventureTrainer;

public sealed class GvasException : Exception
{
    public GvasException(string message) : base(message) { }
}

internal sealed class TypeTree
{
    public string Name = "";
    public readonly List<TypeTree> Children = new();
}

public sealed class MapEntry
{
    public PropNode Key = null!;
    public PropNode Value = null!;
}

/// <summary>一个属性节点（或数组元素节点）。</summary>
public sealed class PropNode
{
    public string Name = "";
    public string LeafType = "";      // IntProperty / FloatProperty / BoolProperty / StructProperty / ArrayProperty / MapProperty / ...
    public string StructName = "";    // StructProperty 的结构名
    public int Flags;
    public int Size;
    public long TagStart = -1;
    public long FlagsOffset = -1;     // tag 内 Flags 字节的偏移（Bool 的值在这一字节的 0x10 位）
    public long ValueStart = -1;
    public long ValueEnd = -1;
    public long ScalarOffset = -1;    // 标量值在文件里的绝对偏移
    public object? Value;
    public object? Original;
    public List<PropNode>? Props;     // 自定义结构体的子属性
    public List<PropNode>? Items;     // 数组 / Set 的元素
    public List<MapEntry>? Map;       // Map 条目

    /// <summary>按名字找子属性：先精确匹配，再忽略大小写（新旧存档里有 Base/base、Exp/exp 两种写法）。</summary>
    public PropNode? Get(string name)
    {
        if (Props == null) return null;
        foreach (var p in Props)
            if (p.Name == name) return p;
        foreach (var p in Props)
            if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) return p;
        return null;
    }

    public int? IntValue => Value is int v ? v : null;
}

public sealed class GvasFile
{
    private static readonly HashSet<string> BuiltinStructs = new(StringComparer.Ordinal)
    {
        "Vector", "Vector2D", "Vector4", "Rotator", "Quat", "LinearColor", "Color", "Guid",
        "DateTime", "Timespan", "IntPoint", "IntVector", "Box", "Box2D", "Matrix", "Plane", "Transform",
    };

    // LWC（UE5）下这些内建结构占用的字节数，仅用于跳过（不支持编辑）。
    private static readonly Dictionary<string, int> BuiltinStructSizes = new(StringComparer.Ordinal)
    {
        ["Vector"] = 24, ["Vector2D"] = 16, ["Vector4"] = 32, ["Rotator"] = 24, ["Quat"] = 32,
        ["LinearColor"] = 16, ["Color"] = 4, ["Guid"] = 16, ["DateTime"] = 8, ["Timespan"] = 8,
        ["IntPoint"] = 8, ["IntVector"] = 12, ["Box"] = 49, ["Box2D"] = 33, ["Matrix"] = 128,
        ["Plane"] = 32, ["Transform"] = 80,
    };

    public byte[] Data = Array.Empty<byte>();
    public int SaveGameFileVersion;
    public int PackageVersionUE4;
    public int PackageVersionUE5;
    public int EngineMajor, EngineMinor, EnginePatch;
    public string EngineBranch = "";
    public string ClassName = "";
    public List<PropNode> Root = new();
    public List<PropNode> Scalars = new();
    public List<string> Warnings = new();

    public string EngineText => $"{EngineMajor}.{EngineMinor}.{EnginePatch}";

    // ---------------------------------------------------------------- 解析

    public static GvasFile Parse(byte[] data)
    {
        if (data.Length < 64) throw new GvasException("文件太小，不是有效的存档。");
        if (data[0] != (byte)'G' || data[1] != (byte)'V' || data[2] != (byte)'A' || data[3] != (byte)'S')
            throw new GvasException("文件头不是 GVAS（不是 Unreal SaveGame 文件）。");

        var f = new GvasFile { Data = data };
        var r = new Reader(data) { P = 4 };
        f.SaveGameFileVersion = r.I32();
        if (f.SaveGameFileVersion >= 3)
        {
            f.PackageVersionUE4 = r.I32();
            f.PackageVersionUE5 = r.I32();
        }
        else
        {
            f.PackageVersionUE4 = r.I32();
            f.PackageVersionUE5 = 0;
        }
        f.EngineMajor = r.U16();
        f.EngineMinor = r.U16();
        f.EnginePatch = r.U16();
        r.I32(); // changelist
        f.EngineBranch = r.FStr();

        int fmt = r.I32();
        if (fmt != 3)
            throw new GvasException("不支持的存档 CustomVersionFormat（" + fmt + "），无法安全解析。");
        int cvCount = r.I32();
        if (cvCount < 0 || cvCount > 100000) throw new GvasException("CustomVersion 数量异常。");
        r.Skip(cvCount * 20);

        f.ClassName = r.FStr();

        bool newTagFormat = f.EngineMajor > 5 || (f.EngineMajor == 5 && f.EngineMinor >= 4);
        if (!newTagFormat)
            throw new GvasException($"仅支持 UE 5.4 及以上引擎生成的存档（识别到 {f.EngineMajor}.{f.EngineMinor}）。");

        r.U8(); // 5.4+：类名后多 1 字节
        f.Root = f.ReadProps(r, data.Length);
        return f;
    }

    private static TypeTree ReadTypeTree(Reader r)
    {
        var t = new TypeTree { Name = r.FStr() };
        uint n = r.U32();
        if (n > 64) throw new GvasException("类型树子节点数异常 @" + r.P);
        for (uint i = 0; i < n; i++) t.Children.Add(ReadTypeTree(r));
        return t;
    }

    private List<PropNode> ReadProps(Reader r, long end)
    {
        var list = new List<PropNode>();
        while (r.P < end)
        {
            int save = r.P;
            string nm = r.FStr();
            if (nm == "None") break;
            r.P = save;
            list.Add(ReadProp(r));
        }
        return list;
    }

    private PropNode ReadProp(Reader r)
    {
        var n = new PropNode { TagStart = r.P };
        n.Name = r.FStr();
        var tree = ReadTypeTree(r);
        n.LeafType = tree.Name;
        uint size = r.U32();
        if (size > int.MaxValue) throw new GvasException("属性长度异常：" + n.Name);
        n.Size = (int)size;
        n.FlagsOffset = r.P;
        byte flags = r.U8();
        n.Flags = flags;
        if ((flags & 0x01) != 0) r.U32();   // array index
        if ((flags & 0x02) != 0) r.Skip(16); // property guid
        if ((flags & 0x04) != 0) throw new GvasException("属性扩展（extensions）暂不支持：" + n.Name);
        n.ValueStart = r.P;
        n.ValueEnd = (long)r.P + n.Size;

        ReadValue(r, n, tree);

        if (r.P != n.ValueEnd)
        {
            if (r.P > n.ValueEnd) throw new GvasException($"属性 {n.Name} 读取越界（{r.P} > {n.ValueEnd}）");
            r.P = (int)n.ValueEnd; // 未识别类型：整段跳过
        }
        return n;
    }

    private void ReadValue(Reader r, PropNode n, TypeTree tree)
    {
        switch (n.LeafType)
        {
            case "StructProperty":
                ReadStruct(r, n, tree);
                break;
            case "ArrayProperty":
                ReadArray(r, n, tree);
                break;
            case "SetProperty":
                ReadSet(r, n, tree);
                break;
            case "MapProperty":
                ReadMap(r, n, tree);
                break;
            case "BoolProperty":
                n.Value = (n.Flags & 0x10) != 0;
                n.Original = n.Value;
                Scalars.Add(n);
                break;
            case "IntProperty":
                n.ScalarOffset = r.P; n.Value = r.I32(); n.Original = n.Value; Scalars.Add(n);
                break;
            case "Int8Property":
                n.ScalarOffset = r.P; n.Value = (int)r.I8(); n.Original = n.Value; Scalars.Add(n);
                break;
            case "Int16Property":
                n.ScalarOffset = r.P; n.Value = (int)r.I16(); n.Original = n.Value; Scalars.Add(n);
                break;
            case "Int64Property":
                n.ScalarOffset = r.P; n.Value = r.I64(); n.Original = n.Value; Scalars.Add(n);
                break;
            case "UInt16Property":
                n.ScalarOffset = r.P; n.Value = (int)r.U16(); n.Original = n.Value; Scalars.Add(n);
                break;
            case "UInt32Property":
                n.ScalarOffset = r.P; n.Value = r.U32(); n.Original = n.Value; Scalars.Add(n);
                break;
            case "UInt64Property":
                n.ScalarOffset = r.P; n.Value = r.U64(); n.Original = n.Value; Scalars.Add(n);
                break;
            case "FloatProperty":
                n.ScalarOffset = r.P; n.Value = r.F32(); n.Original = n.Value; Scalars.Add(n);
                break;
            case "DoubleProperty":
                n.ScalarOffset = r.P; n.Value = r.F64(); n.Original = n.Value; Scalars.Add(n);
                break;
            case "ByteProperty":
                if (n.Size == 1)
                {
                    n.ScalarOffset = r.P; n.Value = (int)r.U8(); n.Original = n.Value; Scalars.Add(n);
                }
                else
                {
                    n.Value = r.FStr(); // 枚举型 ByteProperty 存的是名字
                }
                break;
            case "StrProperty":
            case "NameProperty":
            case "EnumProperty":
                n.Value = r.FStr();
                break;
            default:
                // 其余类型（对象引用、文本等）：不解析，按 Size 跳过
                r.P = checked((int)n.ValueEnd);
                break;
        }
    }

    private void ReadStruct(Reader r, PropNode n, TypeTree tree)
    {
        n.StructName = tree.Children.Count > 0 ? tree.Children[0].Name : "";
        if (BuiltinStructs.Contains(n.StructName))
        {
            r.P = checked((int)n.ValueEnd);
            return;
        }

        int mark = Scalars.Count;
        int save = r.P;
        try
        {
            n.Props = ReadProps(r, n.ValueEnd);
            if (r.P != n.ValueEnd) throw new GvasException("结构体长度不符：" + n.Name);
        }
        catch
        {
            // 未知的内建结构：整段当作不透明字节，不参与编辑（不影响其余字段的解析）
            Scalars.RemoveRange(mark, Scalars.Count - mark);
            n.Props = null;
            Warnings.Add("未识别的结构体按原始字节跳过：" + n.StructName + "（" + n.Name + "）");
            r.P = save;
            r.P = checked((int)n.ValueEnd);
        }
    }

    private void ReadArray(Reader r, PropNode n, TypeTree tree)
    {
        var inner = tree.Children.Count > 0 ? tree.Children[0] : null;
        int count = r.I32();
        if (count < 0 || count > 2_000_000) throw new GvasException("数组长度异常：" + n.Name);
        n.Items = new List<PropNode>(Math.Min(count, 64));
        for (int i = 0; i < count; i++)
            n.Items.Add(ReadArrayElement(r, inner, i));
    }

    private void ReadSet(Reader r, PropNode n, TypeTree tree)
    {
        var inner = tree.Children.Count > 0 ? tree.Children[0] : null;
        int count = r.I32();
        if (count < 0 || count > 2_000_000) throw new GvasException("Set 长度异常：" + n.Name);
        n.Items = new List<PropNode>(Math.Min(count, 64));
        for (int i = 0; i < count; i++)
            n.Items.Add(ReadArrayElement(r, inner, i));
    }

    private PropNode ReadArrayElement(Reader r, TypeTree? inner, int index)
    {
        string leaf = inner?.Name ?? "";
        var it = new PropNode { Name = "#" + index, LeafType = leaf, ValueStart = r.P };
        switch (leaf)
        {
            case "StructProperty":
                it.StructName = inner!.Children.Count > 0 ? inner.Children[0].Name : "";
                if (BuiltinStructSizes.TryGetValue(it.StructName, out int esz))
                {
                    r.Skip(esz);
                }
                else
                {
                    int mark = Scalars.Count;
                    try
                    {
                        it.Props = ReadProps(r, long.MaxValue);
                    }
                    catch
                    {
                        Scalars.RemoveRange(mark, Scalars.Count - mark);
                        throw;
                    }
                }
                break;
            case "IntProperty":
                it.ScalarOffset = r.P; it.Value = r.I32(); it.Original = it.Value; Scalars.Add(it);
                break;
            case "Int64Property":
                it.ScalarOffset = r.P; it.Value = r.I64(); it.Original = it.Value; Scalars.Add(it);
                break;
            case "Int8Property":
                it.ScalarOffset = r.P; it.Value = (int)r.I8(); it.Original = it.Value; Scalars.Add(it);
                break;
            case "Int16Property":
                it.ScalarOffset = r.P; it.Value = (int)r.I16(); it.Original = it.Value; Scalars.Add(it);
                break;
            case "UInt32Property":
                it.ScalarOffset = r.P; it.Value = r.U32(); it.Original = it.Value; Scalars.Add(it);
                break;
            case "FloatProperty":
                it.ScalarOffset = r.P; it.Value = r.F32(); it.Original = it.Value; Scalars.Add(it);
                break;
            case "DoubleProperty":
                it.ScalarOffset = r.P; it.Value = r.F64(); it.Original = it.Value; Scalars.Add(it);
                break;
            case "ByteProperty":
                it.ScalarOffset = r.P; it.Value = (int)r.U8(); it.Original = it.Value; Scalars.Add(it);
                break;
            case "BoolProperty":
                r.U8(); // 数组里的 bool 是 1 字节，不参与编辑
                break;
            case "NameProperty":
            case "StrProperty":
            case "EnumProperty":
                it.Value = r.FStr();
                break;
            default:
                throw new GvasException("不支持的数组元素类型：" + leaf + "（" + it.Name + "）");
        }
        it.ValueEnd = r.P;
        return it;
    }

    private void ReadMap(Reader r, PropNode n, TypeTree tree)
    {
        var kt = tree.Children.Count > 0 ? tree.Children[0] : null;
        var vt = tree.Children.Count > 1 ? tree.Children[1] : null;
        int a = r.I32();
        int count;
        if (a == 0) count = r.I32(); // 5.4+ 实测布局：u32(0) + u32 count
        else count = a;              // 兼容单 count 布局
        if (count < 0 || count > 2_000_000) throw new GvasException("Map 长度异常：" + n.Name);
        n.Map = new List<MapEntry>(Math.Min(count, 64));
        for (int i = 0; i < count; i++)
        {
            var key = ReadMapElem(r, kt, "key" + i);
            var val = ReadMapElem(r, vt, "val" + i);
            n.Map.Add(new MapEntry { Key = key, Value = val });
        }
    }

    private PropNode ReadMapElem(Reader r, TypeTree? t, string name)
    {
        string leaf = t?.Name ?? "";
        var node = new PropNode { Name = name, LeafType = leaf, ValueStart = r.P };
        switch (leaf)
        {
            case "NameProperty":
            case "StrProperty":
            case "EnumProperty":
                node.Value = r.FStr();
                break;
            case "BoolProperty":
                node.Value = r.U8() != 0;
                break;
            case "IntProperty":
                node.Value = r.I32();
                break;
            case "FloatProperty":
                node.Value = r.F32();
                break;
            case "DoubleProperty":
                node.Value = r.F64();
                break;
            case "StructProperty":
                node.StructName = t!.Children.Count > 0 ? t.Children[0].Name : "";
                if (BuiltinStructSizes.TryGetValue(node.StructName, out int esz)) r.Skip(esz);
                else node.Props = ReadProps(r, long.MaxValue);
                break;
            default:
                throw new GvasException("不支持的 Map 元素类型：" + leaf);
        }
        node.ValueEnd = r.P;
        return node;
    }

    // ---------------------------------------------------------------- 写回

    /// <summary>
    /// 把「已改动的标量」原地写回原始字节。没有任何改动时返回 null。
    /// 不改变文件长度，不触碰任何 Size 字段。
    /// </summary>
    public byte[]? BuildEditedBytes(out List<string> changes)
    {
        changes = new List<string>();
        byte[] bytes = (byte[])Data.Clone();
        bool dirty = false;

        foreach (var n in Scalars)
        {
            if (Equals(n.Value, n.Original)) continue;

            if (n.LeafType == "BoolProperty")
            {
                if (n.FlagsOffset < 0 || n.Value is not bool bv || n.Original is not bool ob) continue;
                byte f = bytes[n.FlagsOffset];
                byte nf = bv ? (byte)(f | 0x10) : (byte)(f & ~0x10);
                if (nf == f) continue;
                bytes[n.FlagsOffset] = nf;
                dirty = true;
                changes.Add($"{n.Name}: {ob} → {bv}");
                continue;
            }

            if (n.ScalarOffset < 0 || n.Value == null) continue;
            int off = checked((int)n.ScalarOffset);
            var span = bytes.AsSpan(off);

            switch (n.LeafType)
            {
                case "IntProperty": BinaryPrimitives.WriteInt32LittleEndian(span, Convert.ToInt32(n.Value)); break;
                case "Int8Property": span[0] = unchecked((byte)Convert.ToSByte(n.Value)); break;
                case "Int16Property": BinaryPrimitives.WriteInt16LittleEndian(span, Convert.ToInt16(n.Value)); break;
                case "Int64Property": BinaryPrimitives.WriteInt64LittleEndian(span, Convert.ToInt64(n.Value)); break;
                case "UInt16Property": BinaryPrimitives.WriteUInt16LittleEndian(span, Convert.ToUInt16(n.Value)); break;
                case "UInt32Property": BinaryPrimitives.WriteUInt32LittleEndian(span, Convert.ToUInt32(n.Value)); break;
                case "UInt64Property": BinaryPrimitives.WriteUInt64LittleEndian(span, Convert.ToUInt64(n.Value)); break;
                case "FloatProperty": BinaryPrimitives.WriteSingleLittleEndian(span, Convert.ToSingle(n.Value)); break;
                case "DoubleProperty": BinaryPrimitives.WriteDoubleLittleEndian(span, Convert.ToDouble(n.Value)); break;
                case "ByteProperty": span[0] = Convert.ToByte(n.Value); break;
                default: continue;
            }
            dirty = true;
            changes.Add($"{n.Name}: {n.Original} → {n.Value}");
        }

        return dirty ? bytes : null;
    }

    // ---------------------------------------------------------------- 读取器

    private sealed class Reader
    {
        public readonly byte[] D;
        public int P;

        public Reader(byte[] d) { D = d; P = 0; }

        public byte U8()
        {
            if (P + 1 > D.Length) throw new GvasException("读取越界 @" + P);
            return D[P++];
        }

        public sbyte I8()
        {
            if (P + 1 > D.Length) throw new GvasException("读取越界 @" + P);
            return unchecked((sbyte)D[P++]);
        }

        public ushort U16()
        {
            if (P + 2 > D.Length) throw new GvasException("读取越界 @" + P);
            ushort v = BinaryPrimitives.ReadUInt16LittleEndian(D.AsSpan(P, 2)); P += 2; return v;
        }

        public short I16()
        {
            if (P + 2 > D.Length) throw new GvasException("读取越界 @" + P);
            short v = BinaryPrimitives.ReadInt16LittleEndian(D.AsSpan(P, 2)); P += 2; return v;
        }

        public int I32()
        {
            if (P + 4 > D.Length) throw new GvasException("读取越界 @" + P);
            int v = BinaryPrimitives.ReadInt32LittleEndian(D.AsSpan(P, 4)); P += 4; return v;
        }

        public uint U32()
        {
            if (P + 4 > D.Length) throw new GvasException("读取越界 @" + P);
            uint v = BinaryPrimitives.ReadUInt32LittleEndian(D.AsSpan(P, 4)); P += 4; return v;
        }

        public long I64()
        {
            if (P + 8 > D.Length) throw new GvasException("读取越界 @" + P);
            long v = BinaryPrimitives.ReadInt64LittleEndian(D.AsSpan(P, 8)); P += 8; return v;
        }

        public ulong U64()
        {
            if (P + 8 > D.Length) throw new GvasException("读取越界 @" + P);
            ulong v = BinaryPrimitives.ReadUInt64LittleEndian(D.AsSpan(P, 8)); P += 8; return v;
        }

        public float F32()
        {
            if (P + 4 > D.Length) throw new GvasException("读取越界 @" + P);
            float v = BinaryPrimitives.ReadSingleLittleEndian(D.AsSpan(P, 4)); P += 4; return v;
        }

        public double F64()
        {
            if (P + 8 > D.Length) throw new GvasException("读取越界 @" + P);
            double v = BinaryPrimitives.ReadDoubleLittleEndian(D.AsSpan(P, 8)); P += 8; return v;
        }

        public void Skip(int n)
        {
            if (n < 0 || P + (long)n > D.Length) throw new GvasException("跳过越界 @" + P);
            P += n;
        }

        /// <summary>UE 的 FString：i32 长度；正数=ANSI（含结尾 0），负数=UTF-16（-长度 个 code unit，含结尾 0）。</summary>
        public string FStr()
        {
            int n = I32();
            if (n == 0) return "";
            if (n > 0)
            {
                if (n > 4_000_000 || P + (long)n > D.Length) throw new GvasException("FString 越界 @" + P);
                string s = Encoding.Latin1.GetString(D, P, n - 1);
                P += n;
                return s;
            }
            int c = -n;
            if (c > 4_000_000 || P + (long)c * 2 > D.Length) throw new GvasException("FString 越界 @" + P);
            string s2 = Encoding.Unicode.GetString(D, P, (c - 1) * 2);
            P += c * 2;
            return s2;
        }
    }
}
