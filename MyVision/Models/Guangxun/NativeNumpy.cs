using System;
using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace MyVision.Models.Guangxun;

// The field packages contain contiguous numeric arrays and fixed-length UTF-32 strings.
internal sealed class NativeNumpy
{
    internal string Descriptor { get; }
    internal int[] Shape { get; }
    internal byte[] Data { get; }
    NativeNumpy(string descriptor, int[] shape, byte[] data) => (Descriptor, Shape, Data) = (descriptor, shape, data);

    static int ByteSize(string type) => type switch
    {
        "|b1" or "|u1" or "|i1" => 1,
        "<i2" or "<u2" => 2,
        "<f4" or "<i4" or "<u4" => 4,
        "<f8" or "<i8" or "<u8" => 8,
        _ when type.StartsWith("<U", StringComparison.Ordinal) => checked(4 * int.Parse(type.AsSpan(2), CultureInfo.InvariantCulture)),
        _ => throw new InvalidDataException("不支持的 NumPy 数据类型 " + type)
    };

    internal static NativeNumpy Read(ZipArchive archive, string key)
    {
        var entry = archive.GetEntry(key + ".npy") ?? throw new InvalidDataException("模板缺少数组 " + key);
        using var reader = new BinaryReader(entry.Open());
        if (!reader.ReadBytes(6).AsSpan().SequenceEqual(new byte[] { 147, 78, 85, 77, 80, 89 }))
            throw new InvalidDataException("模板含无效 NPY 数组：" + key);
        int version = reader.ReadByte();
        reader.ReadByte();
        int length = version switch { 1 => reader.ReadUInt16(), 2 or 3 => reader.ReadInt32(), _ => throw new InvalidDataException("未知 NPY 版本") };
        if (length < 0 || length > 65536) throw new InvalidDataException("无效 NPY 头部长度");
        string header = Encoding.UTF8.GetString(reader.ReadBytes(length));
        var descriptor = Regex.Match(header, @"'descr'\s*:\s*'([^']+)'");
        var shape = Regex.Match(header, @"'shape'\s*:\s*\(([^)]*)\)");
        if (!descriptor.Success || !shape.Success || !Regex.IsMatch(header, @"'fortran_order'\s*:\s*False"))
            throw new InvalidDataException("模板数组须使用 C 行序布局：" + key);
        var dims = shape.Groups[1].Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(x => int.Parse(x, CultureInfo.InvariantCulture)).ToArray();
        string type = descriptor.Groups[1].Value;
        if (dims.Any(n => n < 0)) throw new InvalidDataException("无效模板数组形状");
        int count = dims.Aggregate(ByteSize(type), (a, b) => checked(a * b));
        int prefix = version == 1 ? 10 : 12;
        if (entry.Length != (long)prefix + length + count) throw new InvalidDataException("模板数组长度不匹配：" + key);
        var data = reader.ReadBytes(count);
        if (data.Length != count) throw new EndOfStreamException(key);
        return new(type, dims, data);
    }

    internal string Text() => Descriptor.StartsWith("<U", StringComparison.Ordinal) && Shape.Length == 0
        ? Encoding.UTF32.GetString(Data).TrimEnd('\0') : throw new InvalidDataException("需要模板字符串标量");

    internal double[] Doubles()
    {
        int stride = ByteSize(Descriptor);
        var values = new double[Data.Length / stride];
        for (int i = 0; i < values.Length; ++i)
        {
            var span = Data.AsSpan(i * stride);
            values[i] = Descriptor switch
            {
                "|b1" or "|u1" => span[0],
                "|i1" => (sbyte)span[0],
                "<i2" => BinaryPrimitives.ReadInt16LittleEndian(span),
                "<u2" => BinaryPrimitives.ReadUInt16LittleEndian(span),
                "<i4" => BinaryPrimitives.ReadInt32LittleEndian(span),
                "<u4" => BinaryPrimitives.ReadUInt32LittleEndian(span),
                "<i8" => BinaryPrimitives.ReadInt64LittleEndian(span),
                "<u8" => BinaryPrimitives.ReadUInt64LittleEndian(span),
                "<f4" => BinaryPrimitives.ReadSingleLittleEndian(span),
                "<f8" => BinaryPrimitives.ReadDoubleLittleEndian(span),
                _ => throw new InvalidDataException("需要模板数值数组")
            };
        }
        return values;
    }

    internal static void Write(ZipArchive archive, string key, string descriptor, int[] shape, byte[] data)
    {
        if (shape.Aggregate(ByteSize(descriptor), (a, b) => checked(a * b)) != data.Length)
            throw new InvalidDataException("待写入的模板数组尺寸不符：" + key);
        string dims = string.Join(", ", shape) + (shape.Length == 1 ? "," : "");
        string header = $"{{'descr': '{descriptor}', 'fortran_order': False, 'shape': ({dims}), }}";
        header += new string(' ', (64 - (10 + header.Length + 1) % 64) % 64) + "\n";
        using var writer = new BinaryWriter(archive.CreateEntry(key + ".npy", CompressionLevel.Fastest).Open());
        writer.Write(new byte[] { 147, 78, 85, 77, 80, 89, 1, 0 });
        writer.Write(checked((ushort)header.Length));
        writer.Write(Encoding.ASCII.GetBytes(header));
        writer.Write(data);
    }

    internal static void WriteText(ZipArchive archive, string key, string value)
    {
        var bytes = Encoding.UTF32.GetBytes(value);
        Write(archive, key, "<U" + bytes.Length / 4, Array.Empty<int>(), bytes);
    }
}
