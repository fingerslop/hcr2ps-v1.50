using System.Text;

namespace Hcr2Server.Protocol;

// the game uses protobuf but there are no .proto files for it, so this reads and writes messages
// by field number. unknown fields are kept, which is important for saves.
public sealed class ProtoMessage
{
    private enum Wire { Varint = 0, Fixed64 = 1, Bytes = 2, Fixed32 = 5 }

    private readonly record struct Field(int Number, Wire Type, ulong Value, byte[] Data);

    private readonly List<Field> _fields = [];

    public static ProtoMessage Parse(ReadOnlySpan<byte> data) =>
        TryParse(data, out var message) ? message : throw new InvalidDataException("not a valid protobuf message");

    public static bool TryParse(ReadOnlySpan<byte> data, out ProtoMessage message)
    {
        message = new ProtoMessage();
        while (data.Length > 0)
        {
            if (!ReadVarint(ref data, out var tag) || tag >> 3 == 0) return false;
            var type = (Wire)(tag & 7);
            ulong value = 0;
            byte[] bytes = [];
            switch (type)
            {
                case Wire.Varint:
                    if (!ReadVarint(ref data, out value)) return false;
                    break;
                case Wire.Bytes:
                    if (!ReadVarint(ref data, out var length) || length > (ulong)data.Length) return false;
                    bytes = data[..(int)length].ToArray();
                    data = data[(int)length..];
                    break;
                case Wire.Fixed32:
                    if (data.Length < 4) return false;
                    value = BitConverter.ToUInt32(data);
                    data = data[4..];
                    break;
                case Wire.Fixed64:
                    if (data.Length < 8) return false;
                    value = BitConverter.ToUInt64(data);
                    data = data[8..];
                    break;
                default:
                    return false;
            }
            message._fields.Add(new Field((int)(tag >> 3), type, value, bytes));
        }
        return true;
    }

    // ---- reading, missing fields are 0, "" or an empty message ----

    public bool Has(int number) => _fields.Exists(f => f.Number == number);

    public long Int(int number) => (long)Find(number, Wire.Varint).Value;
    public bool Bool(int number) => Int(number) != 0;
    public float Float(int number) => BitConverter.UInt32BitsToSingle((uint)Find(number, Wire.Fixed32).Value);
    public byte[] Bytes(int number) => Find(number, Wire.Bytes).Data ?? [];
    public string String(int number) => Encoding.UTF8.GetString(Bytes(number));
    public ProtoMessage Message(int number) => Parse(Bytes(number));

    public IEnumerable<long> Ints(int number) =>
        _fields.Where(f => f.Number == number && f.Type == Wire.Varint).Select(f => (long)f.Value);

    public IEnumerable<string> Strings(int number) => ByteArrays(number).Select(Encoding.UTF8.GetString);
    public IEnumerable<ProtoMessage> Messages(int number) => ByteArrays(number).Select(b => Parse(b));

    public IEnumerable<byte[]> ByteArrays(int number) =>
        _fields.Where(f => f.Number == number && f.Type == Wire.Bytes).Select(f => f.Data);

    private Field Find(int number, Wire type) => _fields.Find(f => f.Number == number && f.Type == type);

    // ---- writing, set replaces a field and add appends one more ----

    public ProtoMessage Set(int number, long value) => Put(new Field(number, Wire.Varint, (ulong)value, []));
    public ProtoMessage Set(int number, bool value) => Set(number, value ? 1L : 0L);
    public ProtoMessage Set(int number, float value) => Put(FloatField(number, value));
    public ProtoMessage Set(int number, byte[] value) => Put(new Field(number, Wire.Bytes, 0, value));
    public ProtoMessage Set(int number, string value) => Set(number, Encoding.UTF8.GetBytes(value));
    public ProtoMessage Set(int number, ProtoMessage value) => Set(number, value.ToArray());

    public ProtoMessage Add(int number, float value) => Append(FloatField(number, value));
    public ProtoMessage Add(int number, byte[] value) => Append(new Field(number, Wire.Bytes, 0, value));
    public ProtoMessage Add(int number, string value) => Add(number, Encoding.UTF8.GetBytes(value));
    public ProtoMessage Add(int number, ProtoMessage value) => Add(number, value.ToArray());

    public ProtoMessage Remove(int number)
    {
        _fields.RemoveAll(f => f.Number == number);
        return this;
    }

    // calls edit for each message of a repeated field until it returns true for one, and stores that one
    public bool EditFirst(int number, Func<ProtoMessage, bool> edit)
    {
        for (var i = 0; i < _fields.Count; i++)
        {
            if (_fields[i].Number != number || _fields[i].Type != Wire.Bytes) continue;
            var nested = Parse(_fields[i].Data);
            if (!edit(nested)) continue;
            _fields[i] = _fields[i] with { Data = nested.ToArray() };
            return true;
        }
        return false;
    }

    private static Field FloatField(int number, float value) =>
        new(number, Wire.Fixed32, BitConverter.SingleToUInt32Bits(value), []);

    private ProtoMessage Append(Field field)
    {
        _fields.Add(field);
        return this;
    }

    private ProtoMessage Put(Field field)
    {
        var at = _fields.FindIndex(f => f.Number == field.Number);
        if (at < 0) return Append(field);
        _fields[at] = field;
        for (var i = _fields.Count - 1; i > at; i--)
            if (_fields[i].Number == field.Number) _fields.RemoveAt(i);
        return this;
    }

    public byte[] ToArray()
    {
        var output = new MemoryStream();
        foreach (var f in _fields)
        {
            WriteVarint(output, ((ulong)f.Number << 3) | (ulong)f.Type);
            switch (f.Type)
            {
                case Wire.Varint:
                    WriteVarint(output, f.Value);
                    break;
                case Wire.Bytes:
                    WriteVarint(output, (ulong)f.Data.Length);
                    output.Write(f.Data);
                    break;
                case Wire.Fixed32:
                    output.Write(BitConverter.GetBytes((uint)f.Value));
                    break;
                case Wire.Fixed64:
                    output.Write(BitConverter.GetBytes(f.Value));
                    break;
            }
        }
        return output.ToArray();
    }

    // for the packet log. bytes can be text, another message or just data, so this is a guess
    public override string ToString() => "{" + string.Join(", ", _fields.Select(f => $"{f.Number}: {Describe(f)}")) + "}";

    private static string Describe(Field f)
    {
        if (f.Type == Wire.Varint) return ((long)f.Value).ToString();
        if (f.Type == Wire.Fixed32) return BitConverter.UInt32BitsToSingle((uint)f.Value) + "f";
        if (f.Type == Wire.Fixed64) return $"0x{f.Value:x}";
        if (f.Data.All(b => b is >= 0x20 and < 0x7f)) return $"\"{Encoding.ASCII.GetString(f.Data)}\"";
        if (TryParse(f.Data, out var nested)) return nested.ToString();
        return $"<{f.Data.Length} bytes>";
    }

    private static bool ReadVarint(ref ReadOnlySpan<byte> data, out ulong value)
    {
        value = 0;
        for (var i = 0; i < data.Length && i < 10; i++)
        {
            value |= (ulong)(data[i] & 0x7f) << (7 * i);
            if (data[i] >= 0x80) continue;
            data = data[(i + 1)..];
            return true;
        }
        return false;
    }

    private static void WriteVarint(Stream output, ulong value)
    {
        for (; value >= 0x80; value >>= 7) output.WriteByte((byte)(value | 0x80));
        output.WriteByte((byte)value);
    }
}
