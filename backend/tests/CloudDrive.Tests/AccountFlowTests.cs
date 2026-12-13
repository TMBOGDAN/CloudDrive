using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using CloudDrive.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CloudDrive.Tests;

[Trait("Category", "Integration")]
public sealed class AccountFlowTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task VerifiedAccountCanSignInAndRefreshReplayRevokesItsFamily()
    {
        var ct = TestContext.Current.CancellationToken; await using var db = new AppDbContext(fixture.Options);
        using var rootFactory = new ApiFactory();
        using var factory = rootFactory.WithWebHostBuilder(b => b.UseSetting("ConnectionStrings:Database", db.Database.GetDbConnection().ConnectionString).UseSetting("App:AllowHttpDevelopment", "true"));
        using var client = factory.CreateClient();
        var email = $"{Guid.NewGuid():N}@example.test"; const string password = "A-long-Test-password-42!";
        var antiforgeryCookie = "";
        async Task<string> Csrf()
        {
            var result = await client.GetAsync("/api/v1/auth/csrf", ct);
            if (result.Headers.TryGetValues("Set-Cookie", out var cookies))
                antiforgeryCookie = cookies.Single(x => x.StartsWith("cd-antiforgery=", StringComparison.Ordinal)).Split(';')[0];
            return (await result.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("token").GetString()!;
        }
        using var register = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/register") { Content = JsonContent.Create(new { email, password, displayName = "Test Member" }) };
        register.Headers.Add("X-CSRF-TOKEN", await Csrf()); Assert.Equal(HttpStatusCode.Accepted, (await client.SendAsync(register, ct)).StatusCode);
        using (var scope = factory.Services.CreateScope())
        {
            var manager = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>(); var user = (await manager.FindByEmailAsync(email))!;
            Assert.True((await manager.ConfirmEmailAsync(user, await manager.GenerateEmailConfirmationTokenAsync(user))).Succeeded);
        }
        using var login = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login") { Content = JsonContent.Create(new { email, password }) };
        login.Headers.Add("X-CSRF-TOKEN", await Csrf()); var response = await client.SendAsync(login, ct); Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var access = (await response.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("accessToken").GetString();
        var originalCookie = response.Headers.GetValues("Set-Cookie").Single(x => x.StartsWith("cd-refresh=", StringComparison.Ordinal)).Split(';')[0];
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", access);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/drives/me", ct)).StatusCode);
        client.DefaultRequestHeaders.Authorization = null;
        var csrf = await Csrf();
        using var refresh = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/refresh"); refresh.Headers.Add("X-CSRF-TOKEN", csrf);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(refresh, ct)).StatusCode);
        using var replayClient = factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { HandleCookies = false });
        using var replay = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/refresh"); replay.Headers.Add("X-CSRF-TOKEN", csrf); replay.Headers.Add("Cookie", originalCookie + "; " + antiforgeryCookie);
        Assert.Equal(HttpStatusCode.Unauthorized, (await replayClient.SendAsync(replay, ct)).StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", access);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/users/me", ct)).StatusCode);
    }
}
