using System;
using System.IO;
using System.Security.Cryptography;

internal static class CachedBundleDelta
{
    // Keep in sync with MAX_BUNDLE_BYTES in the package builder.
    private const int MaximumSize = 192 * 1024 * 1024;

    internal static void Apply(string cachedPath, string digest, string deltaPath, string destination)
    {
        byte[] source;
        try
        {
            source = CanonicalBundle(cachedPath);
            using (var sha = SHA256.Create())
            {
                string actual = BitConverter.ToString(sha.ComputeHash(source)).Replace("-", "");
                if (!String.Equals(actual, digest, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("A downloaded game bundle differs from the supported build.");
            }
        }
        catch (IOException error)
        {
            throw new InvalidOperationException(
                "Setup could not read the required Japanese game data. Close the game and retry setup.", error);
        }
        catch (InvalidDataException error)
        {
            throw new InvalidOperationException(
                "A downloaded Japanese bundle failed verification (" + Path.GetFileName(deltaPath) +
                "). Finish downloading in the Japanese game, then close it and retry setup.", error);
        }

        ApplyCommands(source, deltaPath, destination);
    }

    // Stock JSON files can shift at every edit. Reuse matching byte ranges from
    // the verified local file without interpreting it as a compressed bundle.
    internal static void ApplyStock(string original, string deltaPath, string destination)
    {
        if (new FileInfo(original).Length > MaximumSize)
            throw new InvalidDataException("Unsupported catalog size.");
        ApplyCommands(File.ReadAllBytes(original), deltaPath, destination);
    }

    private static void ApplyCommands(byte[] source, string deltaPath, string destination)
    {
        using (var patch = new BinaryReader(File.OpenRead(deltaPath)))
        using (var target = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            if (patch.ReadUInt32() != 0x31444D48) // HMD1
                throw new InvalidDataException("Invalid translation delta header.");
            int size = patch.ReadInt32();
            int commands = patch.ReadInt32();
            if (size <= 0 || size > MaximumSize || commands <= 0 ||
                commands > (patch.BaseStream.Length - 12) / 5)
                throw new InvalidDataException("Invalid translation delta size.");
            for (int i = 0; i < commands; i++)
            {
                byte kind = patch.ReadByte();
                if (kind == 1)
                {
                    int start = patch.ReadInt32();
                    int count = patch.ReadInt32();
                    if (start < 0 || count <= 0 || count > source.Length - start || count > size - target.Position)
                        throw new InvalidDataException("A translation copy range falls outside the bundle.");
                    target.Write(source, start, count);
                }
                else if (kind == 0)
                {
                    int count = patch.ReadInt32();
                    if (count <= 0 || count > size - target.Position || count > patch.BaseStream.Length - patch.BaseStream.Position)
                        throw new InvalidDataException("An added translation range falls outside the delta.");
                    byte[] added = ReadBytes(patch, count);
                    target.Write(added, 0, added.Length);
                }
                else
                    throw new InvalidDataException("Unknown translation delta operation.");
            }
            if (target.Position != size || patch.BaseStream.Position != patch.BaseStream.Length)
                throw new InvalidDataException("The finished translation bundle has an unexpected length.");
        }
    }

    // Check revision paths and declared lengths on launch without decompressing
    // the whole cache. Setup verifies the full source hash before applying a delta.
    internal static bool HasCompleteHeader(string filename)
    {
        try
        {
            using (var reader = new BinaryReader(File.OpenRead(filename)))
                ReadHeader(reader);
            return true;
        }
        catch (IOException) { return false; }
        catch (InvalidDataException) { return false; }
    }

    private static int ReadHeader(BinaryReader reader)
    {
        if (reader.BaseStream.Length > MaximumSize || ReadUntilZero(reader) != "UnityFS")
            throw new InvalidDataException("Invalid Unity cache bundle.");
        int version = ReadInt(reader);
        if (version < 6 || version > 8)
            throw new InvalidDataException("Unsupported Unity bundle version.");
        ReadUntilZero(reader);
        ReadUntilZero(reader);
        if (ReadLong(reader) != reader.BaseStream.Length)
            throw new InvalidDataException("Truncated Unity cache bundle.");
        return version;
    }

    private static byte[] CanonicalBundle(string filename)
    {
        using (var reader = new BinaryReader(File.OpenRead(filename)))
        {
            int version = ReadHeader(reader);
            int compressedLength = ReadInt(reader);
            int rawLength = ReadInt(reader);
            int flags = ReadInt(reader);
            long headerEnd = version >= 7 ? Align(reader.BaseStream.Position) : reader.BaseStream.Position;
            long infoOffset = (flags & 128) != 0 ? reader.BaseStream.Length - compressedLength : headerEnd;
            if (compressedLength <= 0 || compressedLength > MaximumSize || rawLength <= 0 ||
                rawLength > MaximumSize || infoOffset < headerEnd || compressedLength > reader.BaseStream.Length - infoOffset)
                throw new InvalidDataException("Invalid Unity bundle directory length.");

            reader.BaseStream.Position = infoOffset;
            byte[] directory = Unpack(ReadBytes(reader, compressedLength), rawLength, flags & 63);
            long dataOffset = (flags & 128) != 0 ? headerEnd : headerEnd + compressedLength;
            reader.BaseStream.Position = (flags & 512) != 0 ? Align(dataOffset) : dataOffset;
            long dataEnd = (flags & 128) != 0 ? infoOffset : reader.BaseStream.Length;
            using (var info = new BinaryReader(new MemoryStream(directory)))
            using (var buffered = new MemoryStream())
            using (var canonical = new MemoryStream())
            {
                info.BaseStream.Position = 16;
                int blocks = ReadInt(info);
                if (blocks <= 0 || blocks > (directory.Length - 20) / 10)
                    throw new InvalidDataException("Invalid Unity bundle block count.");
                for (int i = 0; i < blocks; i++)
                {
                    int rawBlock = ReadInt(info);
                    int compressedBlock = ReadInt(info);
                    int mode = ((info.ReadByte() << 8) | info.ReadByte()) & 63;
                    if (rawBlock <= 0 || rawBlock > MaximumSize - buffered.Length || compressedBlock <= 0 ||
                        compressedBlock > dataEnd - reader.BaseStream.Position)
                        throw new InvalidDataException("Invalid Unity bundle block.");
                    byte[] block = Unpack(ReadBytes(reader, compressedBlock), rawBlock, mode);
                    buffered.Write(block, 0, block.Length);
                }

                int members = ReadInt(info);
                if (members <= 0 || members > (directory.Length - info.BaseStream.Position) / 21)
                    throw new InvalidDataException("Invalid Unity bundle member count.");
                byte[] original = buffered.GetBuffer();
                for (int i = 0; i < members; i++)
                {
                    long offset = ReadLong(info);
                    long length = ReadLong(info);
                    ReadInt(info); // Member flags.
                    ReadUntilZero(info);
                    if (offset > buffered.Length || length > buffered.Length - offset ||
                        length > MaximumSize - canonical.Length)
                        throw new InvalidDataException("Invalid Unity bundle member range.");
                    canonical.Write(original, (int)offset, (int)length);
                }
                return canonical.ToArray();
            }
        }
    }

    private static byte[] Unpack(byte[] compressed, int size, int mode)
    {
        if (mode == 0 && compressed.Length == size)
            return compressed;
        if (mode != 2 && mode != 3)
            throw new InvalidDataException("Unsupported Unity cache compression.");

        var output = new byte[size];
        int offset = 0, written = 0;
        while (offset < compressed.Length)
        {
            int token = compressed[offset++];
            int literals = Length(compressed, ref offset, token >> 4);
            if (literals > compressed.Length - offset || literals > size - written)
                throw new InvalidDataException("Invalid LZ4 literal range.");
            Buffer.BlockCopy(compressed, offset, output, written, literals);
            offset += literals;
            written += literals;
            if (offset == compressed.Length)
                break;
            if (compressed.Length - offset < 2)
                throw new InvalidDataException("Truncated LZ4 match.");
            int distance = compressed[offset] | (compressed[offset + 1] << 8);
            offset += 2;
            int match = Length(compressed, ref offset, token & 15) + 4;
            if (distance == 0 || distance > written || match > size - written)
                throw new InvalidDataException("Invalid LZ4 match range.");
            for (int i = 0; i < match; i++)
            {
                output[written] = output[written - distance];
                written++;
            }
        }
        if (written != size)
            throw new InvalidDataException("Unexpected LZ4 output length.");
        return output;
    }

    private static int Length(byte[] bytes, ref int index, int size)
    {
        if (size != 15)
            return size;
        int next;
        do
        {
            if (index == bytes.Length || size > MaximumSize)
                throw new InvalidDataException("Invalid LZ4 length.");
            next = bytes[index++];
            size += next;
        } while (next == 255);
        return size;
    }

    private static byte[] ReadBytes(BinaryReader reader, int size)
    {
        byte[] result = reader.ReadBytes(size);
        if (result.Length != size)
            throw new EndOfStreamException();
        return result;
    }

    private static string ReadUntilZero(BinaryReader reader)
    {
        using (var result = new MemoryStream())
        {
            for (int i = 0; i < 1024; i++)
            {
                byte next = reader.ReadByte();
                if (next == 0)
                    return System.Text.Encoding.UTF8.GetString(result.ToArray());
                result.WriteByte(next);
            }
            throw new InvalidDataException("An unterminated Unity bundle string was found.");
        }
    }

    private static int ReadInt(BinaryReader reader)
    {
        uint result = 0;
        for (int i = 0; i < 4; i++)
            result = (result << 8) | reader.ReadByte();
        if (result > Int32.MaxValue)
            throw new InvalidDataException("The Unity bundle has a value outside the supported range.");
        return (int)result;
    }

    private static long ReadLong(BinaryReader reader)
    {
        ulong result = 0;
        for (int i = 0; i < 8; i++)
            result = (result << 8) | reader.ReadByte();
        if (result > Int64.MaxValue)
            throw new InvalidDataException("The Unity bundle has a range outside the supported size.");
        return (long)result;
    }

    private static long Align(long offset)
    {
        return (offset + 15) & ~15L;
    }
}
