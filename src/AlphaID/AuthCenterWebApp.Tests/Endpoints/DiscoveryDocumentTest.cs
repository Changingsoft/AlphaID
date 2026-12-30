namespace AuthCenterWebApp.Tests.Endpoints;

[Collection(nameof(TestServerCollection))]
public class DiscoveryDocumentTest(AuthCenterWebAppFactory factory)
{
    [Fact]
    public async Task DocumentOk()
    {
        HttpClient client = factory.CreateClient();
        HttpResponseMessage response = await client.GetAsync("/.well-known/openid-configuration", TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);

        using var document = System.Text.Json.JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        string[] subjectTypes = document.RootElement.GetProperty("subject_types_supported")
            .EnumerateArray().Select(e => e.GetString()!).ToArray();
        Assert.Contains("public", subjectTypes);
        Assert.Contains("pairwise", subjectTypes);
    }
}