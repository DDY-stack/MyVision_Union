using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;

namespace MyVision.Models.Guangxun;

/// <summary>Reads numeric state_dict ZIPs as data. Symbols in data.pkl are matched to known
/// tensor layouts; none are resolved to executable types or invoked.</summary>
internal sealed class GxTorchArchive : IDisposable
{
    readonly ZipArchive archive;
    public IReadOnlyDictionary<string, GxTorchTensor> Tensors { get; }

    public GxTorchArchive(string path)
    {
        archive = ZipFile.OpenRead(path);
        try
        {
            var entries = archive.Entries.ToDictionary(e => e.FullName, StringComparer.Ordinal);
            var candidates = entries.Values.Where(e => e.Name == "data.pkl").ToArray();
            if (candidates.Length != 1) throw Invalid("缺少唯一的 data.pkl");
            var manifest = candidates[0];
            if (manifest.Length > 64L * 1024 * 1024) throw Invalid("张量清单过大");
            string prefix = manifest.FullName[..^"data.pkl".Length];
            bool littleEndian = true;
            if (entries.TryGetValue(prefix + "byteorder", out var order))
            {
                if (order.Length > 8) throw Invalid("未知字节序");
                using var reader = new StreamReader(order.Open(), Encoding.ASCII);
                littleEndian = reader.ReadToEnd().Trim() switch { "little" => true, "big" => false, _ => throw Invalid("未知字节序") };
            }
            using var input = manifest.Open();
            var manifestBytes = new byte[(int)manifest.Length];
            input.ReadExactly(manifestBytes);
            if (input.ReadByte() >= 0) throw Invalid("清单长度与 ZIP 记录不匹配");
            using var bytes = new MemoryStream(manifestBytes, writable: false);
            var parser = new TensorPickle(bytes, entries, prefix, littleEndian);
            var dict = parser.Read();
            if (dict.GetValueOrDefault("state_dict") is Dictionary<string, object> nested) dict = nested;
            var tensors = dict.Where(e => e.Value is GxTorchTensor).ToDictionary(e => e.Key, e => (GxTorchTensor)e.Value, StringComparer.Ordinal);
            if (tensors.Count == 0) throw Invalid("state_dict 没有数值张量");
            Tensors = tensors;
        }
        catch { archive.Dispose(); throw; }
    }

    public void Dispose() => archive.Dispose();
    internal static InvalidDataException Invalid(string reason) => new("不支持或损坏的 PyTorch 张量包：" + reason);

    sealed record Symbol(string Module, string Name);
    sealed record Storage(ZipArchiveEntry Entry, string DType, long Length);

    sealed class TensorPickle(Stream input, Dictionary<string, ZipArchiveEntry> entries, string prefix, bool littleEndian)
    {
        static readonly UTF8Encoding Utf8 = new(false, true);
        static readonly object marker = new();
        readonly BinaryReader reader = new(input, Utf8, leaveOpen: true);
        readonly List<object> stack = new();
        readonly Dictionary<int, object> memo = new();

        public Dictionary<string, object> Read()
        {
            while (input.Position < input.Length)
            {
                byte op = reader.ReadByte();
                switch (op)
                {
                    case 0x80: if (reader.ReadByte() is < 2 or > 5) throw Invalid("未知 pickle 版本"); break;
                    case 0x95: if (reader.ReadUInt64() > (ulong)(input.Length - input.Position)) throw Invalid("帧越界"); break;
                    case (byte)'(': stack.Add(marker); break;
                    case (byte)'}': stack.Add(new Dictionary<string, object>(StringComparer.Ordinal)); break;
                    case (byte)']': stack.Add(new List<object>()); break;
                    case (byte)')': stack.Add(Array.Empty<object>()); break;
                    case (byte)'t': stack.Add(PopMark()); break;
                    case 0x85: stack.Add(PopItems(1)); break;
                    case 0x86: stack.Add(PopItems(2)); break;
                    case 0x87: stack.Add(PopItems(3)); break;
                    case (byte)'X': stack.Add(Text(reader.ReadUInt32())); break;
                    case 0x8c: stack.Add(Text(reader.ReadByte())); break;
                    case 0x8d: stack.Add(Text(reader.ReadUInt64())); break;
                    case (byte)'K': stack.Add((long)reader.ReadByte()); break;
                    case (byte)'M': stack.Add((long)reader.ReadUInt16()); break;
                    case (byte)'J': stack.Add((long)reader.ReadInt32()); break;
                    case 0x8a: stack.Add(LongInteger(reader.ReadByte())); break;
                    case 0x8b: stack.Add(LongInteger(reader.ReadInt32())); break;
                    case (byte)'G': stack.Add(BitConverter.Int64BitsToDouble(BinaryPrimitives.ReverseEndianness(reader.ReadInt64()))); break;
                    case (byte)'N': stack.Add(null); break;
                    case 0x88: stack.Add(true); break;
                    case 0x89: stack.Add(false); break;
                    case (byte)'q': memo[reader.ReadByte()] = Top(); break;
                    case (byte)'r': memo[reader.ReadInt32()] = Top(); break;
                    case 0x94: memo.Add(memo.Count, Top()); break;
                    case (byte)'h': stack.Add(memo[reader.ReadByte()]); break;
                    case (byte)'j': stack.Add(memo[reader.ReadInt32()]); break;
                    case (byte)'c': stack.Add(AllowedSymbol(Line(), Line())); break;
                    case 0x93:
                    {
                        string name = AsString(Pop()), module = AsString(Pop());
                        stack.Add(AllowedSymbol(module, name)); break;
                    }
                    case (byte)'Q': stack.Add(LoadStorage(Tuple(Pop()))); break;
                    case (byte)'R':
                    {
                        var args = Tuple(Pop());
                        var symbol = Pop() as Symbol ?? throw Invalid("未知构造数据");
                        stack.Add(Decode(symbol, args)); break;
                    }
                    case (byte)'s':
                    {
                        var value = Pop(); string key = AsString(Pop()); Dict(Top()).Add(key, value); break;
                    }
                    case (byte)'u':
                    {
                        var items = PopMark(); var target = Dict(Top());
                        if (items.Length % 2 != 0) throw Invalid("字典键值不成对");
                        for (int i = 0; i < items.Length; i += 2) target.Add(AsString(items[i]), items[i + 1]);
                        break;
                    }
                    case (byte)'a':
                    {
                        var value = Pop(); List(Top()).Add(value); break;
                    }
                    case (byte)'e':
                    {
                        var values = PopMark(); List(Top()).AddRange(values); break;
                    }
                    case (byte)'b': // state_dict OrderedDict carries PyTorch's version map as an attribute.
                    {
                        var attrs = Dict(Pop()); _ = Dict(Top());
                        if (attrs.Keys.Any(k => k != "_metadata")) throw Invalid("未知 state_dict 属性");
                        break;
                    }
                    case (byte)'.':
                        if (stack.Count != 1 || input.Position != input.Length) throw Invalid("清单结尾无效");
                        return Dict(Pop());
                    default: throw Invalid($"不接受的清单标签 0x{op:X2}");
                }
                if (stack.Count > 1_000_000 || memo.Count > 1_000_000) throw Invalid("清单项目过多");
            }
            throw Invalid("缺少清单结束标记");
        }

        Storage LoadStorage(object[] id)
        {
            if (id.Length != 5 || id[0] as string != "storage" || id[1] is not Symbol { Module: "torch" } type ||
                id[2] is not string key || id[3] is not string || id[4] is not long count || count < 0 ||
                key.Length == 0 || key.Length > 80 || key.Any(c => c < '0' || c > '9')) throw Invalid("存储引用无效");
            string dtype = type.Name[..^"Storage".Length];
            int elementSize = GxTorchTensor.SizeOf(dtype);
            if (!entries.TryGetValue(prefix + "data/" + key, out var entry) || entry.Length != checked(count * elementSize))
                throw Invalid("数据成员长度不匹配 " + key);
            return new(entry, dtype, count);
        }

        object Decode(Symbol symbol, object[] args)
        {
            if (symbol == new Symbol("collections", "OrderedDict") && args.Length == 0)
                return new Dictionary<string, object>(StringComparer.Ordinal);
            if (symbol.Module != "torch._utils") throw Invalid("无效的数据构造类型");
            if (symbol.Name == "_rebuild_parameter" && args is [GxTorchTensor value, bool, Dictionary<string, object>]) return value;
            if (symbol.Name is "_rebuild_tensor" or "_rebuild_tensor_v2" && args.Length >= 4 &&
                args[0] is Storage storage && args[1] is long offset)
            {
                bool argsOk = symbol.Name == "_rebuild_tensor" ? args.Length == 4
                    : args.Length is 6 or 7 && args[4] is bool && args[5] is Dictionary<string, object> &&
                      (args.Length == 6 || args[6] is Dictionary<string, object> metadata && metadata.Count == 0);
                if (!argsOk) throw Invalid("张量构造参数不匹配");
                return new GxTorchTensor(storage.Entry, storage.DType, storage.Length, offset, Dimensions(args[2]), Dimensions(args[3]), littleEndian);
            }
            throw Invalid("未知张量编码 " + symbol.Name);
        }

        static Symbol AllowedSymbol(string module, string name)
        {
            if (module == "collections" && name == "OrderedDict" ||
                module == "torch._utils" && name is "_rebuild_tensor" or "_rebuild_tensor_v2" or "_rebuild_parameter")
                return new(module, name);
            if (module == "torch" && name.EndsWith("Storage", StringComparison.Ordinal))
            { _ = GxTorchTensor.SizeOf(name[..^"Storage".Length]); return new(module, name); }
            throw Invalid($"清单类型 {module}.{name} 不是数值张量数据");
        }

        static long[] Dimensions(object value) => Tuple(value).Select(x => x is long n && n >= 0 ? n : throw Invalid("张量维度或步长无效")).ToArray();
        static object[] Tuple(object value) => value as object[] ?? throw Invalid("预期元组");
        static Dictionary<string, object> Dict(object value) => value as Dictionary<string, object> ?? throw Invalid("预期字典");
        static List<object> List(object value) => value as List<object> ?? throw Invalid("预期列表");
        static string AsString(object value) => value as string ?? throw Invalid("预期字符串");
        object Top() => stack.Count > 0 ? stack[^1] : throw Invalid("清单栈为空");
        object Pop() { object value = Top(); stack.RemoveAt(stack.Count - 1); return value; }
        object[] PopItems(int count)
        {
            if (count < 0 || count > stack.Count) throw Invalid("清单栈长度无效");
            object[] items = stack.GetRange(stack.Count - count, count).ToArray();
            stack.RemoveRange(stack.Count - count, count);
            return items;
        }
        object[] PopMark()
        {
            int start = stack.LastIndexOf(marker);
            if (start < 0) throw Invalid("缺少清单边界");
            var items = PopItems(stack.Count - start - 1);
            stack.RemoveAt(start);
            return items;
        }
        string Text(ulong size)
        {
            if (size > 8 * 1024 * 1024 || size > (ulong)(input.Length - input.Position)) throw Invalid("字符串过长");
            return Utf8.GetString(reader.ReadBytes((int)size));
        }
        long LongInteger(int size)
        {
            if (size is < 0 or > 8 || size > input.Length - input.Position) throw Invalid("整数长度无效");
            return (long)new BigInteger(reader.ReadBytes(size));
        }
        string Line()
        {
            Span<byte> buffer = stackalloc byte[128];
            for (int i = 0; i < buffer.Length; i++)
            {
                byte b = reader.ReadByte();
                if (b == 10) return Utf8.GetString(buffer[..i]);
                buffer[i] = b;
            }
            throw Invalid("清单符号过长");
        }
    }
}

internal sealed class GxTorchTensor
{
    readonly ZipArchiveEntry entry;
    readonly long offset;
    readonly long[] strides;
    readonly bool contiguous, bigEndian;
    readonly int itemSize;
    public string DType { get; }
    public long[] Shape { get; }
    public long Count { get; }

    internal GxTorchTensor(ZipArchiveEntry entry, string dtype, long storageLength, long offset, long[] shape, long[] strides, bool littleEndian)
    {
        this.entry = entry; this.offset = offset; this.strides = strides;
        DType = dtype; Shape = shape; bigEndian = !littleEndian; itemSize = SizeOf(dtype);
        if (shape.Length != strides.Length || shape.Length > 32 || offset < 0 || offset > storageLength)
            throw GxTorchArchive.Invalid("张量形状或偏移无效");
        long span = offset, count = 1;
        contiguous = true;
        checked
        {
            for (int i = shape.Length - 1; i >= 0; i--)
            {
                if (shape[i] > 1 && strides[i] != count) contiguous = false;
                span += Math.Max(0, shape[i] - 1) * strides[i];
                count *= shape[i];
            }
        }
        if (count != 0 && span >= storageLength) throw GxTorchArchive.Invalid("张量视图超出存储范围");
        Count = count;
    }

    internal static int SizeOf(string type) => type switch
    {
        "Byte" or "Char" or "Bool" => 1,
        "Short" or "Half" or "BFloat16" => 2,
        "Int" or "Float" => 4,
        "Double" or "Long" => 8,
        _ => throw GxTorchArchive.Invalid("不支持的张量数据类型 " + type)
    };

    public byte[] ReadRawBytes()
    {
        byte[] data = new byte[checked((int)(Count * itemSize))]; ReadRaw(data); return data;
    }

    public void CopyRawTo(Stream output)
    {
        if (Count == 0) return;
        if (!contiguous)
        {
            using var source = entry.Open();
            Skip(source, checked(offset * itemSize));
            var blocks = StridedBlocks();
            var storage = new byte[blocks.SourceBytes];
            var reordered = new byte[checked(blocks.SourceOffsets.Length * itemSize)];
            for (long i = 0; i < blocks.Repeats; i++)
            {
                ReadStridedBlock(source, storage, blocks.SourceOffsets, reordered);
                output.Write(reordered);
                if (i + 1 < blocks.Repeats) Skip(source, blocks.GapBytes);
            }
            return;
        }
        using var input = entry.Open();
        Skip(input, checked(offset * itemSize));
        byte[] buffer = new byte[81920];
        long remaining = checked(Count * itemSize);
        while (remaining > 0)
        {
            var block = buffer.AsSpan(0, (int)Math.Min(remaining, buffer.Length));
            input.ReadExactly(block);
            NormalizeByteOrder(block);
            output.Write(block);
            remaining -= block.Length;
        }
    }

    public float[] ReadFloats()
    {
        var values = new float[checked((int)Count)];
        if (DType == "Float") { ReadTyped(values); return values; }
        var raw = ReadRawBytes();
        for (int i = 0; i < values.Length; i++)
        {
            var item = raw.AsSpan(i * itemSize, itemSize);
            values[i] = DType switch
            {
                "Half" => (float)BinaryPrimitives.ReadHalfLittleEndian(item),
                "BFloat16" => BitConverter.Int32BitsToSingle((int)BinaryPrimitives.ReadUInt16LittleEndian(item) << 16),
                "Double" => (float)BinaryPrimitives.ReadDoubleLittleEndian(item),
                _ => Integer(item)
            };
        }
        return values;
    }

    public long[] ReadInt64s()
    {
        var values = new long[checked((int)Count)];
        if (DType == "Long") { ReadTyped(values); return values; }
        var raw = ReadRawBytes();
        for (int i = 0; i < values.Length; i++) values[i] = Integer(raw.AsSpan(i * itemSize, itemSize));
        return values;
    }

    long Integer(ReadOnlySpan<byte> item) => DType switch
    {
        "Long" => BinaryPrimitives.ReadInt64LittleEndian(item),
        "Int" => BinaryPrimitives.ReadInt32LittleEndian(item),
        "Short" => BinaryPrimitives.ReadInt16LittleEndian(item),
        "Byte" or "Bool" => item[0], "Char" => (sbyte)item[0],
        _ => throw GxTorchArchive.Invalid("期望整数张量")
    };

    void ReadRaw(Span<byte> destination)
    {
        if (destination.Length == 0) return;
        using var stream = entry.Open();
        Skip(stream, checked(offset * itemSize));
        if (contiguous) { stream.ReadExactly(destination); NormalizeByteOrder(destination); }
        else
        {
            var blocks = StridedBlocks();
            var storage = new byte[blocks.SourceBytes];
            int bytes = checked(blocks.SourceOffsets.Length * itemSize);
            for (int dst = 0; dst < destination.Length; dst += bytes)
            {
                ReadStridedBlock(stream, storage, blocks.SourceOffsets, destination.Slice(dst, bytes));
                if (dst < destination.Length - bytes) Skip(stream, blocks.GapBytes);
            }
        }
    }

    // PyTorch matrix inversion commonly saves an N×C×C tensor as N column-major matrices.
    // Decode one matrix at a time so large PaDiM packages need no second full-size covariance array.
    (long Repeats, int SourceBytes, long GapBytes, int[] SourceOffsets) StridedBlocks()
    {
        long span = 1;
        for (int i = 1; i < Shape.Length; i++) span = checked(span + (Shape[i] - 1) * strides[i]);
        bool split = Shape.Length > 1 && Shape[0] > 1 && strides[0] >= span;
        long repeats = split ? Shape[0] : 1;
        if (!split) span = checked(span + (Shape[0] - 1) * strides[0]);
        var offsets = new int[checked((int)(Count / repeats))];
        for (int element = 0; element < offsets.Length; element++)
        {
            long index = element, src = 0;
            for (int i = Shape.Length - 1; i >= (split ? 1 : 0); i--)
            { src += (index % Shape[i]) * strides[i]; index /= Shape[i]; }
            offsets[element] = checked((int)(src * itemSize));
        }
        return (repeats, checked((int)(span * itemSize)), split ? checked((strides[0] - span) * itemSize) : 0, offsets);
    }

    void ReadStridedBlock(Stream stream, byte[] storage, int[] offsets, Span<byte> destination)
    {
        stream.ReadExactly(storage);
        for (int i = 0; i < offsets.Length; i++)
            storage.AsSpan(offsets[i], itemSize).CopyTo(destination.Slice(i * itemSize, itemSize));
        NormalizeByteOrder(destination);
    }

    void ReadTyped<T>(T[] result) where T : unmanaged
    {
        if (result.Length == 0) return;
        using var stream = entry.Open();
        Skip(stream, checked(offset * itemSize));
        if (contiguous)
        {
            for (int index = 0; index < result.Length;)
            {
                int count = Math.Min(1_048_576, result.Length - index);
                var block = MemoryMarshal.AsBytes(result.AsSpan(index, count));
                stream.ReadExactly(block); NormalizeByteOrder(block); index += count;
            }
        }
        else
        {
            var blocks = StridedBlocks();
            var storage = new byte[blocks.SourceBytes];
            int count = blocks.SourceOffsets.Length;
            for (int index = 0; index < result.Length; index += count)
            {
                ReadStridedBlock(stream, storage, blocks.SourceOffsets, MemoryMarshal.AsBytes(result.AsSpan(index, count)));
                if (index < result.Length - count) Skip(stream, blocks.GapBytes);
            }
        }
    }

    void NormalizeByteOrder(Span<byte> destination)
    {
        if (bigEndian && itemSize > 1)
            for (int i = 0; i < destination.Length; i += itemSize) destination.Slice(i, itemSize).Reverse();
    }

    static void Skip(Stream input, long bytes)
    {
        if (bytes == 0) return;
        if (input.CanSeek) { input.Seek(bytes, SeekOrigin.Begin); return; }
        Span<byte> buffer = stackalloc byte[8192];
        while (bytes > 0)
        {
            int size = (int)Math.Min(bytes, buffer.Length); input.ReadExactly(buffer[..size]); bytes -= size;
        }
    }
}
