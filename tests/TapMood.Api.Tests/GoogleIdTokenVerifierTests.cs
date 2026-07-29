using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using TapMood.Api.Services;

namespace TapMood.Api.Tests;

public sealed class GoogleIdTokenVerifierTests
{
    [Fact]
    public void Placeholder_client_ids_do_not_enable_google_login()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Google:ClientId"] = "example-google-client-id.apps.googleusercontent.com"
            })
            .Build();

        var verifier = new GoogleIdTokenVerifier(
            configuration,
            NullLogger<GoogleIdTokenVerifier>.Instance);

        Assert.False(verifier.IsConfigured);
    }

    [Fact]
    public async Task Invalid_jwt_is_rejected_without_trusting_claims()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Google:ClientId"] = "tapmood-client.apps.googleusercontent.com"
            })
            .Build();
        var verifier = new GoogleIdTokenVerifier(
            configuration,
            NullLogger<GoogleIdTokenVerifier>.Instance);

        var identity = await verifier.VerifyAsync(
            "not-a-signed-google-jwt",
            TestContext.Current.CancellationToken);

        Assert.True(verifier.IsConfigured);
        Assert.Null(identity);
    }
}
