using System.Buffers.Binary;

namespace DeepArc.Core.Zip;

/// <summary>
/// Incremental CRC-32 (IEEE 802.3, the one ZIP uses) with a slice-by-8 lookup table.
///
/// Why hand-rolled rather than a library: System.IO.Hashing.Crc32 is a *static* class in
/// the current package, so it cannot carry the running state the streaming writer needs.
///
/// Why slice-by-8 is enough: CRC is not the bottleneck here - deflate runs at roughly
/// 50-150 MB/s while this table walk sustains well over 1 GB/s, so the checksum costs a
/// few percent of the total either way. Parallelism across entries is where the real
/// speed-up comes from.
/// </summary>
internal sealed class Crc32Slicing
{
    private const uint Polynomial = 0xEDB88320u;

    /// <summary>Eight 256-entry tables; Table[0] is the classic byte-at-a-time table.</summary>
    private static readonly uint[][] Tables = BuildTables();

    private uint _crc = 0xFFFFFFFFu;

    /// <summary>Final CRC value. Valid once all data has been appended.</summary>
    public uint Value => _crc ^ 0xFFFFFFFFu;

    public void Append(ReadOnlySpan<byte> data)
    {
        uint crc = _crc;
        int i = 0;

        // Eight bytes per iteration, folding two 32-bit words at a time.
        while (i + 8 <= data.Length)
        {
            uint low = BinaryPrimitives.ReadUInt32LittleEndian(data[i..]) ^ crc;
            uint high = BinaryPrimitives.ReadUInt32LittleEndian(data[(i + 4)..]);

            crc = Tables[7][low & 0xFF]
                ^ Tables[6][(low >> 8) & 0xFF]
                ^ Tables[5][(low >> 16) & 0xFF]
                ^ Tables[4][(low >> 24) & 0xFF]
                ^ Tables[3][high & 0xFF]
                ^ Tables[2][(high >> 8) & 0xFF]
                ^ Tables[1][(high >> 16) & 0xFF]
                ^ Tables[0][(high >> 24) & 0xFF];

            i += 8;
        }

        for (; i < data.Length; i++)
            crc = Tables[0][(crc ^ data[i]) & 0xFF] ^ (crc >> 8);

        _crc = crc;
    }

    public static uint Compute(ReadOnlySpan<byte> data)
    {
        var crc = new Crc32Slicing();
        crc.Append(data);
        return crc.Value;
    }

    private static uint[][] BuildTables()
    {
        var tables = new uint[8][];
        tables[0] = new uint[256];

        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int k = 0; k < 8; k++)
                c = (c & 1) != 0 ? Polynomial ^ (c >> 1) : c >> 1;
            tables[0][i] = c;
        }

        for (int n = 1; n < 8; n++)
        {
            tables[n] = new uint[256];
            for (int i = 0; i < 256; i++)
            {
                uint prev = tables[n - 1][i];
                tables[n][i] = (prev >> 8) ^ tables[0][prev & 0xFF];
            }
        }

        return tables;
    }
}
