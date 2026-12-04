using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using RAG.Knowledge.AI.Options;

namespace RAG.Knowledge.AI.Infrastructure.Documents;

/// <summary>
/// Stores original documents on the local filesystem. Keys are derived from a hash of
/// (tenantId, documentId), never from client-supplied filenames, so path traversal
/// is impossible. Swap this for object storage by implementing IDocumentBlobStore.
/// </summary>
public sealed class LocalDocumentBlobStore : IDocumentBlobStore
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Locks = new();
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly string _root;

    public LocalDocumentBlobStore(IOptions<DocumentStoreOptions> options, IWebHostEnvironment environment)
        : this(ResolveRoot(options.Value.RootPath, environment.ContentRootPath))
    {
    }

    /// <summary>Direct-root constructor used by tests and alternative hosts.</summary>
    public LocalDocumentBlobStore(string rootPath)
    {
        if (string.IsNullOrWhiteSpace(rootPath)) throw new ArgumentException("A root path is required.", nameof(rootPath));
        _root = Path.GetFullPath(rootPath);
        Directory.CreateDirectory(_root);
    }

    public async Task SaveAsync(
        string documentId,
        string? tenantId,
        string fileName,
        string? contentType,
        int documentVersion,
        byte[] bytes,
        CancellationToken cancellationToken)
    {
        var (key, gate) = GetKey(documentId, tenantId);
        await gate.WaitAsync(cancellationToken);
        try
        {
            var pdfPath = Path.Combine(_root, key + ".blob");
            var metaPath = Path.Combine(_root, key + ".json");

            // Write to a sibling temp file first, then atomically replace. A reader can
            // therefore never observe a half-written PDF while a reindex is in flight.
            var temp = Path.Combine(_root, key + "." + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                await using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                                 81920, FileOptions.Asynchronous))
                {
                    await fs.WriteAsync(bytes, cancellationToken);
                    await fs.FlushAsync(cancellationToken);
                }

                var meta = new BlobMetadata(
                    DocumentId: documentId,
                    FileName: SafeFileName(fileName),
                    ContentType: string.IsNullOrWhiteSpace(contentType) ? GuessContentType(fileName) : contentType,
                    DocumentVersion: documentVersion,
                    StoredAt: DateTimeOffset.UtcNow);
                await using (var ms = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(meta, JsonOptions)))
                await using (var fs = new FileStream(metaPath + ".tmp", FileMode.Create, FileAccess.Write, FileShare.None,
                                 4096, FileOptions.Asynchronous))
                {
                    await ms.CopyToAsync(fs, cancellationToken);
                }

                File.Move(temp, pdfPath, overwrite: true);
                File.Move(metaPath + ".tmp", metaPath, overwrite: true);
            }
            finally
            {
                TryDelete(temp);
                TryDelete(metaPath + ".tmp");
            }
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<StoredDocument?> ReadAsync(string documentId, string? tenantId, CancellationToken cancellationToken)
    {
        var (key, gate) = GetKey(documentId, tenantId);
        await gate.WaitAsync(cancellationToken);
        try
        {
            var pdfPath = Path.Combine(_root, key + ".blob");
            if (!File.Exists(pdfPath)) pdfPath = Path.Combine(_root, key + ".pdf"); // legacy stored PDFs
            if (!File.Exists(pdfPath)) return null;

            var metaPath = Path.Combine(_root, key + ".json");
            BlobMetadata? meta = null;
            if (File.Exists(metaPath))
            {
                try
                {
                    meta = JsonSerializer.Deserialize<BlobMetadata>(
                        await File.ReadAllBytesAsync(metaPath, cancellationToken), JsonOptions);
                }
                catch (JsonException)
                {
                    // Corrupt metadata must not prevent serving the PDF itself.
                }
            }

            return new StoredDocument(
                DocumentId: documentId,
                FileName: meta?.FileName ?? "document.pdf",
                ContentType: meta?.ContentType ?? "application/octet-stream",
                Bytes: await File.ReadAllBytesAsync(pdfPath, cancellationToken),
                DocumentVersion: meta?.DocumentVersion ?? 1,
                StoredAt: meta?.StoredAt ?? DateTimeOffset.MinValue);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<bool> DeleteAsync(string documentId, string? tenantId, CancellationToken cancellationToken)
    {
        var (key, gate) = GetKey(documentId, tenantId);
        await gate.WaitAsync(cancellationToken);
        try
        {
            var removed = false;
            removed |= TryDelete(Path.Combine(_root, key + ".blob"));
            removed |= TryDelete(Path.Combine(_root, key + ".pdf"));
            removed |= TryDelete(Path.Combine(_root, key + ".json"));
            return removed;
        }
        finally
        {
            gate.Release();
        }
    }

    private (string Key, SemaphoreSlim Gate) GetKey(string documentId, string? tenantId)
    {
        if (string.IsNullOrWhiteSpace(documentId)) throw new ArgumentException("A document id is required.", nameof(documentId));

        var key = Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes($"{tenantId ?? string.Empty}\u001f{documentId}"))).ToLowerInvariant();

        // Defensive: the key is a hex hash, but verify confinement anyway.
        var full = Path.GetFullPath(Path.Combine(_root, key + ".blob"));
        if (!full.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new InvalidOperationException("Resolved blob path escaped the configured root.");

        return (key, Locks.GetOrAdd(key, _ => new SemaphoreSlim(1, 1)));
    }

    private static string ResolveRoot(string configured, string contentRoot)
        => Path.IsPathRooted(configured) ? Path.GetFullPath(configured) : Path.GetFullPath(Path.Combine(contentRoot, configured));

    private static string SafeFileName(string? fileName)
    {
        var name = Path.GetFileName((fileName ?? "document.pdf").Replace('\\', '/').Replace('/', '_'));
        foreach (var invalid in Path.GetInvalidFileNameChars())
            name = name.Replace(invalid, '_');
        name = name.Trim().TrimStart('.', '_');
        return string.IsNullOrWhiteSpace(name) ? "document.pdf" : name;
    }

    private static string GuessContentType(string fileName) => Path.GetExtension(fileName).ToLowerInvariant() switch
    {
        ".pdf" => "application/pdf",
        ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        ".md" or ".markdown" => "text/markdown; charset=utf-8",
        ".txt" => "text/plain; charset=utf-8",
        _ => "application/octet-stream"
    };

    private static bool TryDelete(string path)
    {
        try
        {
            if (!File.Exists(path)) return false;
            File.Delete(path);
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private sealed record BlobMetadata(
        string DocumentId,
        string FileName,
        string ContentType,
        int DocumentVersion,
        DateTimeOffset StoredAt);
}
