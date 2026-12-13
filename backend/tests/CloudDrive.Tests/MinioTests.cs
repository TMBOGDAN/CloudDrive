using System.Security.Cryptography;
using Amazon.S3;
using Amazon.S3.Model;
using CloudDrive.Infrastructure.ObjectStorage;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.Extensions.Options;
using Xunit;

namespace CloudDrive.Tests;

public sealed class MinioFixture : IAsyncLifetime
{
    private readonly string password = Guid.NewGuid().ToString("N");
    private IContainer? container;
    public StorageOptions Options => new()
    {
        Endpoint = $"http://{container!.Hostname}:{container.GetMappedPublicPort(9000)}",
        PublicEndpoint = $"http://{container.Hostname}:{container.GetMappedPublicPort(9000)}",
        AccessKey = "test-administrator", SecretKey = password, Bucket = "clouddrive-test"
    };
    public async ValueTask InitializeAsync()
    {
        container = new ContainerBuilder(Environment.GetEnvironmentVariable("CLOUDDRIVE_MINIO_IMAGE") ?? "clouddrive-minio:test")
            .WithEnvironment("MINIO_ROOT_USER", "test-administrator").WithEnvironment("MINIO_ROOT_PASSWORD", password)
            .WithPortBinding(9000, true).WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort(9000).ForPath("/minio/health/ready"))).Build();
        await container.StartAsync();
        using var s3 = new AmazonS3Client(Options.AccessKey, Options.SecretKey, new AmazonS3Config { ServiceURL = Options.Endpoint, ForcePathStyle = true, AuthenticationRegion = "us-east-1" });
        await s3.PutBucketAsync(new PutBucketRequest { BucketName = Options.Bucket });
    }
    public async ValueTask DisposeAsync() { if (container != null) await container.DisposeAsync(); }
}

[Trait("Category", "ObjectStorage")]
public sealed class MinioTests(MinioFixture fixture) : IClassFixture<MinioFixture>
{
    [Fact]
    public async Task MultipartResumeAndRangeDownloadPreserveBytes()
    {
        var ct = TestContext.Current.CancellationToken;
        using var store = new S3ObjectStore(Options.Create(fixture.Options));
        var key = "objects/test/" + Guid.NewGuid(); var upload = await store.InitiateAsync(key, ct);
        Assert.Empty(await store.PartsAsync(key, upload, ct));
        var first = RandomNumberGenerator.GetBytes(5 * 1024 * 1024); var last = "last bytes"u8.ToArray();
        await store.PutPartAsync(key, upload, 1, new MemoryStream(first), first.Length, ct);
        var resumed = await store.PartsAsync(key, upload, ct); Assert.Single(resumed); Assert.Equal(first.Length, resumed[0].SizeBytes);
        // A new adapter instance simulates a client restart rather than trusting in-memory receipts.
        using var restarted = new S3ObjectStore(Options.Create(fixture.Options));
        await restarted.PutPartAsync(key, upload, 2, new MemoryStream(last), last.Length, ct);
        await restarted.CompleteAsync(key, upload, await restarted.PartsAsync(key, upload, ct), ct);
        Assert.Equal(first.Length + last.Length, await restarted.LengthAsync(key, ct));
        await using var range = await restarted.ReadAsync(key, first.Length, first.Length + last.Length - 1, ct);
        using var result = new MemoryStream(); await range.CopyToAsync(result, ct); Assert.Equal(last, result.ToArray());
        await restarted.DeleteAsync(key, ct); Assert.Null(await restarted.LengthAsync(key, ct));
    }
    [Fact]
    public async Task PresignedPartWorksFromAnHttpClientWithoutCredentials()
    {
        var ct = TestContext.Current.CancellationToken; using var store = new S3ObjectStore(Options.Create(fixture.Options));
        var key = "objects/test/" + Guid.NewGuid(); var upload = await store.InitiateAsync(key, ct);
        var url = await store.SignPartAsync(key, upload, 1, ct);
        using var client = new HttpClient(); using var content = new ByteArrayContent("signed bytes"u8.ToArray());
        var result = await client.PutAsync(url, content, ct); result.EnsureSuccessStatusCode();
        Assert.Single(await store.PartsAsync(key, upload, ct)); await store.AbortAsync(key, upload, ct);
    }
    [Fact]
    public async Task ZeroLengthObjectAndDeleteMissingAreSupported()
    {
        var ct = TestContext.Current.CancellationToken; using var store = new S3ObjectStore(Options.Create(fixture.Options));
        var key = "objects/test/" + Guid.NewGuid(); await store.PutEmptyAsync(key, ct); Assert.Equal(0, await store.LengthAsync(key, ct));
        await store.DeleteAsync(key, ct); await store.DeleteAsync(key, ct);
    }
}
