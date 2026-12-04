using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using LiteDB;
using WonderBuild.Core.History;

namespace WonderBuild.Persistence.LiteDb;

public sealed class ContextBlobStore
{
    private const int LargeBlobThresholdBytes = 256 * 1024; // 256 KB
    private readonly ILiteDatabase _db;
    private readonly ILiteCollection<BsonDocument> _blobCollection;

    public ContextBlobStore(ILiteDatabase db)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _blobCollection = _db.GetCollection<BsonDocument>("context_blobs");
    }

    public string PutBlob(string content)
    {
        ArgumentNullException.ThrowIfNull(content);

        byte[] bytes = Encoding.UTF8.GetBytes(content);
        string hash = Convert.ToHexString(SHA256.HashData(bytes));

        var existing = _blobCollection.FindById(hash);
        if (existing != null)
        {
            int currentRefCount = existing["ref_count"].AsInt32;
            existing["ref_count"] = currentRefCount + 1;
            _blobCollection.Update(existing);
            return hash;
        }

        var doc = new BsonDocument
        {
            ["_id"] = hash,
            ["byte_length"] = bytes.Length,
            ["ref_count"] = 1
        };

        if (bytes.Length > LargeBlobThresholdBytes)
        {
            using var ms = new MemoryStream(bytes);
            _db.FileStorage.Upload(hash, hash, ms);
            doc["is_filestore"] = true;
        }
        else
        {
            doc["data"] = bytes;
            doc["is_filestore"] = false;
        }

        _blobCollection.Insert(doc);
        return hash;
    }

    public string? GetBlob(string hash)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hash);

        var doc = _blobCollection.FindById(hash);
        if (doc == null)
        {
            return null;
        }

        if (doc.TryGetValue("is_filestore", out var isFile) && isFile.AsBoolean)
        {
            var file = _db.FileStorage.FindById(hash);
            if (file == null) return null;

            using var ms = new MemoryStream((int)file.Length);
            file.CopyTo(ms);
            return Encoding.UTF8.GetString(ms.ToArray());
        }

        if (doc.TryGetValue("data", out var dataVal) && dataVal.IsBinary)
        {
            return Encoding.UTF8.GetString(dataVal.AsBinary);
        }

        return null;
    }

    public void ReleaseBlob(string hash)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hash);

        var doc = _blobCollection.FindById(hash);
        if (doc == null)
        {
            return;
        }

        int refCount = doc["ref_count"].AsInt32 - 1;
        if (refCount <= 0)
        {
            if (doc.TryGetValue("is_filestore", out var isFile) && isFile.AsBoolean)
            {
                _db.FileStorage.Delete(hash);
            }

            _blobCollection.Delete(hash);
        }
        else
        {
            doc["ref_count"] = refCount;
            _blobCollection.Update(doc);
        }
    }
}