# Samhammer.AzureBlobStorage

This package provides access to the azure blob storage over the azure sdk. It includes basic access functionality to upload and download files.

## How to add this to your project:
- reference this package to your main project: https://www.nuget.org/packages/Samhammer.AzureBlobStorage/
- initialize the connection in Program.cs
- add the health check to Program.cs (optional)
- add the connection configuration to the appsettings (if the lib is initialized with IConfiguration in Program.cs)
- inject IAzureBlobStorageService to your service

#### Example Program.cs:
```csharp
var builder = WebApplication.CreateBuilder(args);

builder.Services.AddDefaultAzureBlobStorage(builder.Configuration);
builder.Services.AddHealthChecks().AddDefaultAzureBlobStorage()
```

#### Example appsettings configuration:
```json
"AzureBlobStorageOptions": {
  "ConnectionString": "DefaultEndpointsProtocol=https;AccountName=xxxxxx;AccountKey=xxxxxx;EndpointSuffix=core.windows.net",
  "ContainerName": "DefaultContainerName",
  //The time for expiring the SAS url download file. Format value is "d.HH:mm". Default is 1 day.
  "FileUrlExpires ": "1.00:00",
},
```
```json
//Reference https://github.com/microsoft/Microsoft.IO.RecyclableMemoryStream.
"StreamManagerOptions": {
  //Maximum number of bytes to keep available in the small pool before future buffers get dropped for garbage collection.
  "MaxSmallPoolFreeBytes": 1000000,
  //Maximum number of bytes to keep available in the large pool before future buffers get dropped for garbage collection.
  "MaxLargePoolFreeBytes": 10000000,
},
```
The stream manager is used for `GetBlobContentsAsync` in the default `Buffered` mode. For large files it keeps only a small part of the buffers for reuse, so consider `BlobContentMode.Streaming` or `GetBlobUrlAsync` for large downloads (see below).

#### Example to inject the service
```csharp
public MyClass(IAzureBlobStorageService storageService)
{
}
```

## How to use this in your project:
Here are some examples how to use the IAzureBlobStorageService in your project.

### Upload blob
```csharp
//Upload a file to the specified container or the default container if not specified and to root if no folder name is specified.
//Optional blob index tags can be set with tags.
Task UploadBlobAsync(string blobName, string contentType, Stream content, string containerName = null, string folderName = null, IDictionary<string, string> tags = null);
```

Example:
```csharp
await _service.CreateContainerIfNotExistsAsync(containerName);

await using var inputStream = new FileStream("file.txt", FileMode.Open, FileAccess.Read);
await _service.UploadBlobAsync("file.txt", "text/plain", inputStream, containerName);
```

### List blobs
```csharp
//Lists all files inside the specified container or if not specified the default container. Lists files inside of a folder if folder name is specified.
IAsyncEnumerable<BlobInfoContract> ListBlobsInContainerAsync(string containerName = null, string folderName = null);

public class BlobInfoContract
{
    public string Name { get; set; }
    public string BlobType { get; set; }
    public string ContentEncoding { get; set; }
    public string ContentType { get; set; }
    public long? Size { get; set; }
    public DateTimeOffset? DateCreated { get; set; }
    public string AccessTier { get; set; }
}
```

Example:
```csharp
var files = await _service.ListBlobsInContainerAsync(containerName).ToListAsync(); // with nuget package System.Linq.Async

foreach (var f in files)
{
   Console.WriteLine(f.Name);
}
```

### Get blob
```csharp
//Get the blob content. If no container name is specified the default container is used.
//ignoreNonExistentContainer skips the existence checks of container and blob.
Task<BlobContract> GetBlobContentsAsync(string blobName, string containerName = null, bool ignoreNonExistentContainer = false);

//Same with additional options. null options (or default values) behave exactly like the overload above.
Task<BlobContract> GetBlobContentsAsync(string blobName, BlobContentOptions options, string containerName = null, bool ignoreNonExistentContainer = false, CancellationToken cancellationToken = default);

public class BlobContract : BlobInfoContract
{
    public Stream Content { get; set; }
}
```

`BlobContentOptions`:

| Property | Default | Description |
|---|---|---|
| `Mode` | `BlobContentMode.Buffered` | `Buffered`: the whole blob is downloaded into a seekable, pooled memory stream before the method returns (behaviour of the overload without options). `Streaming`: the Azure network stream is returned directly. It is not seekable, can be read only once and must be disposed by the caller. Interrupted reads from Azure are resumed by the Azure SDK. |

Use `Buffered` for small files or when you need to seek in the content (e.g. parsing Excel or ZIP files).
Use `Streaming` for large files that are passed on, e.g. as an API download. With `Buffered` the whole file is held in memory per request and the first byte is only available after the whole download from Azure.

Example:
```csharp
var file = await _service.GetBlobContentsAsync("file.txt", containerName);

await using var azureStream = file.Content;
await using var outputStream = File.Create("file.txt");
await azureStream.CopyToAsync(outputStream);
```

Example of an ASP.NET Core download endpoint with streaming:
```csharp
[HttpGet("{fileName}")]
public async Task<IActionResult> Download(string fileName, CancellationToken cancellationToken) // bound to HttpContext.RequestAborted
{
    var blob = await _service.GetBlobContentsAsync(
        fileName,
        new BlobContentOptions { Mode = BlobContentMode.Streaming },
        cancellationToken: cancellationToken);

    // the stream is not seekable, so File() does not set the length itself; this lets the browser show progress
    Response.ContentLength = blob.Size;

    // File() disposes the stream after the response is written
    return File(blob.Content, blob.ContentType, fileName);
}
```

### Get blob url
```csharp
//Creates a read-only SAS url for the blob. If no container name is specified the default container is used.
//The validity is configured with FileUrlExpires (default 1 day). Requires a connection string with account key.
Task<string> GetBlobUrlAsync(string blobName, string containerName = null, bool ignoreNonExistentContainer = false);

//Same with additional options. null options (or default values) behave exactly like the overload above.
//The cancellationToken cancels the existence checks of container and blob; the SAS itself is created locally.
Task<string> GetBlobUrlAsync(string blobName, BlobUrlOptions options, string containerName = null, bool ignoreNonExistentContainer = false, CancellationToken cancellationToken = default);
```

`BlobUrlOptions`:

| Property | Default | Description |
|---|---|---|
| `DownloadFileName` | `null` | File name the browser uses when saving the download. Azure then responds with `Content-Disposition: attachment` and this name (non-ASCII names are supported). `null`/empty: no Content-Disposition, same url as the overload without options. |
| `ExpiresIn` | `null` | How long the url stays valid, starting now. Must be greater than zero. `null`: `FileUrlExpires` from the configuration, or 1 day if not configured. |

Example:
```csharp
var url = await _service.GetBlobUrlAsync(
    "exports/4711.xlsx",
    new BlobUrlOptions { DownloadFileName = "Export 2026-12.xlsx", ExpiresIn = TimeSpan.FromMinutes(5) });
```

### Delete blob
```csharp
//Deletes a file from the specified container or the default container if not specified.
Task DeleteBlobAsync(string blobName, string containerName = null);
```

### Delete folder
```csharp
//Deletes all files from the specified container or the default container if not specified inside of a specific folder.
Task DeleteFolderAsync(string folderName, string containerName = null);
```

### Create container
```csharp
//Creates a container with the specified name or if no container name is specified the default container.
Task CreateContainerIfNotExistsAsync(string containerName = null);
```

### Get container list
```csharp
//Returns a list of containers that are currently configured in the storage account
IAsyncEnumerable<StorageContainerContract> GetContainersAsync();
```

### Delete container
```csharp
//Deletes a specified container or if no container name is specified the default container.
Task DeleteContainerAsync(string containerName = null);
```

### Get StorageAccount
```csharp
//Returns the name of the storage account. This is the name configured in the connection string.
string GetStorageAccountName()
```

## How to use multiple storages this in your project:
Having multiple storages is also supported by implementing multiple client factories.

```csharp
public class MyClientFactory : IMyClientFactory
{
   private IOptions<MyStorageOptions> Options { get; }

   public MyClientFactory(IOptions<MyStorageOptions> options)
   {
       Options = options;
   }

   public BlobServiceClient GetClient(BlobClientOptions options = null)
   {
       return new BlobServiceClient(Options.Value.ConnectionString, options);
   }

   public string GetDefaultContainerName()
   {
        return Options.Value.ContainerName;
   }
}

public interface IMyClientFactory : IAzureBlobStorageClientFactory
{
}
```
The client and a matching service is then registered like that:

```csharp
var builder = WebApplication.CreateBuilder(args);

builder.Services.AddOptions<MyStorageOptions>();
builder.Services.AddAzureBlobStorage<IMyClientFactory, MyClientFactory>(builder.Configuration);
builder.Services.AddHealthChecks().AddAzureBlobStorage<IMyClientFactory>()
```

To use it just inject it like that:

```csharp
public MyClass(IAzureBlobStorageService<IMyClientFactory> storageService)
{
}
```


## Contribute

#### How to publish package
- create git tag
- The nuget package will be published automatically by a github action
