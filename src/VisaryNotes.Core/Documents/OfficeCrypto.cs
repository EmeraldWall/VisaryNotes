using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using static VisaryNotes.Core.Documents.LittleEndian;
using static VisaryNotes.Core.Localization.L;

namespace VisaryNotes.Core.Documents;

/// <summary>
/// Opens Word, Excel and PowerPoint files that have a password (MS-OFFCRYPTO): the "agile" form of Office 2010 and
/// later, and the "standard" form of Office 2007. The result is the plain .docx, .xlsx or .pptx inside.
/// </summary>
internal static class OfficeCrypto
{
    /// <summary>Excel locks workbooks that are only read only with this password, and opens them without asking.</summary>
    private const string ExcelDefault = "VelvetSweatshop";
    /// <summary>Files made by Office ask for 50,000 or 100,000 rounds. A file that asks for far more would hang the phone.</summary>
    private const int MostRounds = 10_000_000;

    private static readonly XNamespace E = "http://schemas.microsoft.com/office/2006/encryption";
    private static readonly XNamespace P = "http://schemas.microsoft.com/office/2006/keyEncryptor/password";

    public static byte[] Open(CompoundFile file, string? password)
    {
        var info = file.Stream("EncryptionInfo");
        var package = file.Stream("EncryptedPackage");
        if (info is null || package is null || info.Length < 8 || package.Length < 8)
            throw new DocumentReadException(T("This file is damaged or was not downloaded completely."));
        var length = BitConverter.ToInt64(package, 0);
        if (length < 0 || length > package.Length - 8)
            throw new DocumentReadException(T("This file is damaged or was not downloaded completely."));
        var (major, minor) = (U16(info, 0), U16(info, 2));
        Func<string, byte[]?> open = (major, minor) switch
        {
            (4, 4) => Agile(info, package, (int)length),
            (2 or 3 or 4, 2) => Standard(info, package, (int)length),
            _ => throw new DocumentReadException(T("This file is locked in a way VisaryNotes cannot open. Ask the sender for a copy without a password."))
        };
        return open(password ?? ExcelDefault) ?? throw new PasswordNeededException();
    }

    private static Func<string, byte[]?> Agile(byte[] info, byte[] package, int length)
    {
        XElement root;
        using (var reader = XmlReader.Create(new MemoryStream(info, 8, info.Length - 8), OdtReader.SafeXml()))
            root = XElement.Load(reader);
        var data = root.Element(E + "keyData")!;
        var lockOn = root.Descendants(P + "encryptedKey").First();
        byte[] Bytes(XElement e, string name) => Convert.FromBase64String((string)e.Attribute(name)!);
        int Number(XElement e, string name) => (int)e.Attribute(name)!;
        HashAlgorithmName Hash(XElement e) => new(((string)e.Attribute("hashAlgorithm")!).Replace("-", ""));
        if (((string)data.Attribute("cipherAlgorithm")!, (string)lockOn.Attribute("cipherAlgorithm")!) != ("AES", "AES") || Number(lockOn, "spinCount") is < 0 or > MostRounds)
            throw new DocumentReadException(T("This file is locked in a way VisaryNotes cannot open. Ask the sender for a copy without a password."));

        return password =>
        {
            var hash = Hash(lockOn);
            var salt = Bytes(lockOn, "saltValue");
            var keyBytes = Number(lockOn, "keyBits") / 8;
            var rounds = Spin(hash, salt, password, Number(lockOn, "spinCount"));
            byte[] Part(ReadOnlySpan<byte> block, string name) =>
                Aes(Fit(CryptographicOperations.HashData(hash, [.. rounds, .. block]), keyBytes), Fit(salt, 16), Bytes(lockOn, name));

            var input = Part([0xfe, 0xa7, 0xd2, 0x76, 0x3b, 0x4b, 0x9e, 0x79], "encryptedVerifierHashInput");
            var expected = Part([0xd7, 0xaa, 0x0f, 0x6d, 0x30, 0x61, 0x34, 0x4e], "encryptedVerifierHashValue");
            var actual = CryptographicOperations.HashData(hash, input.AsSpan(0, Number(lockOn, "saltSize")));
            if (!expected.AsSpan(0, actual.Length).SequenceEqual(actual))
                return null;
            var key = Part([0x14, 0x6e, 0x0b, 0xe7, 0xab, 0xac, 0xd0, 0xd6], "encryptedKeyValue")[..keyBytes];

            // The file is locked in parts of 4096 bytes, each with its own start value.
            var (dataHash, dataSalt) = (Hash(data), Bytes(data, "saltValue"));
            var plain = new byte[package.Length - 8 + 16];
            for (int at = 0, n = 0; at < length; at += 4096, n++)
            {
                var size = Math.Min(4096, (package.Length - 8 - at) / 16 * 16);
                if (size <= 0)
                    break;
                var iv = Fit(CryptographicOperations.HashData(dataHash, [.. dataSalt, .. BitConverter.GetBytes(n)]), 16);
                Aes(key, iv, package.AsSpan(8 + at, size)).CopyTo(plain, at);
            }
            return plain[..length];
        };
    }

    private static Func<string, byte[]?> Standard(byte[] info, byte[] package, int length)
    {
        // Version, flags, header size, header (sizes at fixed places), then the verifier.
        var header = 12;
        var headerSize = I32(info, 8);
        var algorithm = I32(info, header + 8);
        var keyBytes = I32(info, header + 16) / 8;
        var at = header + headerSize;
        if (algorithm is not (0x660E or 0x660F or 0x6610) || keyBytes is not (16 or 24 or 32) || headerSize < 32 || at + 4 + 16 + 16 + 4 + 32 > info.Length)
            throw new DocumentReadException(T("This file is locked in a way VisaryNotes cannot open. Ask the sender for a copy without a password."));
        var salt = info[(at + 4)..(at + 20)];
        var verifier = info[(at + 20)..(at + 36)];
        var verifierHash = info[(at + 40)..(at + 72)];

        return password =>
        {
            var rounds = Spin(HashAlgorithmName.SHA1, salt, password, 50_000);
            var final = SHA1.HashData([.. rounds, 0, 0, 0, 0]);
            byte[] Derive(byte fill)
            {
                var block = new byte[64];
                Array.Fill(block, fill);
                for (var i = 0; i < final.Length; i++)
                    block[i] ^= final[i];
                return SHA1.HashData(block);
            }
            byte[] key = [.. Derive(0x36), .. Derive(0x5c)];
            using var aes = System.Security.Cryptography.Aes.Create();
            aes.Key = key[..keyBytes];
            var expected = SHA1.HashData(aes.DecryptEcb(verifier, PaddingMode.None));
            if (!aes.DecryptEcb(verifierHash, PaddingMode.None).AsSpan(0, 20).SequenceEqual(expected))
                return null;
            return aes.DecryptEcb(package.AsSpan(8, (package.Length - 8) / 16 * 16), PaddingMode.None)[..length];
        };
    }

    /// <summary>The slow part, on purpose: a password is hashed many times so that guessing takes long.</summary>
    private static byte[] Spin(HashAlgorithmName algorithm, byte[] salt, string password, int count)
    {
        using var hash = IncrementalHash.CreateHash(algorithm);
        hash.AppendData(salt);
        hash.AppendData(Encoding.Unicode.GetBytes(password));
        var h = hash.GetHashAndReset();
        Span<byte> number = stackalloc byte[4];
        for (var i = 0; i < count; i++)
        {
            BitConverter.TryWriteBytes(number, i);
            hash.AppendData(number);
            hash.AppendData(h);
            hash.GetHashAndReset(h);
        }
        return h;
    }

    private static byte[] Aes(byte[] key, byte[] iv, ReadOnlySpan<byte> data)
    {
        using var aes = System.Security.Cryptography.Aes.Create();
        aes.Key = key;
        return aes.DecryptCbc(data, iv, PaddingMode.None);
    }

    /// <summary>Cut to a length, or filled up with 0x36.</summary>
    private static byte[] Fit(byte[] value, int length)
    {
        var fit = new byte[length];
        Array.Fill(fit, (byte)0x36);
        value.AsSpan(0, Math.Min(value.Length, length)).CopyTo(fit);
        return fit;
    }
}
