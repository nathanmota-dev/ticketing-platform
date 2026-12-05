using System.Net;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Options;

namespace ticketing_platform.Services.Storage;

/// <summary>
/// <see cref="IFileStorage"/> on any S3-compatible bucket (Cloudflare R2: one bucket in production, another in
/// development). Keys are stored without a leading slash and are the same in the bucket and in the public URL.
/// The S3 client is created on the first call, so an instance that never uploads (a load test) never builds it, and
/// one without the <c>Storage</c> section starts normally.
/// </summary>
public sealed class S3FileStorage : IFileStorage, IDisposable
{
    private readonly FileStorageSettings _settings;
    private readonly bool _isConfigured;
    private readonly TimeProvider _timeProvider;
    private readonly Lazy<IAmazonS3> _client;

    public S3FileStorage(IOptions<FileStorageSettings> options, TimeProvider timeProvider)
    {
        _settings = options.Value;
        _isConfigured = _settings.IsValid();
        _timeProvider = timeProvider;
        _client = new Lazy<IAmazonS3>(() => CreateClient(_settings));
    }

    private IAmazonS3 Client => _isConfigured ? _client.Value : throw new FileStorageNotConfiguredException();

    public PresignedUpload CreateUploadUrl(string key, string contentType)
    {
        var client = Client;
        var expiresAt = _timeProvider.GetUtcNow().UtcDateTime.AddMinutes(_settings.UploadUrlMinutes);

        var url = client.GetPreSignedURL(new GetPreSignedUrlRequest
        {
            BucketName = _settings.Bucket,
            Key = key,
            Verb = HttpVerb.PUT,
            ContentType = contentType,
            Expires = expiresAt,
            // The SDK signs https URLs by default; keep plain http when the endpoint is one (a local S3 server).
            Protocol = new Uri(_settings.ServiceUrl).Scheme == Uri.UriSchemeHttp ? Protocol.HTTP : Protocol.HTTPS
        });

        return new PresignedUpload(url, expiresAt);
    }

    public async Task<StoredFileInfo?> GetInfoAsync(string key, CancellationToken cancellationToken = default)
    {
        var client = Client;

        try
        {
            var metadata = await client.GetObjectMetadataAsync(
                new GetObjectMetadataRequest { BucketName = _settings.Bucket, Key = key }, cancellationToken);

            return new StoredFileInfo(metadata.ContentLength, metadata.Headers.ContentType);
        }
        catch (AmazonS3Exception e) when (e.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
        catch (Exception e) when (IsUnavailable(e, cancellationToken))
        {
            throw new FileStorageException("The file storage couldn't be reached.", e);
        }
    }

    public async Task DeleteAsync(string key, CancellationToken cancellationToken = default)
    {
        var client = Client;

        try
        {
            await client.DeleteObjectAsync(
                new DeleteObjectRequest { BucketName = _settings.Bucket, Key = key }, cancellationToken);
        }
        catch (Exception e) when (IsUnavailable(e, cancellationToken))
        {
            throw new FileStorageException("The file storage couldn't be reached.", e);
        }
    }

    public void Dispose()
    {
        if (_client.IsValueCreated)
        {
            _client.Value.Dispose();
        }
    }

    private static AmazonS3Client CreateClient(FileStorageSettings settings) => new(
        new BasicAWSCredentials(settings.AccessKeyId, settings.SecretAccessKey),
        new AmazonS3Config
        {
            ServiceURL = settings.ServiceUrl,
            AuthenticationRegion = settings.Region,
            // R2 addresses the bucket in the path, not in a subdomain.
            ForcePathStyle = true,
            // The SDK adds CRC checksums to every request by default; R2 recommends sending them only when required.
            RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
            ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED
        });

    /// <summary>
    /// A server error, a network failure or a timeout. A 4xx (bad credentials, missing bucket) is a configuration bug and
    /// propagates as it is.
    /// </summary>
    private static bool IsUnavailable(Exception e, CancellationToken cancellationToken) => e switch
    {
        AmazonS3Exception s3 => (int)s3.StatusCode >= 500,
        HttpRequestException => true,
        TaskCanceledException => !cancellationToken.IsCancellationRequested,
        _ => false
    };
}
