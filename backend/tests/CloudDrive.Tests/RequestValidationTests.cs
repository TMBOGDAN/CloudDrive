using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using CloudDrive.Api;
using CloudDrive.Api.Validation;
using CloudDrive.Application;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace CloudDrive.Tests;

public sealed class RequestValidationTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    [Theory]
    [InlineData("/api/v1/auth/email-confirmations", "{\"userId\":\"00000000-0000-0000-0000-000000000001\",\"token\":\"\"}", "invalid_confirmation")]
    [InlineData("/api/v1/auth/password/forgot", "{\"email\":\"invalid\"}", "invalid_email")]
    [InlineData("/api/v1/auth/password/reset", "{\"email\":\"test@example.com\",\"token\":\"\",\"password\":\"anything\"}", "invalid_reset")]
    [InlineData("/api/v1/share-links/resolve", "{\"token\":\" \"}", "invalid_share")]
    public async Task PublicRequestsAreValidatedBeforeDatabaseAccess(string path, string json, string code)
    {
        using var client = factory.CreateClient();
        using var response = await client.PostAsync(path, Json(json), TestContext.Current.CancellationToken);
        await AssertProblem(response, HttpStatusCode.BadRequest, code);
    }

    [Theory]
    [InlineData("register")]
    [InlineData("login")]
    public async Task AntiforgeryRunsBeforeInputValidation(string route)
    {
        using var client = factory.CreateClient();
        using var response = await client.PostAsJsonAsync($"/api/v1/auth/{route}",
            new { email = "invalid", password = "", displayName = "" }, TestContext.Current.CancellationToken);
        await AssertProblem(response, HttpStatusCode.BadRequest, "csrf_invalid");
    }

    [Theory]
    [InlineData("register", HttpStatusCode.BadRequest, "invalid_registration")]
    [InlineData("login", HttpStatusCode.Unauthorized, "invalid_credentials")]
    public async Task AuthRequestsWithValidCsrfAreValidatedBeforeDatabaseAccess(string route, HttpStatusCode status, string code)
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = factory.CreateClient();
        var csrf = await client.GetFromJsonAsync<JsonElement>("/api/v1/auth/csrf", ct);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/auth/{route}")
        {
            Content = JsonContent.Create(new { email = "invalid", password = "", displayName = "" })
        };
        request.Headers.Add("X-CSRF-TOKEN", csrf.GetProperty("token").GetString());
        using var response = await client.SendAsync(request, ct);
        await AssertProblem(response, status, code);
    }

    [Theory]
    [InlineData("POST", "/api/v1/folders", "{\"parentId\":\"00000000-0000-0000-0000-000000000001\",\"name\":\"../secret\"}", "invalid_name")]
    [InlineData("PATCH", "/api/v1/entries/00000000-0000-0000-0000-000000000001", "{\"name\":\" \"}", "invalid_name")]
    [InlineData("POST", "/api/v1/entries/00000000-0000-0000-0000-000000000001/move", "{\"destinationParentId\":\"00000000-0000-0000-0000-000000000000\"}", "invalid_destination")]
    [InlineData("POST", "/api/v1/files/00000000-0000-0000-0000-000000000001/copies", "{\"destinationParentId\":\"00000000-0000-0000-0000-000000000001\",\"name\":\"..\"}", "invalid_name")]
    [InlineData("POST", "/api/v1/trash/00000000-0000-0000-0000-000000000001/restore", "{\"name\":\"\"}", "invalid_name")]
    [InlineData("POST", "/api/v1/uploads", "{\"parentId\":\"00000000-0000-0000-0000-000000000001\",\"name\":\"file.txt\",\"sizeBytes\":0,\"sha256\":\"invalid\"}", "invalid_hash")]
    [InlineData("POST", "/api/v1/uploads/00000000-0000-0000-0000-000000000001/part-urls", "{\"partNumbers\":[1,1]}", "invalid_parts")]
    [InlineData("PUT", "/api/v1/entries/00000000-0000-0000-0000-000000000001/grants/00000000-0000-0000-0000-000000000002", "{\"editor\":false,\"expiresAt\":\"2000-01-01T00:00:00Z\"}", "invalid_expiry")]
    [InlineData("POST", "/api/v1/entries/00000000-0000-0000-0000-000000000001/share-links", "{\"private\":true}", "invalid_recipients")]
    [InlineData("PUT", "/api/v1/entries/00000000-0000-0000-0000-000000000001/metadata", "{\"\":\"value\"}", "invalid_metadata")]
    [InlineData("POST", "/api/v1/entries/00000000-0000-0000-0000-000000000001/recipient-resolution", "{\"email\":\"invalid\"}", "invalid_email")]
    [InlineData("PATCH", "/api/v1/users/me", "{\"displayName\":\"Member\",\"theme\":\"invalid\"}", "invalid_profile")]
    [InlineData("PUT", "/api/v1/admin/drives/00000000-0000-0000-0000-000000000001/quota", "{\"quotaBytes\":-1}", "invalid_quota")]
    public async Task AuthorizedWorkspaceRequestsAreValidatedBeforeDatabaseAccess(string method, string path, string json, string code)
    {
        // Only authentication is replaced; the real endpoints, filters and exception handler run.
        using var authenticatedFactory = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddAuthentication("ValidationTests").AddScheme<AuthenticationSchemeOptions, ValidationTestAuthenticationHandler>("ValidationTests", _ => { })));
        using var client = authenticatedFactory.CreateClient();
        using var request = new HttpRequestMessage(new HttpMethod(method), path) { Content = Json(json) };
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        await AssertProblem(response, HttpStatusCode.BadRequest, code);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("{\"email\":null,\"password\":\"anything\"}")]
    public async Task MalformedRequestBodiesReturnBadRequest(string json)
    {
        using var client = factory.CreateClient();
        using var response = await client.PostAsync("/api/v1/auth/login", Json(json), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public void OptionalRestoreFieldsAndEmptyUploadsRemainValid()
    {
        new RestoreRequestValidator().Validate(new RestoreRequest());
        new ShareRequestValidator().Validate(new ShareRequest(false));
        new UploadRequestValidator().Validate(new UploadRequest(Guid.NewGuid(), "empty.txt", 0));
        new QuotaRequestValidator().Validate(new QuotaRequest(0));
    }

    private static StringContent Json(string json) => new(json, Encoding.UTF8, "application/json");

    private static async Task AssertProblem(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Equal(code, body.GetProperty("code").GetString());
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("traceId").GetString()));
    }
}

internal sealed class ValidationTestAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var identity = new ClaimsIdentity([
            new Claim("sub", "00000000-0000-0000-0000-000000000001"),
            new Claim(ClaimTypes.Role, "Administrator")
        ], Scheme.Name);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
    }
}
