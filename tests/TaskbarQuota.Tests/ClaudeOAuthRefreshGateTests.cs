using System;
using TaskbarQuota.Services;
using TaskbarQuota.Usage;

namespace TaskbarQuota.Tests;

[Collection(WidgetRowSettingsCollection.Name)]
public class ClaudeOAuthRefreshGateTests : IDisposable
{
    public ClaudeOAuthRefreshGateTests() => ClaudeOAuth.ResetRefreshGateForTesting();

    public void Dispose() => ClaudeOAuth.ResetRefreshGateForTesting();

    [Fact]
    public void Refresh_scope_omits_the_scope_the_token_endpoint_rejects()
    {
        Assert.DoesNotContain("org:create_api_key", ClaudeOAuth.RefreshScope);
        Assert.Contains("user:profile", ClaudeOAuth.RefreshScope);
    }

    [Fact]
    public void Rejected_refresh_token_is_not_retried()
    {
        var now = DateTimeOffset.UtcNow;
        ClaudeOAuth.RecordRefreshFailure("refresh-a",
            "Claude token endpoint HTTP 400: {\"error\": \"invalid_scope\"}", now);

        Assert.False(ClaudeOAuth.CanAttemptRefresh("refresh-a", now.AddDays(1)));
        Assert.Null(ClaudeOAuth.RefreshUnavailable("refresh-a"));
        Assert.True(ClaudeOAuth.CanAttemptRefresh("refresh-b", now));
    }

    [Fact]
    public void Transient_refresh_failures_back_off()
    {
        var now = DateTimeOffset.UtcNow;
        ClaudeOAuth.RecordRefreshFailure("refresh-a", "Claude token endpoint HTTP 500: oops", now);

        Assert.False(ClaudeOAuth.CanAttemptRefresh("refresh-a", now.AddMinutes(4)));
        var error = Assert.Throws<ProviderException>(() => ClaudeOAuth.RefreshUnavailable("refresh-a"));
        Assert.Equal(ProviderErrorKind.Other, error.Kind);
        Assert.True(ClaudeOAuth.CanAttemptRefresh("refresh-a", now.AddMinutes(5)));
        Assert.Equal(TimeSpan.FromMinutes(10), ClaudeOAuth.RefreshBackoff(2));
        Assert.Equal(TimeSpan.FromHours(6), ClaudeOAuth.RefreshBackoff(20));
    }

    [Fact]
    public void DnsFailureOnWakeKeepsAccountAndAllowsAnEarlyRetry()
    {
        var now = DateTimeOffset.UtcNow;
        ClaudeOAuth.RecordRefreshFailure("test-grant", "DNS unavailable", now, nameResolutionFailed: true);
        var error = Assert.Throws<ProviderException>(() => ClaudeOAuth.RefreshUnavailable("test-grant"));
        Assert.Equal(ProviderErrorKind.Other, error.Kind);
        Assert.False(ClaudeOAuth.CanAttemptRefresh("test-grant", now.AddSeconds(29)));
        Assert.True(ClaudeOAuth.CanAttemptRefresh("test-grant", now.AddSeconds(30)));
        ClaudeOAuth.RecordRefreshFailure("test-grant", "DNS unavailable", now.AddSeconds(30), nameResolutionFailed: true);
        Assert.False(ClaudeOAuth.CanAttemptRefresh("test-grant", now.AddMinutes(1)));
        Assert.True(ClaudeOAuth.CanAttemptRefresh("test-grant", now.AddMinutes(11)));
    }
}
