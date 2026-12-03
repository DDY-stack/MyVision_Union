using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace MyVision.Models.Guangxun;

/// <summary>Writes a dynamic-spatial ResNet feature extractor from the supplied timm safetensors.</summary>
internal static class NativeAnomalyBackbone
{
    private sealed class Proto(Stream output)
    {
        internal void Varint(ulong value)
        {
            while (value >= 128) { output.WriteByte((byte)(value | 128)); value >>= 7; }
            output.WriteByte((byte)value);
        }
        internal void Int(int field, long value)
        {
            Varint((uint)(field << 3));
            Varint((ulong)value);
        }
        internal void Header(int field, long length)
        {
            Varint((uint)((field << 3) | 2));
            Varint((ulong)length);
        }
        internal void Text(int field, string value)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(value);
            Header(field, bytes.Length);
            output.Write(bytes);
        }
        internal void Message(int field, Action<Proto> write)
        {
            using var nested = new MemoryStream();
            write(new Proto(nested));
            Header(field, nested.Length);
            nested.WriteTo(output);
        }
    }

    internal static void Export(string path, string destination, string expected, int stages = 3)
    {
        using var source = File.OpenRead(path);
        Span<byte> size = stackalloc byte[8];
        source.ReadExactly(size);
        long headerSize = BinaryPrimitives.ReadInt64LittleEndian(size);
        if (headerSize <= 0 || headerSize > Math.Min(source.Length - 8, 16_777_216))
            throw new InvalidDataException("特征骨干 safetensors 文件头无效。");
        byte[] header = new byte[(int)headerSize];
        source.ReadExactly(header);
        using var json = JsonDocument.Parse(header);
        var tensors = json.RootElement;
        bool wide = tensors.TryGetProperty("layer1.0.conv3.weight", out _);
        string actual = wide ? "wide_resnet50_2" : "resnet18";
        if (expected != actual || tensors.GetProperty("layer1.0.conv1.weight").GetProperty("shape")[0].GetInt32() != (wide ? 128 : 64) ||
            tensors.TryGetProperty(wide ? "layer3.6.conv1.weight" : "layer1.2.conv1.weight", out _))
            throw new InvalidDataException($"预训练权重与配置的 {expected} 骨干结构不符。");
        var blockCounts = wide ? new[] { 3, 4, 6 } : new[] { 2, 2, 2 };
        int baseChannels = wide ? 256 : 64;
        var required = new HashSet<string>(StringComparer.Ordinal);
        string scratch = Path.Combine(Path.GetDirectoryName(destination)!, Path.GetRandomFileName());
        using var graphStream = new FileStream(scratch, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
                                                81920, FileOptions.DeleteOnClose);
        var graph = new Proto(graphStream);
        graph.Text(2, "timm_resnet_features");
        void Value(int field, string name, int channels) => graph.Message(field, value =>
        {
            value.Text(1, name);
            value.Message(2, type => type.Message(1, tensor =>
            {
                tensor.Int(1, 1); // FLOAT
                tensor.Message(2, shape =>
                {
                    shape.Message(1, dim => dim.Int(1, 1));
                    shape.Message(1, dim => dim.Int(1, channels));
                    shape.Message(1, dim => dim.Text(2, name + "_height"));
                    shape.Message(1, dim => dim.Text(2, name + "_width"));
                });
            }));
        });
        Value(11, "image", 3);
        string Node(string op, string output, string[] inputs, params (string Name, int[] List)[] attributes)
        {
            graph.Message(1, node =>
            {
                foreach (string input in inputs) node.Text(1, input);
                node.Text(2, output);
                node.Text(3, output);
                node.Text(4, op);
                foreach (var attr in attributes) node.Message(5, a =>
                {
                    a.Text(1, attr.Name);
                    a.Int(20, 7); // AttributeProto.INTS
                    foreach (int number in attr.List) a.Int(8, number);
                });
            });
            return output;
        }
        string Weight(string key)
        {
            if (!tensors.TryGetProperty(key, out _)) throw new InvalidDataException("骨干缺少权重 " + key);
            required.Add(key);
            return key;
        }
        string Conv(string input, string name, int kernel, int stride)
        {
            int pad = kernel / 2;
            return Node("Conv", name, [input, Weight(name + ".weight")],
                ("strides", [stride, stride]), ("pads", [pad, pad, pad, pad]));
        }
        string BatchNorm(string input, string name) => Node("BatchNormalization", name,
            [input, Weight(name + ".weight"), Weight(name + ".bias"),
             Weight(name + ".running_mean"), Weight(name + ".running_var")]);
        string Relu(string input) => Node("Relu", input + "_relu", [input]);

        string current = Relu(BatchNorm(Conv("image", "conv1", 7, 2), "bn1"));
        current = Node("MaxPool", "pool", [current], ("kernel_shape", [3,3]),
                       ("pads", [1,1,1,1]), ("strides", [2,2]));
        for (int stage = 1; stage <= stages; stage++)
        {
            for (int b = 0; b < blockCounts[stage - 1]; b++)
            {
                string prefix = $"layer{stage}.{b}.";
                int stride = stage > 1 && b == 0 ? 2 : 1;
                string skip = current;
                string conv = Conv(current, prefix + "conv1", wide ? 1 : 3, wide ? 1 : stride);
                current = Relu(BatchNorm(conv, prefix + "bn1"));
                current = BatchNorm(Conv(current, prefix + "conv2", 3, wide ? stride : 1), prefix + "bn2");
                if (wide) current = BatchNorm(Conv(Relu(current), prefix + "conv3", 1, 1), prefix + "bn3");
                if (b == 0 && (wide || stride != 1))
                    skip = BatchNorm(Conv(skip, prefix + "downsample.0", 1, stride), prefix + "downsample.1");
                current = Relu(Node("Add", prefix + "sum", [current, skip]));
            }
            current = Node("Identity", "layer" + stage, [current]);
            Value(12, current, baseChannels << (stage - 1));
        }
        byte[] buffer = new byte[81920];
        foreach (string name in required)
        {
            var t = tensors.GetProperty(name);
            long[] dims = t.GetProperty("shape").EnumerateArray().Select(x => x.GetInt64()).ToArray();
            long count = dims.Aggregate(1L, (product, dim) => checked(product * dim));
            var bounds = t.GetProperty("data_offsets");
            long offset = bounds[0].GetInt64(), bytes = checked(count * sizeof(float));
            if (t.GetProperty("dtype").GetString() != "F32" || dims.Any(x => x <= 0) || offset < 0 ||
                bounds[1].GetInt64() - offset != bytes || bounds[1].GetInt64() > source.Length - 8 - headerSize)
                throw new InvalidDataException("骨干张量的类型、形状或长度不符：" + name);
            using var prefix = new MemoryStream();
            var tensor = new Proto(prefix);
            foreach (long dim in dims) tensor.Int(1, dim);
            tensor.Int(2, 1);
            tensor.Text(8, name);
            tensor.Header(9, bytes);
            graph.Header(5, checked(prefix.Length + bytes));
            prefix.WriteTo(graphStream);
            source.Position = checked(headerSize + 8 + offset);
            for (long remaining = bytes; remaining > 0;)
            {
                int n = (int)Math.Min(buffer.Length, remaining);
                source.ReadExactly(buffer, 0, n);
                graphStream.Write(buffer, 0, n);
                remaining -= n;
            }
        }
        using var outputFile = File.Create(destination);
        var model = new Proto(outputFile);
        model.Int(1, 8); // ONNX IR v8, opset 13
        model.Text(2, "MyVision");
        model.Message(8, opset => opset.Int(2, 13));
        model.Header(7, graphStream.Length);
        graphStream.Position = 0;
        graphStream.CopyTo(outputFile);
    }
}
