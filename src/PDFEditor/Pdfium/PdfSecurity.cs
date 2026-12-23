using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace PDFEditor.Pdfium;

/// <summary>PDF 표준 암호화(ISO 32000-2, 7.6). 새 암호는 AES-256(R6)으로 걸고, 기존 방식은 원래 키를 그대로 쓴다.</summary>
internal sealed class PdfSecurity
{
    private enum Method
    {
        None,
        Rc4,
        Aes128,
        Aes256,
    }

    /// <summary>R4 이하에서 암호 뒤에 채우는 값.</summary>
    private static readonly byte[] Padding =
    [
        0x28, 0xBF, 0x4E, 0x5E, 0x4E, 0x75, 0x8A, 0x41, 0x64, 0x00, 0x4E, 0x56, 0xFF, 0xFA, 0x01, 0x08,
        0x2E, 0x2E, 0x00, 0xB6, 0xD0, 0x68, 0x3E, 0x80, 0x2F, 0x0C, 0xA9, 0xFE, 0x64, 0x53, 0x69, 0x7A,
    ];

    private readonly byte[] _key;
    private readonly Method _method;

    private PdfSecurity(byte[] key, Method method, PdfMap dictionary)
    {
        _key = key;
        _method = method;
        Dictionary = dictionary;
    }

    /// <summary>파일에 적을 암호화 정보(/Encrypt).</summary>
    public PdfMap Dictionary { get; }

    /// <summary>키를 만들 때 쓴 파일 식별자(/ID). 새 암호는 식별자와 관계없으므로 null이다.</summary>
    public object? Identifier { get; private init; }

    /// <summary>문서 정보(XMP)는 암호화하지 않는 문서인가.</summary>
    public bool SkipsMetadata => Dictionary.Is("/EncryptMetadata", "false");

    private static InvalidDataException Unsupported() => new("이 PDF의 암호화 방식은 지원하지 않아 저장하지 못했습니다.");

    // ---- 새 암호 ----

    /// <summary>AES-256으로 암호를 건다. 열기 암호와 소유자 암호가 같고 아무것도 제한하지 않는다.</summary>
    public static PdfSecurity Create(string password)
    {
        ArgumentException.ThrowIfNullOrEmpty(password);
        byte[] secret = Encoding.UTF8.GetBytes(password);
        if (secret.Length > 127) throw new ArgumentException("암호가 너무 깁니다.", nameof(password));
        byte[] key = RandomNumberGenerator.GetBytes(32);

        byte[] salts = RandomNumberGenerator.GetBytes(32);
        byte[] user = [.. Hash([.. secret, .. salts[..8]], secret, []), .. salts[..16]];
        byte[] userKey = Wrap(key, Hash([.. secret, .. salts[8..16]], secret, []));
        byte[] owner = [.. Hash([.. secret, .. salts[16..24], .. user], secret, user), .. salts[16..32]];
        byte[] ownerKey = Wrap(key, Hash([.. secret, .. salts[24..32], .. user], secret, user));

        const int permissions = -4;
        var check = new byte[16];
        BinaryPrimitives.WriteInt32LittleEndian(check, permissions);
        check.AsSpan(4, 4).Fill(0xFF);
        "Tadb"u8.CopyTo(check.AsSpan(8));
        RandomNumberGenerator.Fill(check.AsSpan(12));
        using var aes = Aes.Create();
        aes.Key = key;

        var filter = new PdfMap
        {
            ["/Type"] = new PdfToken("/CryptFilter"),
            ["/CFM"] = new PdfToken("/AESV3"),
            ["/AuthEvent"] = new PdfToken("/DocOpen"),
            ["/Length"] = PdfToken.Of(32),
        };
        return new PdfSecurity(key, Method.Aes256, new PdfMap
        {
            ["/Filter"] = new PdfToken("/Standard"),
            ["/V"] = PdfToken.Of(5),
            ["/R"] = PdfToken.Of(6),
            ["/Length"] = PdfToken.Of(256),
            ["/P"] = PdfToken.Of(permissions),
            ["/U"] = user,
            ["/UE"] = userKey,
            ["/O"] = owner,
            ["/OE"] = ownerKey,
            ["/Perms"] = aes.EncryptEcb(check, PaddingMode.None),
            ["/EncryptMetadata"] = new PdfToken("true"),
            ["/CF"] = new PdfMap { ["/StdCF"] = filter },
            ["/StmF"] = new PdfToken("/StdCF"),
            ["/StrF"] = new PdfToken("/StdCF"),
        });
    }

    /// <summary>파일 키를 암호에서 만든 키로 감싼다.</summary>
    private static byte[] Wrap(byte[] key, byte[] wrapper)
    {
        using var aes = Aes.Create();
        aes.Key = wrapper;
        return aes.EncryptCbc(key, new byte[16], PaddingMode.None);
    }

    private static byte[] Unwrap(byte[] wrapped, byte[] wrapper)
    {
        using var aes = Aes.Create();
        aes.Key = wrapper;
        return aes.DecryptCbc(wrapped.AsSpan(0, 32), new byte[16], PaddingMode.None);
    }

    /// <summary>R6의 해시(알고리즘 2.B).</summary>
    private static byte[] Hash(byte[] input, byte[] password, byte[] user)
    {
        byte[] key = SHA256.HashData(input);
        using var aes = Aes.Create();
        for (int round = 0; ; round++)
        {
            byte[] unit = [.. password, .. key, .. user];
            var repeated = new byte[unit.Length * 64];
            for (int index = 0; index < 64; index++) unit.CopyTo(repeated, index * unit.Length);
            aes.Key = key[..16];
            byte[] encrypted = aes.EncryptCbc(repeated, key.AsSpan(16, 16), PaddingMode.None);
            int sum = 0;
            for (int index = 0; index < 16; index++) sum += encrypted[index];
            key = (sum % 3) switch
            {
                0 => SHA256.HashData(encrypted),
                1 => SHA384.HashData(encrypted),
                _ => SHA512.HashData(encrypted),
            };
            if (round >= 63 && encrypted[^1] <= round - 31) return key[..32];
        }
    }

    // ---- 기존 암호 ----

    /// <summary>이미 걸려 있는 암호의 키를 구한다. 새로 쓰는 문자열을 같은 키로 암호화하는 데 쓴다.</summary>
    /// <param name="password">문서를 연 암호. 열기 암호와 소유자 암호 중 어느 것이든 된다.</param>
    /// <exception cref="InvalidDataException">지원하지 않는 방식이다.</exception>
    public static PdfSecurity Open(PdfFile file, string? password)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (file.Resolve(file.Trailer["/Encrypt"]) is not PdfMap map || !map.Is("/Filter", "/Standard")) throw Unsupported();
        int version = Number(file, map, "/V") ?? 0;
        int revision = Number(file, map, "/R") ?? 0;
        byte[] owner = Text(file, map, "/O");
        byte[] user = Text(file, map, "/U");
        // 옛 문서는 영문이 아닌 암호를 앱마다 다르게 적었다.
        byte[][] candidates = [Encoding.UTF8.GetBytes(password ?? ""), Encoding.Latin1.GetBytes(password ?? "")];
        foreach (byte[] secret in candidates)
        {
            byte[]? key = revision >= 5
                ? OpenModern(secret, revision, owner, user, Text(file, map, "/OE"), Text(file, map, "/UE"))
                : OpenLegacy(file, map, secret, version, revision, owner, user);
            if (key is not null) return new PdfSecurity(key, MethodOf(file, map, version), map);
        }
        throw Unsupported();
    }

    /// <summary>이미 걸려 있는 암호와 제한을 새로 쓰는 파일에 그대로 걸 수 있게 한다.</summary>
    /// <exception cref="InvalidDataException">지원하지 않는 방식이다.</exception>
    public static PdfSecurity Reuse(PdfFile file, string? password)
    {
        var opened = Open(file, password);
        var map = file.Detach(opened.Dictionary) as PdfMap ?? throw Unsupported();
        // 문자열과 스트림을 서로 다르게 암호화한 문서는 만들 수 없다.
        if ((map["/StmF"] as PdfToken?)?.Text != (map["/StrF"] as PdfToken?)?.Text) throw Unsupported();
        return new PdfSecurity(opened._key, opened._method, map)
        {
            Identifier = file.Trailer["/ID"] is { } identifier ? file.Detach(identifier) : null,
        };
    }

    private static int? Number(PdfFile file, PdfMap map, string key) => file.Resolve(map[key]) is PdfToken token ? token.Integer : null;

    private static byte[] Text(PdfFile file, PdfMap map, string key) => file.Resolve(map[key]) as byte[] ?? throw Unsupported();

    /// <summary>문자열에 쓰는 암호화 방식.</summary>
    private static Method MethodOf(PdfFile file, PdfMap map, int version)
    {
        if (version is 1 or 2) return Method.Rc4;
        if (map["/StrF"] is not PdfToken name || name.Text == "/Identity") return Method.None;
        var filter = file.Resolve((file.Resolve(map["/CF"]) as PdfMap)?[name.Text]) as PdfMap;
        return (filter?["/CFM"] as PdfToken?)?.Text switch
        {
            "/None" => Method.None,
            "/V2" => Method.Rc4,
            "/AESV2" => Method.Aes128,
            "/AESV3" => Method.Aes256,
            _ => throw Unsupported(),
        };
    }

    private static byte[]? OpenModern(byte[] secret, int revision, byte[] owner, byte[] user, byte[] ownerKey, byte[] userKey)
    {
        if (owner.Length < 48 || user.Length < 48 || ownerKey.Length < 32 || userKey.Length < 32) throw Unsupported();
        if (secret.Length > 127) secret = secret[..127];
        byte[] known = user[..48];
        byte[] Digest(byte[] salt, byte[] extra) => revision == 5
            ? SHA256.HashData((byte[])[.. secret, .. salt, .. extra])
            : Hash([.. secret, .. salt, .. extra], secret, extra);
        if (Digest(owner[32..40], known).AsSpan().SequenceEqual(owner.AsSpan(0, 32))) return Unwrap(ownerKey, Digest(owner[40..48], known));
        if (Digest(user[32..40], []).AsSpan().SequenceEqual(user.AsSpan(0, 32))) return Unwrap(userKey, Digest(user[40..48], []));
        return null;
    }

    private static byte[] Pad(byte[] secret) => [.. secret.Concat(Padding).Take(32)];

    private static byte[]? OpenLegacy(PdfFile file, PdfMap map, byte[] secret, int version, int revision, byte[] owner, byte[] user)
    {
        if (revision is < 2 or > 4 || owner.Length < 32 || user.Length < 16) throw Unsupported();
        int length = version == 1 ? 5 : version == 4 ? 16 : Math.Clamp((Number(file, map, "/Length") ?? 40) / 8, 5, 16);
        byte[] id = file.Resolve(file.Trailer["/ID"]) is List<object> { Count: > 0 } ids && file.Resolve(ids[0]) is byte[] first ? first : [];
        // 부호 없는 수로 적은 파일도 있다.
        if (file.Resolve(map["/P"]) is not PdfToken { Text: var bitText } || !long.TryParse(bitText, CultureInfo.InvariantCulture, out long permissions)) throw Unsupported();
        bool skipsMetadata = revision >= 4 && map.Is("/EncryptMetadata", "false");

        byte[]? Try(byte[] padded)
        {
            var bits = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(bits, unchecked((int)permissions));
            byte[] tail = skipsMetadata ? [0xFF, 0xFF, 0xFF, 0xFF] : [];
            byte[] key = Digest([.. padded, .. owner[..32], .. bits, .. id, .. tail], revision, length);
            if (revision == 2) return Rc4(Padding, key).AsSpan().SequenceEqual(user.AsSpan(0, Math.Min(user.Length, 32))) ? key : null;
            byte[] check = MD5.HashData((byte[])[.. Padding, .. id]);
            for (int round = 0; round < 20; round++) check = Rc4(check, Mix(key, round));
            return check.AsSpan().SequenceEqual(user.AsSpan(0, 16)) ? key : null;
        }

        if (Try(Pad(secret)) is { } opened) return opened;
        // 소유자 암호로 열었으면 먼저 열기 암호를 풀어낸다.
        byte[] ownerKey = Digest(Pad(secret), revision, length);
        byte[] inner = owner[..32];
        for (int round = revision == 2 ? 0 : 19; round >= 0; round--) inner = Rc4(inner, Mix(ownerKey, round));
        return Try(inner);
    }

    private static byte[] Digest(byte[] input, int revision, int length)
    {
        byte[] hash = MD5.HashData(input);
        if (revision >= 3)
        {
            for (int round = 0; round < 50; round++) hash = MD5.HashData(hash.AsSpan(0, length));
        }
        return hash[..length];
    }

    private static byte[] Mix(byte[] key, int round) => [.. key.Select(value => (byte)(value ^ round))];

    // ---- 암호화 ----

    /// <summary>개체 하나에 들어 있는 문자열이나 스트림을 암호화한다.</summary>
    public byte[] Encrypt(ReadOnlySpan<byte> data, int number, int generation)
    {
        if (_method == Method.None) return data.ToArray();
        if (_method == Method.Rc4) return Rc4(data.ToArray(), ObjectKey(number, generation));
        byte[] vector = RandomNumberGenerator.GetBytes(16);
        using var aes = Aes.Create();
        aes.Key = _method == Method.Aes256 ? _key : ObjectKey(number, generation);
        return [.. vector, .. aes.EncryptCbc(data, vector, PaddingMode.PKCS7)];
    }

    private byte[] ObjectKey(int number, int generation)
    {
        byte[] suffix = [(byte)number, (byte)(number >> 8), (byte)(number >> 16), (byte)generation, (byte)(generation >> 8)];
        byte[] salt = _method == Method.Aes128 ? "sAlT"u8.ToArray() : [];
        return MD5.HashData((byte[])[.. _key, .. suffix, .. salt])[..Math.Min(_key.Length + 5, 16)];
    }

    private static byte[] Rc4(byte[] data, byte[] key)
    {
        var state = new byte[256];
        for (int index = 0; index < 256; index++) state[index] = (byte)index;
        for (int index = 0, other = 0; index < 256; index++)
        {
            other = (other + state[index] + key[index % key.Length]) & 255;
            (state[index], state[other]) = (state[other], state[index]);
        }
        var result = new byte[data.Length];
        for (int position = 0, index = 0, other = 0; position < data.Length; position++)
        {
            index = (index + 1) & 255;
            other = (other + state[index]) & 255;
            (state[index], state[other]) = (state[other], state[index]);
            result[position] = (byte)(data[position] ^ state[(state[index] + state[other]) & 255]);
        }
        return result;
    }
}
