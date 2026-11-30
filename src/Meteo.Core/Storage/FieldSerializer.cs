namespace Meteo.Core.Storage;

/// <summary>
/// Binary format of a set of named float fields ("TMF1"): magic, count, then name + length + raw little-endian floats.
/// Shared by the file store and other <see cref="IForecastStore"/> implementations.
/// </summary>
public static class FieldSerializer
{
    private const int Magic = 0x544D4631; // "TMF1"

    public static void Write(Stream stream, Dictionary<string, float[]> fields)
    {
        using var bw = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true);
        bw.Write(Magic);
        bw.Write(fields.Count);
        foreach (var (name, values) in fields)
        {
            bw.Write(name);
            bw.Write(values.Length);
            var bytes = new byte[values.Length * sizeof(float)];
            Buffer.BlockCopy(values, 0, bytes, 0, bytes.Length);
            bw.Write(bytes);
        }
    }

    public static Dictionary<string, float[]> Read(Stream stream)
    {
        using var br = new BinaryReader(stream, System.Text.Encoding.UTF8, leaveOpen: true);
        if (br.ReadInt32() != Magic) throw new InvalidDataException("Not a Meteo field set.");
        int n = br.ReadInt32();
        var res = new Dictionary<string, float[]>(n);
        for (int k = 0; k < n; k++)
        {
            var name = br.ReadString();
            int len = br.ReadInt32();
            var bytes = br.ReadBytes(len * sizeof(float));
            var values = new float[len];
            Buffer.BlockCopy(bytes, 0, values, 0, bytes.Length);
            res[name] = values;
        }
        return res;
    }

    public static byte[] ToBytes(Dictionary<string, float[]> fields)
    {
        using var ms = new MemoryStream();
        Write(ms, fields);
        return ms.ToArray();
    }

    public static Dictionary<string, float[]> FromBytes(byte[] data)
    {
        using var ms = new MemoryStream(data, writable: false);
        return Read(ms);
    }
}
