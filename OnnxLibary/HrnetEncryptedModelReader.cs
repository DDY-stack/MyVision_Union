// .NET 8 reference reader, not a hardened secret-storage SDK.
// No production key is embedded. Resolve keys through a company-controlled loader.
using System;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;

namespace Company.ModelProtection;

public static class HrnetEncryptedModelReader
{
    private const int HeaderSize = 94;
    private const int TagSize = 16;

    public static byte[] ReadOnnx(string path, Func<uint, byte[]> resolveMasterKey)
    {
        ArgumentNullException.ThrowIfNull(resolveMasterKey);
        using var file = File.OpenRead(path);
        byte[] header = new byte[HeaderSize];
        if (file.Length < HeaderSize + TagSize)
            throw new InvalidDataException("Incomplete encrypted model.");
        file.ReadExactly(header);
        if (!header.AsSpan(0, 8).SequenceEqual("HRNENC01"u8) || header[8] != 1 || header[9] != 2)
            throw new InvalidDataException("Unsupported format/version/type: encrypted ONNX v1 required.");

        uint keyId = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(10, 4));
        ulong length = BinaryPrimitives.ReadUInt64LittleEndian(header.AsSpan(14, 8));
        if (length > int.MaxValue || (ulong)file.Length != length + HeaderSize + TagSize)
            throw new InvalidDataException("Invalid model length.");

        // The returned KEK is borrowed; this reader does not wipe a caller-owned key.
        byte[] masterKey = resolveMasterKey(keyId);
        if (masterKey == null || masterKey.Length != 32)
            throw new CryptographicException("AES-256 master key unavailable.");

        byte[] dataKey = new byte[32];
        byte[]? plaintext = null;
        try
        {
            using (var wrapping = new AesGcm(masterKey, TagSize))
            {
                wrapping.Decrypt(header.AsSpan(22, 12), header.AsSpan(34, 32),
                    header.AsSpan(66, 16), dataKey, header.AsSpan(0, 22));
            }
            byte[] ciphertext = new byte[(int)length];
            byte[] tag = new byte[TagSize];
            file.ReadExactly(ciphertext);
            file.ReadExactly(tag);
            if (file.ReadByte() != -1)
                throw new InvalidDataException("Unexpected trailing data.");

            plaintext = new byte[ciphertext.Length];
            using (var payload = new AesGcm(dataKey, TagSize))
            {
                payload.Decrypt(header.AsSpan(82, 12), ciphertext, tag, plaintext, header);
            }
            return plaintext;
        }
        catch
        {
            if (plaintext != null)
                CryptographicOperations.ZeroMemory(plaintext);
            throw; // Authentication failure must never fall back to plaintext parsing.
        }
        finally
        {
            CryptographicOperations.ZeroMemory(dataKey);
        }
    }
}
