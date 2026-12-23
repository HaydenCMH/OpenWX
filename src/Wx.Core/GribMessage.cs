using System.Buffers.Binary;

namespace Wx.Core;

/// <summary>What a GRIB message holds. Only the ones we use have a name.</summary>
public enum GribVariable { Unknown, TemperatureK, RelativeHumidityPercent, WindUMps, WindVMps, SeaLevelPressurePa, HeightM, CloudCoverPercent }

public enum GribSurface { Unknown, SeaLevel, Pressure, AboveGround }

/// <summary>A regular latitude-longitude grid, stored west to east from the first point, rows north to south.</summary>
public sealed record LatLonGrid(int Columns, int Rows, double NorthDeg, double WestDeg, double ColumnStepDeg, double RowStepDeg)
{
    public int Count => Columns * Rows;
}

/// <param name="Level">Pascals for <see cref="GribSurface.Pressure"/>, metres for <see cref="GribSurface.AboveGround"/>.</param>
/// <param name="Values">In the unit the variable's name gives.</param>
public sealed record GribMessage(
    GribVariable Variable,
    GribSurface Surface,
    double Level,
    DateTimeOffset CycleUtc,
    DateTimeOffset ValidUtc,
    LatLonGrid Grid,
    float[] Values);

/// <summary>
/// Decodes GRIB2: grid template 3.0 with data templates 5.0, 5.2 and 5.3, which is what GFS uses.
/// Anything else is refused by name. Octet numbers in comments are those of the WMO manual.
/// </summary>
public static class GribDecoder
{
    /// <exception cref="FormatException">The data is damaged or uses a feature we do not support.</exception>
    public static IReadOnlyList<GribMessage> DecodeAll(ReadOnlySpan<byte> data)
    {
        try
        {
            var messages = new List<GribMessage>();
            while (data.Length > 0)
            {
                Require(data[..4].SequenceEqual("GRIB"u8), "no GRIB marker where a message should start");
                Require(data[7] == 2, $"GRIB edition {data[7]}");
                var length = checked((int)BinaryPrimitives.ReadUInt64BigEndian(data[8..]));
                messages.Add(Decode(data[..length]));
                data = data[length..];
            }

            return messages;
        }
        catch (Exception exception) when (exception is ArgumentOutOfRangeException or IndexOutOfRangeException or OverflowException)
        {
            throw new FormatException("GRIB data is cut off or damaged.", exception);
        }
    }

    private static GribMessage Decode(ReadOnlySpan<byte> message)
    {
        Require(message[^4..].SequenceEqual("7777"u8), "no end marker");
        var discipline = message[6];
        ReadOnlySpan<byte> identification = default, grid = default, product = default, packing = default, values = default;
        var hasBitmap = false;
        var rest = message[16..^4];
        while (rest.Length > 0)
        {
            var section = rest[..Int32(rest, 1)];
            switch (section[4])
            {
                case 1:
                    identification = section;
                    break;
                case 3:
                    grid = section;
                    break;
                case 4:
                    Require(product.IsEmpty, "several fields in one message");
                    product = section;
                    break;
                case 5:
                    packing = section;
                    break;
                case 6:
                    hasBitmap = section[5] != 255;
                    break;
                case 7:
                    values = section[5..];
                    break;
            }

            rest = rest[section.Length..];
        }

        Require(!hasBitmap, "bitmaps");
        var layout = DecodeGrid(grid);
        Require(Int32(packing, 6) == layout.Count, "value count differs from the grid");
        var cycle = new DateTimeOffset(
            BinaryPrimitives.ReadUInt16BigEndian(identification[12..]), identification[14], identification[15], identification[16], identification[17], identification[18], TimeSpan.Zero);

        Require(UInt16(product, 8) == 0, $"product template 4.{UInt16(product, 8)}");
        Require(product[17] == 1, $"time unit {product[17]}");
        var (surface, level) = DecodeSurface(product);
        return new GribMessage(
            ToVariable(discipline, product[9], product[10]),
            surface,
            level,
            cycle,
            cycle.AddHours(Int32(product, 19)),
            layout,
            Unpack(packing, values, layout.Count));
    }

    private static GribVariable ToVariable(int discipline, int category, int number) => (discipline, category, number) switch
    {
        (0, 0, 0) => GribVariable.TemperatureK,
        (0, 1, 1) => GribVariable.RelativeHumidityPercent,
        (0, 2, 2) => GribVariable.WindUMps,
        (0, 2, 3) => GribVariable.WindVMps,
        (0, 3, 1) => GribVariable.SeaLevelPressurePa,
        (0, 3, 5) => GribVariable.HeightM,
        (0, 6, 1) => GribVariable.CloudCoverPercent,
        _ => GribVariable.Unknown,
    };

    private static (GribSurface Surface, double Level) DecodeSurface(ReadOnlySpan<byte> product)
    {
        var level = Int32(product, 25) * Math.Pow(10, -SignedByte(product[23]));
        return product[22] switch
        {
            100 => (GribSurface.Pressure, level),
            101 => (GribSurface.SeaLevel, 0),
            103 => (GribSurface.AboveGround, level),
            _ => (GribSurface.Unknown, level),
        };
    }

    private static LatLonGrid DecodeGrid(ReadOnlySpan<byte> grid)
    {
        Require(UInt16(grid, 13) == 0, $"grid template 3.{UInt16(grid, 13)}");
        Require(grid[71] == 0, $"scanning mode {grid[71]}");
        Require(Int32(grid, 39) is 0 or int.MaxValue, "a basic angle other than one millionth of a degree");
        return new LatLonGrid(
            Int32(grid, 31),
            Int32(grid, 35),
            SignedInt32(grid, 47) / 1e6,
            SignedInt32(grid, 51) / 1e6,
            Int32(grid, 64) / 1e6,
            Int32(grid, 68) / 1e6);
    }

    private static float[] Unpack(ReadOnlySpan<byte> packing, ReadOnlySpan<byte> data, int count)
    {
        var template = UInt16(packing, 10);
        Require(template is 0 or 2 or 3, $"data template 5.{template}");
        var reference = BinaryPrimitives.ReadSingleBigEndian(packing[11..]);
        var binaryScale = Math.Pow(2, SignedInt16(packing, 16));
        var decimalScale = Math.Pow(10, -SignedInt16(packing, 18));

        var packed = new long[count];
        if (template == 0)
        {
            var bits = new BitReader(data);
            for (var i = 0; i < count; i++)
            {
                packed[i] = bits.Read(packing[19]);
            }
        }
        else
        {
            UnpackGroups(packing, data, template == 3, packed);
        }

        var values = new float[count];
        for (var i = 0; i < count; i++)
        {
            values[i] = (float)((reference + (packed[i] * binaryScale)) * decimalScale);
        }

        return values;
    }

    private static void UnpackGroups(ReadOnlySpan<byte> packing, ReadOnlySpan<byte> data, bool differenced, long[] packed)
    {
        Require(packing[22] == 0, "missing values");
        var groups = Int32(packing, 32);
        Require(groups > 0 && groups <= packed.Length, $"{groups} groups");

        // 5.3 puts the first values and the smallest difference in front of the groups.
        var order = differenced ? packing[47] : 0;
        Require(order <= 2 && (!differenced || order > 0), $"differencing of order {order}");
        Span<long> first = stackalloc long[2];
        long smallest = 0;
        if (differenced)
        {
            int octets = packing[48];
            for (var i = 0; i < order; i++)
            {
                first[i] = SignedOctets(data.Slice(i * octets, octets));
            }

            smallest = SignedOctets(data.Slice(order * octets, octets));
            data = data[((order + 1) * octets)..];
        }

        var bits = new BitReader(data);
        var references = ReadGroups(ref bits, groups, packing[19], 0, 1);
        var widths = ReadGroups(ref bits, groups, packing[36], packing[35], 1);
        var lengths = ReadGroups(ref bits, groups, packing[46], Int32(packing, 38), packing[41]);
        lengths[^1] = Int32(packing, 43);

        var next = 0;
        for (var group = 0; group < groups; group++)
        {
            Require(lengths[group] <= packed.Length - next && widths[group] <= 32, "group lengths or widths out of range");
            for (var i = 0; i < lengths[group]; i++)
            {
                packed[next++] = references[group] + bits.Read((int)widths[group]);
            }
        }

        Require(next == packed.Length, "too few values");
        for (var i = 0; i < order; i++)
        {
            packed[i] = first[i];
        }

        for (var i = order; i < packed.Length && order > 0; i++)
        {
            packed[i] += smallest + (order == 1 ? packed[i - 1] : (2 * packed[i - 1]) - packed[i - 2]);
        }
    }

    private static long[] ReadGroups(ref BitReader bits, int count, int width, long offset, long step)
    {
        var values = new long[count];
        for (var i = 0; i < count; i++)
        {
            values[i] = offset + (step * bits.Read(width));
        }

        bits.SkipToOctet();
        return values;
    }

    // GRIB marks negative numbers with the top bit, not with two's complement.
    private static int SignedByte(byte value) => (value & 0x80) == 0 ? value : -(value & 0x7F);

    private static int SignedInt16(ReadOnlySpan<byte> section, int octet) => (int)SignedOctets(section.Slice(octet - 1, 2));

    private static long SignedInt32(ReadOnlySpan<byte> section, int octet) => SignedOctets(section.Slice(octet - 1, 4));

    private static long SignedOctets(ReadOnlySpan<byte> octets)
    {
        long value = octets[0] & 0x7F;
        foreach (var octet in octets[1..])
        {
            value = (value << 8) | octet;
        }

        return (octets[0] & 0x80) == 0 ? value : -value;
    }

    private static int UInt16(ReadOnlySpan<byte> section, int octet) => BinaryPrimitives.ReadUInt16BigEndian(section[(octet - 1)..]);

    /// <summary>Reads an unsigned number. "Missing" (all ones) becomes <see cref="int.MaxValue"/>.</summary>
    private static int Int32(ReadOnlySpan<byte> section, int octet)
    {
        var value = BinaryPrimitives.ReadUInt32BigEndian(section[(octet - 1)..]);
        return value == uint.MaxValue ? int.MaxValue : checked((int)value);
    }

    private static void Require(bool supported, string what)
    {
        if (!supported)
        {
            throw new FormatException($"Unsupported or damaged GRIB2: {what}.");
        }
    }

    private ref struct BitReader(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> data = data;
        private long position;

        public long Read(int width)
        {
            long value = 0;
            while (width > 0)
            {
                var available = 8 - (int)(position & 7);
                var take = Math.Min(available, width);
                var octet = data[(int)(position >> 3)];
                value = (value << take) | (long)((octet >> (available - take)) & ((1 << take) - 1));
                position += take;
                width -= take;
            }

            return value;
        }

        public void SkipToOctet() => position = (position + 7) & ~7;
    }
}
