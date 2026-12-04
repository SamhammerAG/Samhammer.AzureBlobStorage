using System;

namespace Samhammer.AzureBlobStorage.Contracts
{
    /// <summary>
    /// Options for GetBlobUrlAsync. Every property defaults to the behaviour of the overload without options.
    /// Passing null is the same as passing a new instance.
    /// </summary>
    public class BlobUrlOptions
    {
        /// <summary>
        /// Gets or sets the file name the browser uses when saving the download.
        /// If set, the SAS url makes Azure respond with "Content-Disposition: attachment" and this file name (non-ASCII names are supported).
        /// Default null (or empty): no Content-Disposition is added, the url is the same as with the overload without options.
        /// </summary>
        public string DownloadFileName { get; set; }

        /// <summary>
        /// Gets or sets how long the url stays valid, starting now. Must be greater than zero.
        /// Default null: AzureBlobStorageOptions.FileUrlExpires is used, or one day if that is not configured (as with the overload without options).
        /// </summary>
        public TimeSpan? ExpiresIn { get; set; }
    }
}
