namespace Samhammer.AzureBlobStorage.Contracts
{
    /// <summary>
    /// Defines how <see cref="BlobContract.Content"/> is provided by GetBlobContentsAsync.
    /// </summary>
    public enum BlobContentMode
    {
        /// <summary>
        /// Default and behaviour of the overload without options: the whole blob is downloaded into a seekable,
        /// pooled memory stream before the method returns. Suitable for small files and for consumers that need to seek (e.g. parsing).
        /// </summary>
        Buffered = 0,

        /// <summary>
        /// The Azure network stream is returned directly without loading the blob into memory.
        /// The stream is not seekable and can only be read once. The caller must dispose it to release the connection.
        /// Interrupted reads from Azure are resumed automatically by the Azure SDK.
        /// </summary>
        Streaming = 1,
    }
}
