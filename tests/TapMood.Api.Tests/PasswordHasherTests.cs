using TapMood.Api.Services;

namespace TapMood.Api.Tests;

public sealed class PasswordHasherTests
{
    [Fact]
    public void Hash_round_trips_only_the_original_password()
    {
        var hash = PasswordHasher.Hash("Correct-Horse-123!");

        Assert.True(PasswordHasher.Verify("Correct-Horse-123!", hash));
        Assert.False(PasswordHasher.Verify("wrong-password", hash));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-hash")]
    [InlineData("100000.invalid-base64.invalid-base64")]
    [InlineData("-1.YQ==.YQ==")]
    public void Verify_rejects_malformed_hashes_without_throwing(string hash)
    {
        Assert.False(PasswordHasher.Verify("password", hash));
    }
}
