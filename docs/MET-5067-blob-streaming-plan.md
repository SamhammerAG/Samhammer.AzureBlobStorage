# MET-5067 – Samhammer.AzureBlobStorage: plan (agreed state, not implemented yet)

Base: master at 10.1.1.
Versioning comes from the git tag (`cicd.yaml`: `dotnet pack -p:Version=<tag>`); the csproj has no `<Version>`. TFM stays netstandard2.1.
Azure.Storage.Blobs 12.27.0 already has everything needed → **no dependency changes**.

Guiding rule (user): visible compile-time breaks are OK if they are in the release notes. Hidden changes (behaviour, runtime-only failures) are not.

## 1. Analysis: RecyclableMemoryStream for large blobs (unchanged findings)

Current flow (`AzureBlobStorageService.cs:87-98`): `ExistsAsync`(container) → `ExistsAsync`(blob) → `GetPropertiesAsync` → `DownloadToAsync(pooledStream)` → Position=0 → return.
- Data goes into 128 KiB small-pool blocks, and each one is an LOH object. With the library caps (`MaxSmallPoolFreeBytes` 1 MB ≈ 8 blocks, `MaxLargePoolFreeBytes` 10 MB), almost all blocks of a large file become LOH garbage after Dispose. The manager is static, so the first options win.
- Not disposed: the finalizer returns the blocks later. That's delayed, not a permanent leak. ASP.NET Core `File()` (FileStreamResult) disposes the stream.
- Helps: no doubling/copying growth, no single huge array, seekable with known length (needed by consumers that parse files, e.g. Excel/ZIP).
- Doesn't help: peak RAM = file size × concurrent downloads, time to first byte = full download plus 3 round trips, no cancellation.

## 2. API (final)

Old signatures stay **unchanged** and call the new overloads with `new XOptions()` (default values). `null` options are treated like `new XOptions()` (same convention as the Azure SDK option bags). New overloads are **plain interface members** (no default interface methods). The options class always sits in 2nd position and holds **only the new settings**. `containerName` / `ignoreNonExistentContainer` stay plain parameters as in all other methods.

```csharp
public enum BlobContentMode
{
    /// Default, as before: whole blob downloaded into a seekable pooled MemoryStream.
    Buffered = 0,

    /// Azure network stream, passed through directly: not seekable, read once, caller must dispose Content.
    /// The SDK resumes interrupted reads from Azure automatically.
    Streaming = 1,
}

/// Options for GetBlobContentsAsync. Every default = behaviour of the old overload; null options = all defaults.
public class BlobContentOptions
{
    /// How Content is provided. Default: Buffered (as before).
    public BlobContentMode Mode { get; set; } = BlobContentMode.Buffered;
}

/// Options for GetBlobUrlAsync. Every default = behaviour of the old overload; null options = all defaults.
public class BlobUrlOptions
{
    /// File name the browser saves the download as (Content-Disposition: attachment).
    /// null/empty: no Content-Disposition in the SAS, URL exactly as before.
    public string DownloadFileName { get; set; }

    /// How long the URL stays valid, from now. null: FileUrlExpires from config, or 1 day if not set (as before). Must be > 0.
    public TimeSpan? ExpiresIn { get; set; }
}

// IAzureBlobStorageService – new members next to the unchanged old ones:
Task<BlobContract> GetBlobContentsAsync(string blobName, BlobContentOptions options, string containerName = null, bool ignoreNonExistentContainer = false, CancellationToken cancellationToken = default);
Task<string> GetBlobUrlAsync(string blobName, BlobUrlOptions options, string containerName = null, bool ignoreNonExistentContainer = false);
```
Visible changes for the release notes: new interface members (hand-written implementers must add them; mocks are unaffected), and a literal `null` as 2nd argument (`GetBlobContentsAsync(name, null)`) becomes ambiguous → compile error, fix with `(string)null` or a named argument.

### Streaming behaviour
- Same existence checks and `ApplicationException`s as before.
- **Keeps `GetPropertiesAsync`**, so the contract is filled exactly like Buffered (incl. AccessTier) via the existing mapper. No ETag/IfMatch.
- `blobClient.DownloadStreamingAsync(cancellationToken: ct)` → `Content = result.Value.Content` (SDK retriable stream; resumes the API↔Azure leg on transient network errors). Browser↔API drops are not covered.
- `BlobContract` stays unchanged (no IDisposable). Disposal of `Content` is documented in XML doc + README.
- `OpenReadAsync` / a seekable mode: not included (chunked range requests, no benefit for a plain download).
- Buffered stays unchanged (`GetPropertiesAsync` + `DownloadToAsync`). CancellationToken is also passed through in Buffered via the new overload.

### SAS behaviour
- `DownloadFileName` set → `BlobSasBuilder.ContentDisposition = attachment; filename="<ascii fallback>"; filename*=UTF-8''<RFC 5987 encoded>` via an internal helper (non-ASCII → `_` in the fallback, escape `"`/`\`, strip CR/LF).
- `ExpiresIn` → `ExpiresOn = now + ExpiresIn`, else `FileUrlExpires`, else 1 day. `ExpiresIn <= 0` → `ArgumentOutOfRangeException`.
- `CanGenerateSasUri == false` → unchanged (the existing code then throws a NullReferenceException on `uri.AbsoluteUri`; not fixed to avoid a behaviour change).
- Cleanup: `BlobContainerSasPermissions.Read` → `BlobSasPermissions.Read` (same `sp=r`, no behaviour change).
- No content-type override.

## 3. Tests, README, version
- Test project `Samhammer.AzureBlobStorage.Test` (xUnit, NSubstitute, FluentAssertions). The existing IntegrationTest only runs with a connection string and an attached debugger. New **unit tests** run in CI, without new packages:
  - Content-Disposition helper (ASCII, umlauts/€, quotes, CR/LF, spaces).
  - SAS via a real `BlobServiceClient` + `StorageSharedKeyCredential` with a dummy key and `ignoreNonExistentContainer: true` (no network): `rscd` present/absent, expiry from ExpiresIn / FileUrlExpires / 1 day, **old overload == new overload with null/default options**.
  - Contents via substituted Blob clients + `BlobsModelFactory`: Streaming uses `DownloadStreamingAsync` and maps properties. Buffered and the old overload behave as before.
- Extend IntegrationTest: Streaming roundtrip, SAS with filename (check the `Content-Disposition` header).
- README: new overloads + option tables with defaults, disposal note, **controller sample** (`File()`, `Response.ContentLength = blob.Size`, `CancellationToken` → `HttpContext.RequestAborted`), RMS note for large files, fix the outdated existing signatures.
- Version **10.2.0** = git tag after the merge. One release for both features. No third-party updates.

## 4. Commits (feature branch following the repo's naming, e.g. `MET-5067-blob-streaming` → PR to master)
1. `MET-5067: add streaming mode to GetBlobContentsAsync`: enum, BlobContentOptions, overload, unit tests.
2. `MET-5067: allow download filename and expiry for SAS urls`: BlobUrlOptions, overload, helper, permissions cleanup, unit tests.
3. `MET-5067: document streaming and SAS options`: README incl. controller sample, integration test additions.
