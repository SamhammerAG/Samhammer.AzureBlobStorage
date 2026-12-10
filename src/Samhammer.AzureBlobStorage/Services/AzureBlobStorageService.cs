using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Azure.Storage.Blobs.Specialized;
using Azure.Storage.Sas;
using Microsoft.Extensions.Options;
using Samhammer.AzureBlobStorage.Client;
using Samhammer.AzureBlobStorage.Contracts;
using Samhammer.AzureBlobStorage.Mappers;
using Samhammer.AzureBlobStorage.Options;

namespace Samhammer.AzureBlobStorage.Services
{
    public class AzureBlobStorageService<T> : IAzureBlobStorageService<T> where T : IAzureBlobStorageClientFactory
    {
        private readonly string _defaultContainerName;

        private readonly BlobServiceClient _client;

        private readonly IOptions<AzureBlobStorageOptions> _blobStorageOptions;

        private readonly IStreamManagerService _streamManagerService;

        public AzureBlobStorageService(T blobStorageClientFactory, IStreamManagerService streamManagerService, IOptions<AzureBlobStorageOptions> blobStorageOptions)
        {
            _defaultContainerName = blobStorageClientFactory.GetDefaultContainerName();
            _client = blobStorageClientFactory.GetClient();
            _blobStorageOptions = blobStorageOptions;
            _streamManagerService = streamManagerService;
        }

        public string GetStorageAccountName()
        {
            return _client.AccountName;
        }

        public async IAsyncEnumerable<StorageContainerContract> GetContainersAsync()
        {
            var containers = _client.GetBlobContainersAsync(BlobContainerTraits.Metadata);

            await foreach (var item in containers)
            {
                yield return new StorageContainerContract() { Name = item.Name };
            }
        }

        public async Task CreateContainerIfNotExistsAsync(string containerName = null)
        {
            var containerClient = await GetContainerClient(containerName, true);

            await containerClient.CreateIfNotExistsAsync();
        }

        public async Task DeleteContainerAsync(string containerName = null)
        {
            var containerClient = await GetContainerClient(containerName);

            await containerClient.DeleteAsync();
        }

        public async IAsyncEnumerable<BlobInfoContract> ListBlobsInContainerAsync(string containerName = null, string folderName = null)
        {
            var containerClient = await GetContainerClient(containerName);
            var folderNamePrefix = GetFolderNamePrefix(folderName);
            var getBlobOptions = new GetBlobsOptions
            {
                Prefix = folderNamePrefix
            };

            var blobs = containerClient.GetBlobsAsync(getBlobOptions);

            await foreach (var blob in blobs)
            {
                var model = ContractMapper.ToBlobInfoContract(blob);
                yield return model;
            }
        }

        private string GetFolderNamePrefix(string folderName)
        {
            return string.IsNullOrEmpty(folderName) ? folderName : $"{folderName.TrimEnd('/')}/";
        }

        public Task<BlobContract> GetBlobContentsAsync(string blobName, string containerName = null, bool ignoreNonExistentContainer = false)
        {
            return GetBlobContentsAsync(blobName, new BlobContentOptions(), containerName, ignoreNonExistentContainer);
        }

        public async Task<BlobContract> GetBlobContentsAsync(string blobName, BlobContentOptions options, string containerName = null, bool ignoreNonExistentContainer = false, CancellationToken cancellationToken = default)
        {
            options ??= new BlobContentOptions();

            var containerClient = await GetContainerClientInternal(containerName, ignoreNonExistentContainer, cancellationToken);
            var blobClient = await GetBlobClient(containerClient, blobName, ignoreNonExistentContainer, cancellationToken);

            var properties = (await blobClient.GetPropertiesAsync(cancellationToken: cancellationToken)).Value;
            var stream = options.Mode switch
            {
                BlobContentMode.Buffered => await DownloadBufferedAsync(blobClient, cancellationToken),
                BlobContentMode.Streaming => await DownloadStreamingAsync(blobClient, cancellationToken),
                _ => throw new ArgumentOutOfRangeException(nameof(options), options.Mode, $"Unsupported {nameof(BlobContentMode)}"),
            };

            return ContractMapper.ToBlobContract(blobClient.Name, properties, stream);
        }

        private async Task<Stream> DownloadBufferedAsync(BlobClient blobClient, CancellationToken cancellationToken)
        {
            var stream = _streamManagerService.GetStream();

            try
            {
                await blobClient.DownloadToAsync(stream, cancellationToken);
                stream.Position = 0;
                return stream;
            }
            catch
            {
                stream.Dispose();
                throw;
            }
        }

        private async Task<Stream> DownloadStreamingAsync(BlobClient blobClient, CancellationToken cancellationToken)
        {
            var result = await blobClient.DownloadStreamingAsync(new BlobDownloadOptions(), cancellationToken);
            return result.Value.Content;
        }

        public Task<string> GetBlobUrlAsync(string blobName, string containerName = null, bool ignoreNonExistentContainer = false)
        {
            return GetBlobUrlAsync(blobName, new BlobUrlOptions(), containerName, ignoreNonExistentContainer);
        }

        public async Task<string> GetBlobUrlAsync(string blobName, BlobUrlOptions options, string containerName = null, bool ignoreNonExistentContainer = false, CancellationToken cancellationToken = default)
        {
            options ??= new BlobUrlOptions();

            if (options.ExpiresIn <= TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(options), options.ExpiresIn, $"{nameof(BlobUrlOptions.ExpiresIn)} must be greater than zero");
            }

            var containerClient = await GetContainerClientInternal(containerName, ignoreNonExistentContainer, cancellationToken);
            var blobClient = await GetBlobClient(containerClient, blobName, ignoreNonExistentContainer, cancellationToken);

            var uri = CreateServiceSasBlob(blobClient, options);

            return uri.AbsoluteUri;
        }

        public async Task UploadBlobAsync(string blobName, string contentType, Stream content, string containerName = null, string folderName = null, IDictionary<string, string> tags = null)
        {
            var containerClient = await GetContainerClient(containerName);
            var blobClient = await GetBlobClient(containerClient, GetBlobPath(folderName, blobName), true);

            var options = new BlobUploadOptions()
            {
                HttpHeaders = new BlobHttpHeaders() { ContentType = contentType },
                Tags = tags,
            };
            await blobClient.UploadAsync(content, options);
        }

        private Uri CreateServiceSasBlob(BlobClient blobClient, BlobUrlOptions options)
        {
            if (!blobClient.CanGenerateSasUri)
            {
                return null;
            }

            BlobSasBuilder sasBuilder = new BlobSasBuilder()
            {
                BlobContainerName = blobClient.GetParentBlobContainerClient().Name,
                BlobName = blobClient.Name,
                Resource = "b",
            };

            var expiresIn = options.ExpiresIn ?? _blobStorageOptions.Value.FileUrlExpires ?? TimeSpan.FromDays(1);
            sasBuilder.ExpiresOn = DateTimeOffset.UtcNow.Add(expiresIn);

            if (!string.IsNullOrWhiteSpace(options.DownloadFileName))
            {
                sasBuilder.ContentDisposition = ContentDispositionHelper.CreateAttachment(options.DownloadFileName);
            }

            sasBuilder.SetPermissions(BlobSasPermissions.Read);

            Uri sasUri = blobClient.GenerateSasUri(sasBuilder);

            return sasUri;
        }

        private string GetBlobPath(string folderName, string blobName)
        {
            var folder = string.IsNullOrWhiteSpace(folderName) ? string.Empty : $"{folderName}/";
            return $"{folder}{blobName}";
        }

        public async Task DeleteBlobAsync(string blobName, string containerName = null)
        {
            var containerClient = await GetContainerClient(containerName);
            var blobClient = await GetBlobClient(containerClient, blobName);

            await blobClient.DeleteAsync(DeleteSnapshotsOption.IncludeSnapshots);
        }

        public async Task DeleteFolderAsync(string folderName, string containerName = null)
        {
            var containerClient = await GetContainerClient(containerName);
            var folderNamePrefix = GetFolderNamePrefix(folderName);
            var getBlobOptions = new GetBlobsOptions
            {
                Prefix = folderNamePrefix
            };

            var blobs = containerClient.GetBlobsAsync(getBlobOptions);

            await foreach (var blob in blobs)
            {
                await DeleteBlobAsync(blob.Name, containerName);
            }
        }

        public Task<BlobContainerClient> GetContainerClient(string containerName = null, bool ignoreNonExistentContainer = false)
        {
            return GetContainerClientInternal(containerName, ignoreNonExistentContainer, CancellationToken.None);
        }

        private async Task<BlobContainerClient> GetContainerClientInternal(string containerName, bool ignoreNonExistentContainer, CancellationToken cancellationToken)
        {
            containerName ??= _defaultContainerName;

            var containerClient = _client.GetBlobContainerClient(containerName);

            if (!ignoreNonExistentContainer && !await containerClient.ExistsAsync(cancellationToken))
            {
                throw new ApplicationException($"The container '{containerName}' does not exist");
            }

            return containerClient;
        }

        public async Task<bool> BlobExistsAsync(string blobName, string containerName = null)
        {
            var containerClient = await GetContainerClient(containerName);
            var blobClient = containerClient.GetBlobClient(blobName);
            return await blobClient.ExistsAsync();
        }

        private async Task<BlobClient> GetBlobClient(BlobContainerClient containerClient, string blobName, bool ignoreNonExistentBlob = false, CancellationToken cancellationToken = default)
        {
            var blobClient = containerClient.GetBlobClient(blobName);

            if (!ignoreNonExistentBlob && !await blobClient.ExistsAsync(cancellationToken))
            {
                throw new ApplicationException($"Unable to get blobClient for '{blobName}' in container '{containerClient.Name}' as no blob with this name exists in this container");
            }

            return blobClient;
        }
    }

    public interface IAzureBlobStorageService
    {
        public string GetStorageAccountName();

        public IAsyncEnumerable<StorageContainerContract> GetContainersAsync();

        public Task CreateContainerIfNotExistsAsync(string containerName = null);

        public Task DeleteContainerAsync(string containerName = null);

        public IAsyncEnumerable<BlobInfoContract> ListBlobsInContainerAsync(string containerName = null, string folderName = null);

        public Task<BlobContract> GetBlobContentsAsync(string blobName, string containerName = null, bool ignoreNonExistentContainer = false);

        /// <summary>
        /// Gets the blob content and its properties. If no container name is specified the default container is used.
        /// </summary>
        /// <param name="blobName">Name (path) of the blob.</param>
        /// <param name="options">Additional options. null or default values behave like the overload without options.</param>
        /// <param name="containerName">Container name or null for the default container.</param>
        /// <param name="ignoreNonExistentContainer">Skips the existence checks of container and blob.</param>
        /// <param name="cancellationToken">Cancels the Azure requests.</param>
        /// <returns>The blob properties and content. With <see cref="BlobContentMode.Streaming"/> the caller must dispose <see cref="BlobContract.Content"/>.</returns>
        public Task<BlobContract> GetBlobContentsAsync(string blobName, BlobContentOptions options, string containerName = null, bool ignoreNonExistentContainer = false, CancellationToken cancellationToken = default);

        public Task<string> GetBlobUrlAsync(string blobName, string containerName = null, bool ignoreNonExistentContainer = false);

        /// <summary>
        /// Creates a read-only SAS url for the blob. If no container name is specified the default container is used.
        /// </summary>
        /// <param name="blobName">Name (path) of the blob.</param>
        /// <param name="options">Additional options (download file name, expiry). null or default values behave like the overload without options.</param>
        /// <param name="containerName">Container name or null for the default container.</param>
        /// <param name="ignoreNonExistentContainer">Skips the existence checks of container and blob.</param>
        /// <param name="cancellationToken">Cancels the Azure requests (existence checks). The SAS itself is created locally.</param>
        /// <returns>The SAS url.</returns>
        public Task<string> GetBlobUrlAsync(string blobName, BlobUrlOptions options, string containerName = null, bool ignoreNonExistentContainer = false, CancellationToken cancellationToken = default);

        public Task UploadBlobAsync(string blobName, string contentType, Stream content, string containerName = null, string folderName = null, IDictionary<string, string> tags = null);

        public Task DeleteBlobAsync(string blobName, string containerName = null);

        public Task DeleteFolderAsync(string folderName, string containerName = null);

        public Task<bool> BlobExistsAsync(string blobName, string containerName = null);
    }

    public interface IAzureBlobStorageService<T> : IAzureBlobStorageService where T : IAzureBlobStorageClientFactory
    {
    }
}
