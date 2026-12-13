using System.Net;
using System.Net.Http.Json;
using CloudDrive.Api;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace CloudDrive.Tests;

public sealed class ApiFactory : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder) => builder.UseEnvironment("Development")
        .UseSetting("ConnectionStrings:Database", "Host=localhost;Port=1;Database=unused;Username=unused;Password=unused")
        .UseSetting("App:KeyDirectory", Path.Combine(Path.GetTempPath(), "clouddrive-test-keys"))
        .ConfigureServices(s => s.RemoveAll<IHostedService>());
}
public sealed class ApiSecurityTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    [Theory]
    [InlineData("/api/v1/drives/me")]
    [InlineData("/api/v1/entries")]
    [InlineData("/api/v1/trash")]
    [InlineData("/api/v1/notifications")]
    [InlineData("/api/v1/files/00000000-0000-0000-0000-000000000001/content")]
    public async Task PrivateRoutesRejectAnonymousRequestsBeforeDatabaseAccess(string path) =>
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateClient().GetAsync(path, TestContext.Current.CancellationToken)).StatusCode);
    [Fact]
    public async Task HeadCannotBypassAuthentication()
    {
        using var request = new HttpRequestMessage(HttpMethod.Head, "/api/v1/files/00000000-0000-0000-0000-000000000001/content");
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateClient().SendAsync(request, TestContext.Current.CancellationToken)).StatusCode);
    }
    [Fact]
    public async Task LoginRequiresAntiforgeryBeforePasswordLookup()
    {
        var response = await factory.CreateClient().PostAsJsonAsync("/api/v1/auth/login", new { email = "test@example.com", password = "anything" }, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("csrf_invalid", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }
    [Fact]
    public async Task LivenessDoesNotRequireBackingServices() => Assert.Equal(HttpStatusCode.OK, (await factory.CreateClient().GetAsync("/health/live", TestContext.Current.CancellationToken)).StatusCode);
}

