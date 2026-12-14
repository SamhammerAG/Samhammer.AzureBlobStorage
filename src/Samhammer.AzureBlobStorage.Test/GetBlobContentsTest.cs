using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using FluentAssertions;
using NSubstitute;
using Samhammer.AzureBlobStorage.Client;
using Samhammer.AzureBlobStorage.Contracts;
using Samhammer.AzureBlobStorage.Options;
using Samhammer.AzureBlobStorage.Services;
using Xunit;

namespace Samhammer.AzureBlobStorage.Test
{
    public class GetBlobContentsTest
    {
        private const string ContainerName = "container";
        private const string BlobName = "folder/file.txt";
        private static readonly byte[] Content = Encoding.UTF8.GetBytes("hello blob");
        private static readonly DateTimeOffset CreatedOn = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);

        private readonly IAzureBlobStorageClientFactory _clientFactory;
        private readonly BlobServiceClient _serviceClient;
        private readonly BlobContainerClient _containerClient;
        private readonly BlobClient _blobClient;
        private readonly AzureBlobStorageService<IAzureBlobStorageClientFactory> _service;

        public GetBlobContentsTest()
        {
            _clientFactory = Substitute.For<IAzureBlobStorageClientFactory>();
            _serviceClient = Substitute.For<BlobServiceClient>();
            _containerClient = Substitute.For<BlobContainerClient>();
            _blobClient = Substitute.For<BlobClient>();

            // the service constructor reads the client and default container from the factory
            _clientFactory.GetClient().Returns(_serviceClient);
            _clientFactory.GetDefaultContainerName().Returns(ContainerName);

            var streamManagerService = new StreamManagerService(Microsoft.Extensions.Options.Options.Create(new StreamManagerOptions()));
            var options = Microsoft.Extensions.Options.Options.Create(new AzureBlobStorageOptions());
            _service = new AzureBlobStorageService<IAzureBlobStorageClientFactory>(_clientFactory, streamManagerService, options);

            SetupMocks();
        }

        [Fact]
        public async Task OldOverload_IsBuffered()
        {
            var result = await _service.GetBlobContentsAsync(BlobName);

            AssertContract(result);
            AssertBuffered(result);
        }

        [Fact]
        public async Task NullOptions_IsBuffered()
        {
            var result = await _service.GetBlobContentsAsync(BlobName, (BlobContentOptions)null);

            AssertContract(result);
            AssertBuffered(result);
        }

        [Fact]
        public async Task DefaultOptions_IsBuffered()
        {
            var result = await _service.GetBlobContentsAsync(BlobName, new BlobContentOptions());

            AssertContract(result);
            AssertBuffered(result);
        }

        [Fact]
        public async Task BufferedMode_IsBuffered()
        {
            var result = await _service.GetBlobContentsAsync(BlobName, new BlobContentOptions { Mode = BlobContentMode.Buffered });

            AssertContract(result);
            AssertBuffered(result);
        }

        [Fact]
        public async Task StreamingMode_ReturnsAzureStream()
        {
            using var cts = new CancellationTokenSource();

            var result = await _service.GetBlobContentsAsync(BlobName, new BlobContentOptions { Mode = BlobContentMode.Streaming }, cancellationToken: cts.Token);

            AssertContract(result);
            await using (result.Content)
            {
                ReadAll(result.Content).Should().Equal(Content);
            }

            await _blobClient.Received(1).GetPropertiesAsync(Arg.Any<BlobRequestConditions>(), cts.Token);
            await _blobClient.Received(1).DownloadStreamingAsync(Arg.Any<BlobDownloadOptions>(), cts.Token);
            await _blobClient.DidNotReceive().DownloadToAsync(Arg.Any<Stream>(), Arg.Any<CancellationToken>());
        }

        [Fact]
        public async Task UnknownMode_Throws()
        {
            Func<Task> act = () => _service.GetBlobContentsAsync(BlobName, new BlobContentOptions { Mode = (BlobContentMode)42 });

            await act.Should().ThrowAsync<ArgumentOutOfRangeException>().WithParameterName("options");
            await _blobClient.DidNotReceive().DownloadToAsync(Arg.Any<Stream>(), Arg.Any<CancellationToken>());
            await _blobClient.DidNotReceive().DownloadStreamingAsync(Arg.Any<BlobDownloadOptions>(), Arg.Any<CancellationToken>());
        }

        private void AssertContract(BlobContract result)
        {
            result.Name.Should().Be(BlobName);
            result.ContentType.Should().Be("text/plain");
            result.ContentEncoding.Should().BeEmpty();
            result.Size.Should().Be(Content.Length);
            result.DateCreated.Should().Be(CreatedOn);
            result.AccessTier.Should().Be("Hot");
            result.BlobType.Should().Be("Block");
        }

        private void AssertBuffered(BlobContract result)
        {
            using (result.Content)
            {
                result.Content.Should().BeAssignableTo<MemoryStream>();
                result.Content.CanSeek.Should().BeTrue();
                result.Content.Position.Should().Be(0);
                ReadAll(result.Content).Should().Equal(Content);
            }

            _blobClient.Received(1).DownloadToAsync(Arg.Any<Stream>(), Arg.Any<CancellationToken>());
            _blobClient.DidNotReceive().DownloadStreamingAsync(Arg.Any<BlobDownloadOptions>(), Arg.Any<CancellationToken>());
        }

        private static byte[] ReadAll(Stream stream)
        {
            using var target = new MemoryStream();
            stream.CopyTo(target);
            return target.ToArray();
        }

        private void SetupMocks()
        {
            _serviceClient.GetBlobContainerClient(ContainerName).Returns(_containerClient);

            _containerClient.Name.Returns(ContainerName);
            _containerClient.ExistsAsync(Arg.Any<CancellationToken>()).Returns(Response.FromValue(true, Substitute.For<Response>()));
            _containerClient.GetBlobClient(BlobName).Returns(_blobClient);

            var properties = BlobsModelFactory.BlobProperties(
                createdOn: CreatedOn,
                blobType: BlobType.Block,
                contentLength: Content.Length,
                contentType: "text/plain",
                accessTier: "Hot");

            _blobClient.Name.Returns(BlobName);
            _blobClient.ExistsAsync(Arg.Any<CancellationToken>()).Returns(Response.FromValue(true, Substitute.For<Response>()));
            _blobClient.GetPropertiesAsync(Arg.Any<BlobRequestConditions>(), Arg.Any<CancellationToken>())
                .Returns(Response.FromValue(properties, Substitute.For<Response>()));
            _blobClient.DownloadToAsync(Arg.Any<Stream>(), Arg.Any<CancellationToken>())
                .Returns(ci =>
                {
                    ci.Arg<Stream>().Write(Content, 0, Content.Length);
                    return Substitute.For<Response>();
                });
            _blobClient.DownloadStreamingAsync(Arg.Any<BlobDownloadOptions>(), Arg.Any<CancellationToken>())
                .Returns(_ => Response.FromValue(BlobsModelFactory.BlobDownloadStreamingResult(new MemoryStream(Content)), Substitute.For<Response>()));
        }
    }
}
