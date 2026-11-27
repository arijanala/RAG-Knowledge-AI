using System.Security.Cryptography;
using System.Text;

namespace RAG.Knowledge.AI.Infrastructure.Text;

/// <summary>Deterministic RFC-4122 version-5-style GUID from a string name. Makes Qdrant upserts idempotent.</summary>
public static class StableGuid
{
    private static readonly Guid DnsNamespace = Guid.Parse("6ba7b810-9dad-11d1-80b4-00c04fd430c8");

    public static Guid FromName(string name, Guid? ns = null)
    {
        var namespaceBytes = (ns ?? DnsNamespace).ToByteArray();
        SwapEndian(namespaceBytes);
        var nameBytes = Encoding.UTF8.GetBytes(name);

        var input = new byte[namespaceBytes.Length + nameBytes.Length];
        Buffer.BlockCopy(namespaceBytes, 0, input, 0, namespaceBytes.Length);
        Buffer.BlockCopy(nameBytes, 0, input, namespaceBytes.Length, nameBytes.Length);

        var hash = MD5.HashData(input); // 16 bytes; version 5 uses SHA-1 truncated, MD5 keeps it simple & stable
        hash[6] = (byte)((hash[6] & 0x0F) | 0x50); // version 5
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80); // variant

        var result = new byte[16];
        Buffer.BlockCopy(hash, 0, result, 0, 16);
        SwapEndian(result);
        return new Guid(result);
    }

    public static Guid FromName(string name) => FromName(name, null);

    private static void SwapEndian(byte[] guid)
    {
        // GUID byte order on disk differs from RFC-4122; normalize.
        (guid[0], guid[3]) = (guid[3], guid[0]);
        (guid[1], guid[2]) = (guid[2], guid[1]);
        (guid[4], guid[5]) = (guid[5], guid[4]);
        (guid[6], guid[7]) = (guid[7], guid[6]);
    }
}
