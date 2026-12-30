using System.Buffers.Binary;
using System.Text;

namespace RemotePrintServer.Ipp;

public static class Tag
{
    public const byte Operation = 0x01, Job = 0x02, End = 0x03, Printer = 0x04;
    public const byte Unknown = 0x12, NoValue = 0x13;
    public const byte Integer = 0x21, Boolean = 0x22, Enum = 0x23, Resolution = 0x32, Range = 0x33;
    public const byte BeginCollection = 0x34, EndCollection = 0x37;
    public const byte Text = 0x41, Name = 0x42, Keyword = 0x44, Uri = 0x45, Charset = 0x47, Language = 0x48, Mime = 0x49, MemberName = 0x4A;
}

/// <summary>Valores: int (integer/enum), bool, string, (int,int) intervalo, Resolution ou IppCollection.</summary>
public sealed record IppAttribute(byte ValueTag, string Name, IReadOnlyList<object> Values);

public sealed record Resolution(int Dpi);

public sealed record IppCollection(params IppAttribute[] Members);

public sealed class IppGroup(byte tag)
{
    public byte Tag { get; } = tag;
    public List<IppAttribute> Attributes { get; } = [];

    public IppGroup Add(byte valueTag, string name, params object[] values)
    {
        Attributes.Add(new IppAttribute(valueTag, name, values));
        return this;
    }
}

/// <summary>Codificação binária do IPP (RFC 8010).</summary>
public sealed class IppMessage
{
    private const int MaxAttributeBytes = 256 * 1024;

    public byte Major { get; init; } = 2;
    public byte Minor { get; init; }
    /// <summary>Operação na requisição; código de status na resposta.</summary>
    public short Code { get; init; }
    public int RequestId { get; init; }
    public List<IppGroup> Groups { get; } = [];

    public IppGroup Group(byte tag)
    {
        var group = new IppGroup(tag);
        Groups.Add(group);
        return group;
    }

    public string? GetString(string name) => Find(name) as string;
    public int? GetInt(string name) => Find(name) as int?;
    public bool? GetBool(string name) => Find(name) as bool?;

    private object? Find(string name) =>
        Groups.SelectMany(g => g.Attributes).FirstOrDefault(a => a.Name == name)?.Values.FirstOrDefault();

    /// <summary>Lê só o cabeçalho e os atributos; o documento continua no stream.</summary>
    public static async Task<IppMessage> ReadAsync(Stream stream, CancellationToken ct)
    {
        var consumed = 0;
        async Task<byte[]> Take(int count)
        {
            consumed += count;
            if (consumed > MaxAttributeBytes) throw new InvalidDataException("Atributos IPP grandes demais.");
            var buffer = new byte[count];
            await stream.ReadExactlyAsync(buffer, ct);
            return buffer;
        }
        async Task<short> TakeShort() => BinaryPrimitives.ReadInt16BigEndian(await Take(2));

        var header = await Take(8);
        var message = new IppMessage
        {
            Major = header[0],
            Minor = header[1],
            Code = BinaryPrimitives.ReadInt16BigEndian(header.AsSpan(2)),
            RequestId = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(4))
        };

        IppGroup? group = null;
        List<object>? values = null;
        var depth = 0;
        while (true)
        {
            var tag = (await Take(1))[0];
            if (tag == Tag.End) return message;
            if (tag < 0x10)
            {
                group = message.Group(tag);
                values = null;
                continue;
            }

            var name = Encoding.UTF8.GetString(await Take(Math.Max(0, (int)await TakeShort())));
            var value = await Take(Math.Max(0, (int)await TakeShort()));
            // O conteúdo das coleções enviadas (media-col etc.) é ignorado; só o nome é registrado.
            if (tag == Tag.BeginCollection)
            {
                if (depth == 0 && name.Length > 0) group?.Attributes.Add(new IppAttribute(tag, name, [new IppCollection()]));
                depth++;
            }
            if (depth > 0)
            {
                if (tag == Tag.EndCollection) depth--;
                continue;
            }
            if (group is null) throw new InvalidDataException("Atributo IPP fora de um grupo.");

            object decoded = tag switch
            {
                Tag.Integer or Tag.Enum when value.Length == 4 => BinaryPrimitives.ReadInt32BigEndian(value),
                Tag.Boolean when value.Length == 1 => value[0] != 0,
                _ => Encoding.UTF8.GetString(value)
            };
            if (name.Length == 0) values?.Add(decoded);
            else
            {
                values = [decoded];
                group.Attributes.Add(new IppAttribute(tag, name, values));
            }
        }
    }

    public byte[] Encode()
    {
        var output = new MemoryStream();
        output.WriteByte(Major);
        output.WriteByte(Minor);
        WriteShort(output, Code);
        WriteInt(output, RequestId);
        foreach (var group in Groups)
        {
            output.WriteByte(group.Tag);
            foreach (var attribute in group.Attributes)
                for (var i = 0; i < attribute.Values.Count; i++)
                    WriteValue(output, attribute.ValueTag, i == 0 ? attribute.Name : "", attribute.Values[i]);
        }
        output.WriteByte(Tag.End);
        return output.ToArray();
    }

    private static void WriteValue(MemoryStream output, byte tag, string name, object value)
    {
        var bytes = value switch
        {
            IppCollection => [],
            int number => Int(number),
            bool flag => [(byte)(flag ? 1 : 0)],
            (int low, int high) => [.. Int(low), .. Int(high)],
            Resolution r => [.. Int(r.Dpi), .. Int(r.Dpi), 3],
            string text => Encoding.UTF8.GetBytes(text),
            _ => throw new InvalidOperationException("Tipo IPP não suportado.")
        };
        WriteRaw(output, tag, name, bytes);

        if (value is not IppCollection collection) return;
        foreach (var member in collection.Members)
        {
            WriteRaw(output, Tag.MemberName, "", Encoding.UTF8.GetBytes(member.Name));
            foreach (var item in member.Values) WriteValue(output, member.ValueTag, "", item);
        }
        WriteRaw(output, Tag.EndCollection, "", []);
    }

    private static void WriteRaw(MemoryStream output, byte tag, string name, byte[] value)
    {
        var encodedName = Encoding.UTF8.GetBytes(name);
        output.WriteByte(tag);
        WriteShort(output, (short)encodedName.Length);
        output.Write(encodedName);
        WriteShort(output, (short)value.Length);
        output.Write(value);
    }

    private static byte[] Int(int value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(bytes, value);
        return bytes;
    }

    private static void WriteInt(Stream output, int value) => output.Write(Int(value));

    private static void WriteShort(Stream output, short value)
    {
        Span<byte> bytes = stackalloc byte[2];
        BinaryPrimitives.WriteInt16BigEndian(bytes, value);
        output.Write(bytes);
    }
}
