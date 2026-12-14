namespace Samhammer.AzureBlobStorage.Contracts
{
    /// <summary>
    /// Options for GetBlobContentsAsync. Every property defaults to the behaviour of the overload without options.
    /// Passing null is the same as passing a new instance.
    /// </summary>
    public class BlobContentOptions
    {
        /// <summary>
        /// Gets or sets how the content is provided. Default: <see cref="BlobContentMode.Buffered"/> (behaviour of the overload without options).
        /// </summary>
        public BlobContentMode Mode { get; set; } = BlobContentMode.Buffered;
    }
}
