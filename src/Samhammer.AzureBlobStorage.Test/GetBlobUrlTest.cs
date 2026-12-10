using System;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web;
using Azure.Storage;
using Azure.Storage.Blobs;
using FluentAssertions;
using NSubstitute;
using Samhammer.AzureBlobStorage.Client;
using Samhammer.AzureBlobStorage.Contracts;
using Samhammer.AzureBlobStorage.Options;
using Samhammer.AzureBlobStorage.Services;
using Xunit;

namespace Samhammer.AzureBlobStorage.Test
{
    public class GetBlobUrlTest
    {
        private const string AccountName = "testaccount";
        private const string ContainerName = "container";
        private const string BlobName = "folder/export.xlsx";

        [Fact]
        public async Task OldOverload_HasNoContentDispositionAndDefaultExpiry()
        {
            var service = CreateService();

            var url = await service.GetBlobUrlAsync(BlobName, ContainerName, true);

            var query = ParseQuery(url);
            query["rscd"].Should().BeNull();
            query["sp"].Should().Be("r");
            query["sr"].Should().Be("b");
            GetExpiry(query).Should().BeCloseTo(DateTimeOffset.UtcNow.AddDays(1), TimeSpan.FromMinutes(1));
        }

        [Fact]
        public async Task NullOrDefaultOptions_SameAsOldOverload()
        {
            var service = CreateService(TimeSpan.FromHours(12));

            var oldUrl = await service.GetBlobUrlAsync(BlobName, ContainerName, true);
            var nullOptionsUrl = await service.GetBlobUrlAsync(BlobName, (BlobUrlOptions)null, ContainerName, true);
            var defaultOptionsUrl = await service.GetBlobUrlAsync(BlobName, new BlobUrlOptions(), ContainerName, true);
            var blankFileNameUrl = await service.GetBlobUrlAsync(BlobName, new BlobUrlOptions { DownloadFileName = " " }, ContainerName, true);

            foreach (var url in new[] { nullOptionsUrl, defaultOptionsUrl, blankFileNameUrl })
            {
                var query = ParseQuery(url);
                var oldQuery = ParseQuery(oldUrl);

                query.AllKeys.Should().BeEquivalentTo(oldQuery.AllKeys);
                query["rscd"].Should().BeNull();
                query["sp"].Should().Be(oldQuery["sp"]);
                GetExpiry(query).Should().BeCloseTo(GetExpiry(oldQuery), TimeSpan.FromMinutes(1));
            }

            GetExpiry(ParseQuery(oldUrl)).Should().BeCloseTo(DateTimeOffset.UtcNow.AddHours(12), TimeSpan.FromMinutes(1));
        }

        [Fact]
        public async Task ExpiresIn_OverridesConfiguredExpiry()
        {
            var service = CreateService(TimeSpan.FromHours(12));

            var url = await service.GetBlobUrlAsync(BlobName, new BlobUrlOptions { ExpiresIn = TimeSpan.FromMinutes(5) }, ContainerName, true);

            GetExpiry(ParseQuery(url)).Should().BeCloseTo(DateTimeOffset.UtcNow.AddMinutes(5), TimeSpan.FromMinutes(1));
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-1)]
        public async Task ExpiresIn_NotPositive_Throws(int minutes)
        {
            var service = CreateService();

            Func<Task> act = () => service.GetBlobUrlAsync(BlobName, new BlobUrlOptions { ExpiresIn = TimeSpan.FromMinutes(minutes) }, ContainerName, true);

            await act.Should().ThrowAsync<ArgumentOutOfRangeException>();
        }

        [Fact]
        public async Task DownloadFileName_AddsContentDisposition()
        {
            // the encoding itself is covered by ContentDispositionHelperTest
            var service = CreateService();

            var url = await service.GetBlobUrlAsync(BlobName, new BlobUrlOptions { DownloadFileName = "Übersicht.xlsx" }, ContainerName, true);

            ParseQuery(url)["rscd"].Should().Be("attachment; filename=\"_bersicht.xlsx\"; filename*=UTF-8''%C3%9Cbersicht.xlsx");
        }

        [Fact]
        public async Task CancelledToken_CancelsExistenceCheck()
        {
            var service = CreateService();
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            Func<Task> act = () => service.GetBlobUrlAsync(BlobName, new BlobUrlOptions(), ContainerName, cancellationToken: cts.Token);

            await act.Should().ThrowAsync<OperationCanceledException>();
        }

        private static AzureBlobStorageService<IAzureBlobStorageClientFactory> CreateService(TimeSpan? fileUrlExpires = null)
        {
            var key = Convert.ToBase64String(Encoding.UTF8.GetBytes("not-a-real-key-only-for-sas-signing"));
            var client = new BlobServiceClient(new Uri($"https://{AccountName}.blob.core.windows.net"), new StorageSharedKeyCredential(AccountName, key));

            var clientFactory = Substitute.For<IAzureBlobStorageClientFactory>();
            clientFactory.GetDefaultContainerName().Returns(ContainerName);
            clientFactory.GetClient().Returns(client);

            var streamManagerService = new StreamManagerService(Microsoft.Extensions.Options.Options.Create(new StreamManagerOptions()));
            var options = Microsoft.Extensions.Options.Options.Create(new AzureBlobStorageOptions { FileUrlExpires = fileUrlExpires });

            return new AzureBlobStorageService<IAzureBlobStorageClientFactory>(clientFactory, streamManagerService, options);
        }

        private static System.Collections.Specialized.NameValueCollection ParseQuery(string url)
        {
            return HttpUtility.ParseQueryString(new Uri(url).Query);
        }

        private static DateTimeOffset GetExpiry(System.Collections.Specialized.NameValueCollection query)
        {
            return DateTimeOffset.Parse(query["se"], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
        }
    }
}
