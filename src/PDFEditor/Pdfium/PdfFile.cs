using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;

namespace PDFEditor.Pdfium;

/// <summary>다른 개체를 가리키는 값("12 0 R").</summary>
internal readonly record struct ObjectReference(int Number, int Generation);

/// <summary>숫자, 이름, true, false, null. 파일에 적힌 글자를 그대로 갖는다.</summary>
internal readonly record struct PdfToken(string Text)
{
    public static PdfToken Of(int value) => new(value.ToString(CultureInfo.InvariantCulture));

    public int? Integer => int.TryParse(Text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int value) ? value : null;
}

/// <summary>사전. 키는 앞의 /까지 갖고, 파일에 적힌 순서를 지킨다.</summary>
internal sealed class PdfMap
{
    private readonly List<KeyValuePair<string, object>> _items = [];

    public PdfMap()
    {
    }

    public PdfMap(PdfMap other) => _items.AddRange(other._items);

    /// <summary>파일에서 읽은 값을 더한다. 키가 겹치지 않으므로 찾아보지 않는다.</summary>
    public void Append(string key, object value) => _items.Add(new(key, value));

    public IReadOnlyList<KeyValuePair<string, object>> Items => _items;

    public object? this[string key]
    {
        get => _items.Find(item => item.Key == key).Value;
        set
        {
            int index = _items.FindIndex(item => item.Key == key);
            if (value is null)
            {
                if (index >= 0) _items.RemoveAt(index);
            }
            else if (index >= 0)
            {
                _items[index] = new(key, value);
            }
            else
            {
                _items.Add(new(key, value));
            }
        }
    }

    /// <summary>값이 이 이름인가.</summary>
    public bool Is(string key, string name) => this[key] is PdfToken token && token.Text == name;
}

internal sealed record PdfStream(PdfMap Map, ReadOnlyMemory<byte> Data);

/// <summary>
/// PDFium이 저장한 PDF 데이터를 개체 단위로 읽고 고쳐 다시 쓴다. PDFium에 없는 기능(목차 쓰기, 암호 걸기)에만 쓴다.
/// PDFium은 항상 일반 표(xref)와 trailer로 저장하므로 그 형식만 다룬다. 문자열(byte[])은 파일에 적힌 값 그대로다.
/// </summary>
internal sealed class PdfFile
{
    /// <summary>개체 안의 사전과 배열이 이보다 깊으면 잘못된 파일로 본다.</summary>
    private const int MaximumDepth = 200;

    private readonly byte[] _data;
    private readonly Dictionary<int, (int Offset, int Generation)> _offsets = [];
    private readonly Dictionary<int, (object Value, int Generation)> _objects = [];
    private int _next;

    /// <exception cref="InvalidDataException">읽을 수 없는 형식이다.</exception>
    public PdfFile(byte[] data)
    {
        _data = data;
        int position = ReadStartOffset();
        Trailer = ReadTable(ref position);
        _next = _offsets.Keys.DefaultIfEmpty(0).Max() + 1;
    }

    public PdfMap Trailer { get; }

    /// <summary>파일에 있는 모든 개체의 번호.</summary>
    public IReadOnlyCollection<int> Numbers => _offsets.Keys;

    public PdfMap Catalog => Resolve(Trailer["/Root"]) as PdfMap ?? throw Broken();

    private static InvalidDataException Broken() => new("PDF의 구조를 해석할 수 없어 저장하지 못했습니다.");

    // ---- 개체 ----

    /// <summary>가리키는 개체를 따라간 값. 없으면 null.</summary>
    public object? Resolve(object? value)
    {
        for (int step = 0; value is ObjectReference reference; step++)
        {
            if (step > 32) throw Broken();
            value = Get(reference.Number);
        }
        return value;
    }

    /// <summary>다른 파일에서도 쓸 수 있도록, 가리키는 개체를 모두 값으로 바꾼 사본을 만든다.</summary>
    public object Detach(object value, int depth = 0)
    {
        if (depth > MaximumDepth) throw Broken();
        switch (Resolve(value))
        {
            case PdfMap map:
                var copy = new PdfMap();
                foreach (var (key, item) in map.Items) copy.Append(key, Detach(item, depth + 1));
                return copy;
            case List<object> list:
                return list.Select(item => Detach(item, depth + 1)).ToList();
            case { } simple and not PdfStream:
                return simple;
            default:
                throw Broken();
        }
    }

    public object? Get(int number)
    {
        if (_objects.TryGetValue(number, out var known)) return known.Value;
        if (!_offsets.TryGetValue(number, out var place)) return null;
        int position = place.Offset;
        if (ReadToken(ref position) is not { Integer: { } actual } || actual != number) throw Broken();
        ReadToken(ref position);
        if (ReadToken(ref position).Text != "obj") throw Broken();
        object value = ReadValue(ref position, 0);
        if (value is PdfMap map)
        {
            SkipSpace(ref position);
            if (Matches(position, "stream"u8)) value = ReadStream(map, position + 6);
        }
        _objects[number] = (value, place.Generation);
        return value;
    }

    public void Set(int number, object value) =>
        _objects[number] = (value, _offsets.TryGetValue(number, out var place) ? place.Generation : 0);

    public ObjectReference Add(object value)
    {
        var reference = new ObjectReference(_next++, 0);
        _objects[reference.Number] = (value, 0);
        return reference;
    }

    // ---- 읽기 ----

    private int ReadStartOffset()
    {
        int found = _data.AsSpan().LastIndexOf("startxref"u8);
        if (found < 0) throw Broken();
        int position = found + 9;
        return ReadToken(ref position).Integer ?? throw Broken();
    }

    private PdfMap ReadTable(ref int position)
    {
        if (position < 0 || position >= _data.Length || ReadToken(ref position).Text != "xref") throw Broken();
        while (true)
        {
            var token = ReadToken(ref position);
            if (token.Text == "trailer") break;
            if (token.Integer is not { } first || ReadToken(ref position).Integer is not { } count) throw Broken();
            for (int index = 0; index < count; index++)
            {
                if (ReadToken(ref position).Integer is not { } offset || ReadToken(ref position).Integer is not { } generation) throw Broken();
                if (ReadToken(ref position).Text == "n" && offset > 0) _offsets[first + index] = (offset, generation);
            }
        }
        if (ReadValue(ref position, 0) is not PdfMap trailer || trailer["/Prev"] is not null) throw Broken();
        return trailer;
    }

    private PdfStream ReadStream(PdfMap map, int position)
    {
        if (position < _data.Length && _data[position] == '\r') position++;
        if (position < _data.Length && _data[position] == '\n') position++;
        if (Resolve(map["/Length"]) is not PdfToken { Integer: { } length } || length < 0 || length > _data.Length - position) throw Broken();
        return new PdfStream(map, _data.AsMemory(position, length));
    }

    private bool Matches(int position, ReadOnlySpan<byte> text) => position < _data.Length && _data.AsSpan(position).StartsWith(text);

    private static bool IsSpace(byte value) => value is 0 or 9 or 10 or 12 or 13 or 32;

    private static bool IsDelimiter(byte value) => value is (byte)'(' or (byte)')' or (byte)'<' or (byte)'>' or (byte)'[' or (byte)']' or (byte)'/' or (byte)'%';

    private void SkipSpace(ref int position)
    {
        while (position < _data.Length)
        {
            if (_data[position] == '%')
            {
                while (position < _data.Length && _data[position] is not ((byte)'\r' or (byte)'\n')) position++;
            }
            else if (IsSpace(_data[position]))
            {
                position++;
            }
            else
            {
                return;
            }
        }
    }

    /// <summary>숫자, 이름, 단어 하나를 읽는다.</summary>
    private PdfToken ReadToken(ref int position)
    {
        SkipSpace(ref position);
        int start = position;
        if (position < _data.Length && _data[position] == '/') position++;
        while (position < _data.Length && !IsSpace(_data[position]) && !IsDelimiter(_data[position])) position++;
        if (position == start) throw Broken();
        return new PdfToken(Encoding.Latin1.GetString(_data, start, position - start));
    }

    private object ReadValue(ref int position, int depth)
    {
        if (depth > MaximumDepth) throw Broken();
        SkipSpace(ref position);
        if (position >= _data.Length) throw Broken();
        switch (_data[position])
        {
            case (byte)'<' when Matches(position, "<<"u8):
                position += 2;
                return ReadMap(ref position, depth);
            case (byte)'<':
                return ReadHex(ref position);
            case (byte)'(':
                return ReadText(ref position);
            case (byte)'[':
                position++;
                List<object> list = [];
                while (true)
                {
                    SkipSpace(ref position);
                    if (Matches(position, "]"u8)) break;
                    list.Add(ReadValue(ref position, depth + 1));
                }
                position++;
                return list;
        }
        var token = ReadToken(ref position);
        // 정수 두 개와 R이 이어지면 다른 개체를 가리킨다.
        if (token.Integer is not (>= 0 and { } number)) return token;
        int ahead = position;
        SkipSpace(ref ahead);
        if (ahead >= _data.Length || !char.IsAsciiDigit((char)_data[ahead]) || ReadToken(ref ahead).Integer is not { } generation) return token;
        SkipSpace(ref ahead);
        if (!Matches(ahead, "R"u8) || (ahead + 1 < _data.Length && !IsSpace(_data[ahead + 1]) && !IsDelimiter(_data[ahead + 1]))) return token;
        position = ahead + 1;
        return new ObjectReference(number, generation);
    }

    private PdfMap ReadMap(ref int position, int depth)
    {
        var map = new PdfMap();
        while (true)
        {
            SkipSpace(ref position);
            if (Matches(position, ">>"u8)) break;
            string key = ReadToken(ref position).Text;
            if (key[0] != '/') throw Broken();
            map.Append(key, ReadValue(ref position, depth + 1));
        }
        position += 2;
        return map;
    }

    private byte[] ReadHex(ref int position)
    {
        int end = _data.AsSpan(position).IndexOf((byte)'>');
        if (end < 0) throw Broken();
        var digits = new StringBuilder(end);
        foreach (byte value in _data.AsSpan(position + 1, end - 1))
        {
            if (!IsSpace(value)) digits.Append((char)value);
        }
        if (digits.Length % 2 != 0) digits.Append('0');
        position += end + 1;
        try
        {
            return Convert.FromHexString(digits.ToString());
        }
        catch (FormatException ex)
        {
            throw new InvalidDataException(Broken().Message, ex);
        }
    }

    private byte[] ReadText(ref int position)
    {
        using var text = new MemoryStream();
        int level = 1;
        for (position++; ; position++)
        {
            if (position >= _data.Length) throw Broken();
            byte value = _data[position];
            if (value == '(') level++;
            else if (value == ')' && --level == 0) break;
            else if (value == '\\')
            {
                ReadEscape(ref position, text);
                continue;
            }
            else if (value == '\r')
            {
                // 문자열 안의 줄바꿈은 어떤 형식이든 \n으로 읽는다.
                if (Matches(position + 1, "\n"u8)) position++;
                value = (byte)'\n';
            }
            text.WriteByte(value);
        }
        position++;
        return text.ToArray();
    }

    /// <summary><paramref name="position"/>을 이 표기의 마지막 글자로 옮긴다.</summary>
    private void ReadEscape(ref int position, MemoryStream text)
    {
        if (++position >= _data.Length) throw Broken();
        char kind = (char)_data[position];
        switch (kind)
        {
            case 'n':
                text.WriteByte((byte)'\n');
                break;
            case 'r':
                text.WriteByte((byte)'\r');
                break;
            case 't':
                text.WriteByte((byte)'\t');
                break;
            case 'b':
                text.WriteByte((byte)'\b');
                break;
            case 'f':
                text.WriteByte((byte)'\f');
                break;
            case '\r':
                if (Matches(position + 1, "\n"u8)) position++;
                break;
            case '\n':
                break;
            case >= '0' and <= '7':
                int code = kind - '0';
                for (int digit = 0; digit < 2 && position + 1 < _data.Length && _data[position + 1] is >= (byte)'0' and <= (byte)'7'; digit++)
                {
                    code = code * 8 + _data[++position] - '0';
                }
                text.WriteByte((byte)code);
                break;
            default:
                text.WriteByte((byte)kind);
                break;
        }
    }

    // ---- 쓰기 ----

    /// <summary>
    /// 쓰이는 개체만 모아 다시 쓴다. <paramref name="security"/>를 주면 모든 문자열과 스트림을 암호화한다.
    /// 그때 데이터는 암호가 풀린 상태여야 한다.
    /// </summary>
    public byte[] Write(PdfSecurity? security = null)
    {
        int[] used = FindUsed();
        using var output = new MemoryStream(_data.Length + 4096);
        output.Write("%PDF-1.7\r\n%\xA1\xB3\xC5\xD7\r\n"u8);
        var places = new SortedDictionary<int, (long Offset, int Generation)>();
        foreach (int number in used)
        {
            if (Get(number) is not { } value) continue;
            int generation = _objects[number].Generation;
            places[number] = (output.Position, generation);
            Write(output, $"{number} {generation} obj\r\n");
            WriteValue(output, value, security is null ? null : new Cipher(security, number, generation));
            Write(output, "\r\nendobj\r\n");
        }
        var trailer = new PdfMap(Trailer);
        if (security is not null)
        {
            var encrypt = new ObjectReference(_next, 0);
            places[encrypt.Number] = (output.Position, 0);
            Write(output, $"{encrypt.Number} 0 obj\r\n");
            WriteValue(output, security.Dictionary, null);
            Write(output, "\r\nendobj\r\n");
            trailer["/Encrypt"] = encrypt;
        }
        // 옛 방식의 암호는 파일 식별자까지 맞아야 열린다.
        if (security?.Identifier is { } identifier) trailer["/ID"] = identifier;
        trailer["/ID"] ??= new List<object> { RandomNumberGenerator.GetBytes(16), RandomNumberGenerator.GetBytes(16) };
        int size = places.Keys.Last() + 1;
        trailer["/Size"] = PdfToken.Of(size);
        long start = output.Position;
        if (start > 9_999_999_999) throw new InvalidDataException("파일이 너무 커서 저장할 수 없습니다.");
        WriteTable(output, places);
        Write(output, "trailer\r\n");
        WriteValue(output, trailer, null);
        Write(output, $"\r\nstartxref\r\n{start}\r\n%%EOF\r\n");
        return output.ToArray();
    }

    /// <summary>빈 번호도 표에 넣어 구간을 하나로 유지한다. 구간이 여러 개면 일부 앱이 읽지 못한다.</summary>
    private static void WriteTable(Stream output, SortedDictionary<int, (long Offset, int Generation)> places)
    {
        int size = places.Keys.Last() + 1;
        Write(output, $"xref\r\n0 {size}\r\n");
        for (int number = 0; number < size; number++)
        {
            if (places.TryGetValue(number, out var place)) Write(output, $"{place.Offset:D10} {place.Generation:D5} n\r\n");
            else Write(output, number == 0 ? "0000000000 65535 f\r\n" : "0000000000 00000 f\r\n");
        }
    }

    /// <summary>문서에서 닿을 수 있는 개체의 번호. 지운 목차처럼 아무도 가리키지 않는 개체는 버린다.</summary>
    private int[] FindUsed()
    {
        HashSet<int> used = [];
        var waiting = new Stack<object>(Trailer.Items.Select(item => item.Value));
        while (waiting.TryPop(out object? value))
        {
            switch (value)
            {
                case ObjectReference reference:
                    if (used.Add(reference.Number) && Get(reference.Number) is { } target) waiting.Push(target);
                    break;
                case PdfMap map:
                    foreach (var item in map.Items) waiting.Push(item.Value);
                    break;
                case PdfStream stream:
                    waiting.Push(stream.Map);
                    break;
                case List<object> list:
                    foreach (object item in list) waiting.Push(item);
                    break;
            }
        }
        return [.. used.Order()];
    }

    private readonly record struct Cipher(PdfSecurity Security, int Number, int Generation)
    {
        public byte[] Encrypt(ReadOnlySpan<byte> data) => Security.Encrypt(data, Number, Generation);
    }

    private static void Write(Stream output, FormattableString text) => Write(output, text.ToString(CultureInfo.InvariantCulture));

    [OverloadResolutionPriority(-1)]
    private static void Write(Stream output, string text) => output.Write(Encoding.Latin1.GetBytes(text));

    private static void WriteValue(Stream output, object value, Cipher? cipher)
    {
        switch (value)
        {
            case ObjectReference reference:
                Write(output, $"{reference.Number} {reference.Generation} R");
                break;
            case PdfToken token:
                Write(output, token.Text);
                break;
            case byte[] text:
                Write(output, "<");
                Write(output, Convert.ToHexString(cipher?.Encrypt(text) ?? text));
                Write(output, ">");
                break;
            case List<object> list:
                Write(output, "[");
                for (int index = 0; index < list.Count; index++)
                {
                    if (index > 0) Write(output, " ");
                    WriteValue(output, list[index], cipher);
                }
                Write(output, "]");
                break;
            case PdfMap map:
                // 전자 서명 값은 파일 전체에 대한 것이라 암호화하지 않는다.
                bool isSignature = map["/ByteRange"] is not null;
                Write(output, "<<");
                foreach (var (key, item) in map.Items)
                {
                    Write(output, key + " ");
                    WriteValue(output, item, isSignature && key == "/Contents" ? null : cipher);
                }
                Write(output, ">>");
                break;
            case PdfStream stream:
                var data = stream.Data;
                if (cipher is { } used && !HasOwnCipher(stream.Map) && !(used.Security.SkipsMetadata && stream.Map.Is("/Type", "/Metadata"))) data = used.Encrypt(data.Span);
                var header = new PdfMap(stream.Map) { ["/Length"] = PdfToken.Of(data.Length) };
                WriteValue(output, header, cipher);
                Write(output, "stream\r\n");
                output.Write(data.Span);
                Write(output, "\r\nendstream");
                break;
            default:
                throw new InvalidOperationException($"PDF에 쓸 수 없는 값입니다: {value.GetType()}");
        }
    }

    /// <summary>스트림이 암호화 방식을 따로 정했는가. 대부분 "암호화하지 않음"이다.</summary>
    private static bool HasOwnCipher(PdfMap map) =>
        map.Is("/Filter", "/Crypt") || (map["/Filter"] is List<object> filters && filters.Contains(new PdfToken("/Crypt")));

    // ---- 글자 ----

    /// <summary>PDF 문자열로 쓸 글자. 영문만 있으면 그대로, 아니면 UTF-16으로 적는다.</summary>
    public static byte[] Encode(string text) => text.All(letter => letter is >= ' ' and <= '~')
        ? Encoding.ASCII.GetBytes(text)
        : [0xFE, 0xFF, .. Encoding.BigEndianUnicode.GetBytes(text)];
}
