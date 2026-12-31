using AlphaId.EntityFramework;
using AlphaIdPlatform.Oidc;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using Duende.IdentityServer.Models;
using Duende.IdentityServer.Services;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Client = Duende.IdentityServer.EntityFramework.Entities.Client;

namespace AuthCenterWebApp.Tests.Endpoints;

/// <summary>
/// 结对主体标识（Pairwise Subject）的端到端测试：签发、UserInfo、盐语义、重置、反查与回话通知。
/// </summary>
[Collection<TestServerCollection>]
public class PairwiseSubjectTokenTests(AuthCenterWebAppFactory factory)
{
    private const string LiubeiId = "d2480421-8a15-4292-8e8f-06985a1f645b";
    private const string Secret = "pairwise-test-secret";
    private const string RedirectUri = "https://pairwise.test/signin-oidc";

    [Fact]
    public async Task TokenAndUserInfoUsePersistedPairwiseSubject()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        const string salt = "0123456789abcdef-pairwise-salt";
        var testClient = await CreateClientAsync(salt, ["openid", "profile"], ct);
        try
        {
            TokenResponse first = await RequestTokensAsync(testClient, "openid profile", ct);
            string expected = PairwiseSubjectIdGenerator.Compute(salt, testClient.ClientId, LiubeiId);

            using JsonDocument idToken = DecodeJwt(first.IdToken!);
            using JsonDocument accessToken = DecodeJwt(first.AccessToken!);
            string idSub = idToken.RootElement.GetProperty("sub").GetString()!;
            string accessSub = accessToken.RootElement.GetProperty("sub").GetString()!;

            Assert.Equal(expected, idSub);
            Assert.Equal(expected, accessSub);
            Assert.NotEqual(LiubeiId, idSub);
            Assert.Equal(43, idSub.Length);
            Assert.DoesNotContain(LiubeiId, Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(first.IdToken!.Split('.')[1])));
            Assert.DoesNotContain(LiubeiId, Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(first.AccessToken!.Split('.')[1])));
            Assert.Equal(testClient.ClientId, accessToken.RootElement.GetProperty("client_id").GetString());

            // UserInfo 的 sub 必须与 ID Token 一致，且仍能拿到用户声明。
            using HttpClient userInfoHttp = factory.CreateClient();
            using HttpResponseMessage userInfoResponse = await SendUserInfoAsync(userInfoHttp, first.AccessToken!, ct);
            Assert.Equal(HttpStatusCode.OK, userInfoResponse.StatusCode);
            using JsonDocument userInfo = JsonDocument.Parse(await userInfoResponse.Content.ReadAsStringAsync(ct));
            Assert.Equal(expected, userInfo.RootElement.GetProperty("sub").GetString());
            Assert.True(userInfo.RootElement.TryGetProperty("name", out _), await userInfoResponse.Content.ReadAsStringAsync(ct));

            // 持久化行存在且活跃。
            using (var scope = factory.Services.CreateScope())
            {
                AlphaIdDbContext db = scope.ServiceProvider.GetRequiredService<AlphaIdDbContext>();
                PairwiseSubject mapping = await db.PairwiseSubjects
                    .SingleAsync(p => p.ClientId == testClient.ClientId && p.SubjectId == LiubeiId, ct);
                Assert.Equal(expected, mapping.PairwiseSubjectId);
                Assert.Equal(PairwiseSubjectIdGenerator.AlgorithmV1, mapping.Algorithm);
                Assert.Null(mapping.ResetAt);
            }

            // 重复签发稳定。
            TokenResponse second = await RequestTokensAsync(testClient, "openid", ct);
            using JsonDocument secondIdToken = DecodeJwt(second.IdToken!);
            Assert.Equal(expected, secondIdToken.RootElement.GetProperty("sub").GetString());

            // 换盐不影响既有结对值。
            const string newSalt = "fedcba9876543210-pairwise-salt";
            await UpdateSaltAsync(testClient.ClientId, newSalt, ct);
            TokenResponse afterSaltChange = await RequestTokensAsync(testClient, "openid", ct);
            using JsonDocument afterSaltIdToken = DecodeJwt(afterSaltChange.IdToken!);
            Assert.Equal(expected, afterSaltIdToken.RootElement.GetProperty("sub").GetString());

            // 清空盐切回 public：直接用本地主体标识，持久化行仍在。
            await UpdateSaltAsync(testClient.ClientId, null, ct);
            TokenResponse publicToken = await RequestTokensAsync(testClient, "openid", ct);
            using JsonDocument publicIdToken = DecodeJwt(publicToken.IdToken!);
            Assert.Equal(LiubeiId, publicIdToken.RootElement.GetProperty("sub").GetString());
            using (var scope = factory.Services.CreateScope())
            {
                AlphaIdDbContext db = scope.ServiceProvider.GetRequiredService<AlphaIdDbContext>();
                PairwiseSubject mapping = await db.PairwiseSubjects
                    .SingleAsync(p => p.ClientId == testClient.ClientId && p.SubjectId == LiubeiId, ct);
                Assert.Null(mapping.ResetAt);
            }

            // 重新加盐：未重置的既有结对值继续生效（不按新盐重算）。
            await UpdateSaltAsync(testClient.ClientId, newSalt, ct);
            TokenResponse reEnabled = await RequestTokensAsync(testClient, "openid", ct);
            using JsonDocument reEnabledIdToken = DecodeJwt(reEnabled.IdToken!);
            Assert.Equal(expected, reEnabledIdToken.RootElement.GetProperty("sub").GetString());

            // 重置：软失效旧行，按当前盐重新生成新行。
            using (var scope = factory.Services.CreateScope())
            {
                IPairwiseSubjectService pairwise = scope.ServiceProvider.GetRequiredService<IPairwiseSubjectService>();
                Assert.Equal(1, await pairwise.ResetClientAsync(testClient.ClientId, ct));
            }
            TokenResponse afterReset = await RequestTokensAsync(testClient, "openid", ct);
            using JsonDocument afterResetIdToken = DecodeJwt(afterReset.IdToken!);
            string newExpected = PairwiseSubjectIdGenerator.Compute(newSalt, testClient.ClientId, LiubeiId);
            string newSub = afterResetIdToken.RootElement.GetProperty("sub").GetString()!;
            Assert.Equal(newExpected, newSub);
            Assert.NotEqual(expected, newSub);

            using (var scope = factory.Services.CreateScope())
            {
                AlphaIdDbContext db = scope.ServiceProvider.GetRequiredService<AlphaIdDbContext>();
                List<PairwiseSubject> rows = await db.PairwiseSubjects
                    .Where(p => p.ClientId == testClient.ClientId && p.SubjectId == LiubeiId)
                    .OrderBy(p => p.Id)
                    .ToListAsync(ct);
                Assert.Equal(2, rows.Count);
                Assert.NotNull(rows[0].ResetAt);
                Assert.Equal(expected, rows[0].PairwiseSubjectId);
                Assert.Null(rows[1].ResetAt);
                Assert.Equal(newExpected, rows[1].PairwiseSubjectId);

                IPairwiseSubjectService pairwise = scope.ServiceProvider.GetRequiredService<IPairwiseSubjectService>();
                Assert.Null(await pairwise.ResolveLocalSubjectIdAsync(testClient.ClientId, expected, ct));
                Assert.Equal(LiubeiId, await pairwise.ResolveLocalSubjectIdAsync(testClient.ClientId, newSub, ct));
            }
        }
        finally
        {
            await DeleteClientAsync(testClient.ClientId, ct);
        }
    }

    [Fact]
    public async Task PublicClientKeepsLocalSubjectAndCreatesNoMapping()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var testClient = await CreateClientAsync(null, ["openid", "profile"], ct);
        try
        {
            TokenResponse response = await RequestTokensAsync(testClient, "openid", ct);
            using JsonDocument idToken = DecodeJwt(response.IdToken!);
            using JsonDocument accessToken = DecodeJwt(response.AccessToken!);
            Assert.Equal(LiubeiId, idToken.RootElement.GetProperty("sub").GetString());
            Assert.Equal(LiubeiId, accessToken.RootElement.GetProperty("sub").GetString());

            using var scope = factory.Services.CreateScope();
            AlphaIdDbContext db = scope.ServiceProvider.GetRequiredService<AlphaIdDbContext>();
            Assert.False(await db.PairwiseSubjects.AnyAsync(p => p.ClientId == testClient.ClientId, ct));
        }
        finally
        {
            await DeleteClientAsync(testClient.ClientId, ct);
        }
    }

    [Fact]
    public async Task MembershipResolvesPairwiseSubjectUntilReset()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        const string salt = "membership-pairwise-salt-123";
        var testClient = await CreateClientAsync(salt, ["openid", "membership"], ct);
        try
        {
            using (var scope = factory.Services.CreateScope())
            {
                IPairwiseSubjectService pairwise = scope.ServiceProvider.GetRequiredService<IPairwiseSubjectService>();
                await pairwise.GetSubjectIdAsync(testClient.ClientId, salt, LiubeiId, ct);
            }

            string pairwiseSub = PairwiseSubjectIdGenerator.Compute(salt, testClient.ClientId, LiubeiId);

            HttpClient pairwiseHttp = factory.CreateBearerTokenClient();
            pairwiseHttp.DefaultRequestHeaders.Add("X-Test-Subject", pairwiseSub);
            pairwiseHttp.DefaultRequestHeaders.Add("X-Test-Client-Id", testClient.ClientId);
            using HttpResponseMessage beforeReset = await pairwiseHttp.GetAsync("/api/membership", ct);
            Assert.Equal(HttpStatusCode.OK, beforeReset.StatusCode);
            List<MembershipModel>? memberships = await beforeReset.Content.ReadFromJsonAsync<List<MembershipModel>>(ct);
            Assert.NotEmpty(memberships!);

            using (var scope = factory.Services.CreateScope())
            {
                IPairwiseSubjectService pairwise = scope.ServiceProvider.GetRequiredService<IPairwiseSubjectService>();
                await pairwise.ResetClientAsync(testClient.ClientId, ct);
            }

            using HttpResponseMessage afterReset = await pairwiseHttp.GetAsync("/api/membership", ct);
            Assert.Equal(HttpStatusCode.OK, afterReset.StatusCode);
            List<MembershipModel>? afterMemberships = await afterReset.Content.ReadFromJsonAsync<List<MembershipModel>>(ct);
            Assert.Empty(afterMemberships!);
        }
        finally
        {
            await DeleteClientAsync(testClient.ClientId, ct);
        }
    }

    [Fact]
    public async Task BackChannelLogoutRequestUsesPairwiseSubject()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        const string salt = "logout-pairwise-salt-1234";
        var testClient = await CreateClientAsync(salt, ["openid"], ct);
        try
        {
            using var scope = factory.Services.CreateScope();
            using (IServiceScope updateScope = factory.Services.CreateScope())
            {
                ConfigurationDbContext configDb = updateScope.ServiceProvider.GetRequiredService<ConfigurationDbContext>();
                Client entity = await configDb.Clients.SingleAsync(c => c.ClientId == testClient.ClientId, ct);
                entity.BackChannelLogoutUri = "https://client.example.com/backchannel-logout";
                entity.BackChannelLogoutSessionRequired = false;
                await configDb.SaveChangesAsync(ct);
            }

            IPairwiseSubjectService pairwise = scope.ServiceProvider.GetRequiredService<IPairwiseSubjectService>();
            string expected = await pairwise.GetSubjectIdAsync(testClient.ClientId, salt, LiubeiId, ct);

            ILogoutNotificationService logoutService = scope.ServiceProvider.GetRequiredService<ILogoutNotificationService>();
            List<BackChannelLogoutRequest> requests = (await logoutService.GetBackChannelLogoutNotificationsAsync(
                new LogoutNotificationContext
                {
                    SubjectId = LiubeiId,
                    SessionId = "test-session",
                    ClientIds = [testClient.ClientId],
                })).ToList();

            BackChannelLogoutRequest request = Assert.Single(requests);
            Assert.Equal(testClient.ClientId, request.ClientId);
            Assert.Equal(expected, request.SubjectId);
        }
        finally
        {
            await DeleteClientAsync(testClient.ClientId, ct);
        }
    }

    private async Task<TestClient> CreateClientAsync(string? salt, string[] scopes, CancellationToken ct)
    {
        string clientId = "pairwise-" + Guid.NewGuid().ToString("N");
        using var scope = factory.Services.CreateScope();
        ConfigurationDbContext db = scope.ServiceProvider.GetRequiredService<ConfigurationDbContext>();
        db.Clients.Add(new Client
        {
            ClientId = clientId,
            ClientName = "Pairwise Test Client",
            Description = "Client for pairwise subject tests",
            Enabled = true,
            Created = DateTime.UtcNow,
            AccessTokenType = 0,
            AccessTokenLifetime = 300,
            IdentityTokenLifetime = 300,
            AbsoluteRefreshTokenLifetime = 300,
            RequireConsent = false,
            RequirePkce = true,
            PairWiseSubjectSalt = salt,
            AllowedGrantTypes = [new ClientGrantType { GrantType = GrantType.AuthorizationCode }],
            AllowedScopes = scopes.Select(s => new ClientScope { Scope = s }).ToList(),
            RedirectUris = [new ClientRedirectUri { RedirectUri = RedirectUri }],
            ClientSecrets =
            [
                new ClientSecret
                {
                    Value = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(Secret))),
                    Type = "SharedSecret",
                    Created = DateTime.UtcNow,
                },
            ],
        });
        await db.SaveChangesAsync(ct);
        return new TestClient(clientId, Secret);
    }

    private async Task UpdateSaltAsync(string clientId, string? salt, CancellationToken ct)
    {
        using var scope = factory.Services.CreateScope();
        ConfigurationDbContext db = scope.ServiceProvider.GetRequiredService<ConfigurationDbContext>();
        Client client = await db.Clients.SingleAsync(c => c.ClientId == clientId, ct);
        client.PairWiseSubjectSalt = salt;
        await db.SaveChangesAsync(ct);
    }

    private async Task DeleteClientAsync(string clientId, CancellationToken ct)
    {
        using var scope = factory.Services.CreateScope();
        AlphaIdDbContext alphaDb = scope.ServiceProvider.GetRequiredService<AlphaIdDbContext>();
        await alphaDb.PairwiseSubjects.Where(p => p.ClientId == clientId).ExecuteDeleteAsync(ct);

        ConfigurationDbContext configDb = scope.ServiceProvider.GetRequiredService<ConfigurationDbContext>();
        Client? client = await configDb.Clients.SingleOrDefaultAsync(c => c.ClientId == clientId, ct);
        if (client != null)
        {
            configDb.Clients.Remove(client);
            await configDb.SaveChangesAsync(ct);
        }
    }

    private async Task<TokenResponse> RequestTokensAsync(TestClient client, string scope, CancellationToken ct)
    {
        string codeVerifier = GenerateCodeVerifier();
        string codeChallenge = Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(codeVerifier)));
        string authorizeUrl = QueryHelpers.AddQueryString("/connect/authorize", new Dictionary<string, string?>
        {
            ["client_id"] = client.ClientId,
            ["response_type"] = "code",
            ["scope"] = scope,
            ["redirect_uri"] = RedirectUri,
            ["code_challenge"] = codeChallenge,
            ["code_challenge_method"] = "S256",
            ["nonce"] = Guid.NewGuid().ToString("N"),
            ["state"] = Guid.NewGuid().ToString("N"),
        });

        HttpClient authorizeHttp = factory.CreateAuthenticatedClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
        });
        using HttpResponseMessage authorizeResponse = await authorizeHttp.GetAsync(authorizeUrl, ct);
        Assert.True(authorizeResponse.StatusCode == HttpStatusCode.Found,
            $"authorize failed: {(int)authorizeResponse.StatusCode} {await authorizeResponse.Content.ReadAsStringAsync(ct)}");
        Uri location = authorizeResponse.Headers.Location!;
        var query = QueryHelpers.ParseQuery(location.Query);
        Assert.True(query.TryGetValue("code", out var code), $"no code in redirect: {location}");
        Assert.False(query.ContainsKey("error"), location.ToString());

        using HttpClient tokenHttp = factory.CreateClient();
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code.ToString(),
            ["redirect_uri"] = RedirectUri,
            ["code_verifier"] = codeVerifier,
            ["client_id"] = client.ClientId,
            ["client_secret"] = client.Secret,
        };
        using HttpResponseMessage response = await tokenHttp.PostAsync("/connect/token", new FormUrlEncodedContent(form), ct);
        string body = await response.Content.ReadAsStringAsync(ct);
        Assert.True(response.IsSuccessStatusCode, $"token endpoint failed: {(int)response.StatusCode} {body}");
        TokenResponse? token = JsonSerializer.Deserialize<TokenResponse>(body, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.NotNull(token);
        Assert.False(string.IsNullOrEmpty(token!.AccessToken));
        return token;
    }

    private static string GenerateCodeVerifier()
    {
        byte[] bytes = RandomNumberGenerator.GetBytes(32);
        return Base64UrlEncode(bytes);
    }

    private static string Base64UrlEncode(byte[] input)
    {
        return Convert.ToBase64String(input).Replace('+', '-').Replace('/', '_').TrimEnd('=');
    }

    private static async Task<HttpResponseMessage> SendUserInfoAsync(HttpClient http, string accessToken, CancellationToken ct)
    {
        HttpRequestMessage request = new(HttpMethod.Get, "/connect/userinfo");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return await http.SendAsync(request, ct);
    }

    private static JsonDocument DecodeJwt(string jwt)
    {
        string[] parts = jwt.Split('.');
        Assert.Equal(3, parts.Length);
        return JsonDocument.Parse(WebEncoders.Base64UrlDecode(parts[1]));
    }

    private sealed record TestClient(string ClientId, string Secret);

    private sealed class TokenResponse
    {
        [System.Text.Json.Serialization.JsonPropertyName("access_token")]
        public string? AccessToken { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("id_token")]
        public string? IdToken { get; set; }
    }

    private sealed class MembershipModel
    {
        public string? Title { get; set; }

        public string? Department { get; set; }

        public string? OrganizationName { get; set; }

        public string? OrganizationId { get; set; }
    }
}
