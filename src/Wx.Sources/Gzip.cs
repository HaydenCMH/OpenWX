using System.Buffers.Binary;
using System.IO.Compression;

namespace Wx.Sources;

internal static class Gzip
{
    /// <summary>GZipStream reads a cut-off file without complaint, so check the length stored at its end.</summary>
    /// <exception cref="InvalidDataException">The file is cut off or damaged.</exception>
    public static byte[] Decompress(byte[] compressed)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(new MemoryStream(compressed), CompressionMode.Decompress))
        {
            gzip.CopyTo(output);
        }

        return compressed.Length >= 4 && BinaryPrimitives.ReadUInt32LittleEndian(compressed.AsSpan(^4..)) == output.Length
            ? output.ToArray()
            : throw new InvalidDataException("The compressed file is cut off.");
    }
}
