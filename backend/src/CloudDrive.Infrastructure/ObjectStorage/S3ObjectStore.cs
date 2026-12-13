using System.Net;
using Amazon.S3;
using Amazon.S3.Model;
using CloudDrive.Application;
using Microsoft.Extensions.Options;

namespace CloudDrive.Infrastructure.ObjectStorage;

public sealed class StorageOptions
{
    public string Endpoint { get; set; } = "http://localhost:9000";
    public string PublicEndpoint { get; set; } = "http://localhost:9000";
    public string AccessKey { get; set; } = "";
    public string SecretKey { get; set; } = "";
    public string Bucket { get; set; } = "clouddrive";
    public string ScannerHost { get; set; } = "";
    public int ScannerPort { get; set; } = 3310;
    public bool AllowUnscannedDevelopment { get; set; }
}

public sealed class S3ObjectStore : IObjectStore, IDisposable
{
    private readonly AmazonS3Client client;
    private readonly AmazonS3Client presigner;
    private readonly string bucket;
    private readonly Protocol publicProtocol;
    public S3ObjectStore(IOptions<StorageOptions> options)
    {
        var o = options.Value;
        bucket = o.Bucket;
        client = Create(o.Endpoint, o);
        presigner = Create(o.PublicEndpoint, o);
        publicProtocol = new Uri(o.PublicEndpoint).Scheme == Uri.UriSchemeHttps ? Protocol.HTTPS : Protocol.HTTP;
    }
    private static AmazonS3Client Create(string endpoint, StorageOptions o) => new(o.AccessKey, o.SecretKey,
        new AmazonS3Config { ServiceURL = endpoint, ForcePathStyle = true, AuthenticationRegion = "us-east-1", MaxErrorRetry = 0 });
    public async Task<string> InitiateAsync(string key, CancellationToken ct) =>
        (await client.InitiateMultipartUploadAsync(new() { BucketName = bucket, Key = key, ContentType = "application/octet-stream" }, ct)).UploadId;
    public Task<string> SignPartAsync(string key, string uploadId, int number, CancellationToken ct) =>
        presigner.GetPreSignedURLAsync(new GetPreSignedUrlRequest
        {
            BucketName = bucket, Key = key, UploadId = uploadId, PartNumber = number,
            Verb = HttpVerb.PUT, Protocol = publicProtocol, Expires = DateTime.UtcNow.AddMinutes(5)
        });
    public async Task<IReadOnlyList<PartReceipt>> PartsAsync(string key, string uploadId, CancellationToken ct)
    {
        var result = new List<PartReceipt>();
        int marker = 0;
        do
        {
            var response = await client.ListPartsAsync(new() { BucketName = bucket, Key = key, UploadId = uploadId, PartNumberMarker = marker.ToString(System.Globalization.CultureInfo.InvariantCulture) }, ct);
            result.AddRange((response.Parts ?? []).Select(p => new PartReceipt(p.PartNumber!.Value, p.Size!.Value, p.ETag)));
            if (response.IsTruncated != true) break;
            marker = response.NextPartNumberMarker!.Value;
        } while (true);
        return result.OrderBy(p => p.PartNumber).ToArray();
    }
    public async Task<PartReceipt> PutPartAsync(string key, string uploadId, int number, Stream body, long length, CancellationToken ct)
    {
        var response = await client.UploadPartAsync(new()
        {
            BucketName = bucket, Key = key, UploadId = uploadId, PartNumber = number,
            InputStream = body, PartSize = length, IsLastPart = false
        }, ct);
        return new(number, length, response.ETag);
    }
    public async Task CompleteAsync(string key, string uploadId, IReadOnlyList<PartReceipt> parts, CancellationToken ct) =>
        await client.CompleteMultipartUploadAsync(new() { BucketName = bucket, Key = key, UploadId = uploadId,
            PartETags = parts.Select(p => new PartETag(p.PartNumber, p.ETag)).ToList() }, ct);
    public async Task PutEmptyAsync(string key, CancellationToken ct) =>
        await client.PutObjectAsync(new() { BucketName = bucket, Key = key, InputStream = Stream.Null }, ct);
    public async Task<long?> LengthAsync(string key, CancellationToken ct)
    {
        try { return (await client.GetObjectMetadataAsync(new() { BucketName = bucket, Key = key }, ct)).ContentLength; }
        catch (AmazonS3Exception e) when (e.StatusCode == HttpStatusCode.NotFound) { return null; }
    }
    public async Task<Stream> ReadAsync(string key, long? start, long? end, CancellationToken ct)
    {
        var request = new GetObjectRequest { BucketName = bucket, Key = key };
        if (start.HasValue) request.ByteRange = new ByteRange(start.Value, end!.Value);
        return new ResponseStream(await client.GetObjectAsync(request, ct));
    }
    public async Task AbortAsync(string key, string uploadId, CancellationToken ct)
    {
        try { await client.AbortMultipartUploadAsync(new() { BucketName = bucket, Key = key, UploadId = uploadId }, ct); }
        catch (AmazonS3Exception e) when (e.ErrorCode == "NoSuchUpload") { }
    }
    public async Task DeleteAsync(string key, CancellationToken ct) => await client.DeleteObjectAsync(bucket, key, ct);
    public void Dispose() { client.Dispose(); presigner.Dispose(); }

    private sealed class ResponseStream(GetObjectResponse response) : Stream
    {
        private readonly Stream inner = response.ResponseStream;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => inner.ReadAsync(buffer, cancellationToken);
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) response.Dispose(); base.Dispose(disposing); }
    }
}
