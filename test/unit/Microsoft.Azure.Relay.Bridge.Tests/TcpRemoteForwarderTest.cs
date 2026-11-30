namespace Microsoft.Azure.Relay.Bridge.Test
{
    using System;
    using Xunit;

    public class TcpRemoteForwarderTest
    {
        const string RelayHost = "https://ns.servicebus.windows.net";

        [Theory]
        [InlineData("http://target:8080/", "/relay/a/b", "http://target:8080/a/b")]
        [InlineData("http://target:8080/", "/relay/a?x=1&y=2", "http://target:8080/a?x=1&y=2")]
        [InlineData("http://target:8080/", "/relay?x=1", "http://target:8080/?x=1")]
        [InlineData("http://target:8080/", "/relay", "http://target:8080/")]
        [InlineData("http://target:8080/", "/relay/", "http://target:8080/")]
        [InlineData("http://target:8080/", "/RELAY/a", "http://target:8080/a")]
        [InlineData("http://target:8080/api/v1/", "/relay/items/1", "http://target:8080/api/v1/items/1")]
        [InlineData("http://target:8080/api/v1/", "/relay", "http://target:8080/api/v1/")]
        [InlineData("http://target:8080/api/v1/", "/relay/a/%2e%2e/b", "http://target:8080/api/v1/b")]
        [InlineData("http://target:8080/api/v1/", "/relay/a/..\\b", "http://target:8080/api/v1/b")]
        [InlineData("https://target/", "/relay/a", "https://target/a")]
        public void TargetStaysOnConfiguredBase(string baseUri, string pathAndQuery, string expected)
        {
            Assert.True(TcpRemoteForwarder.TryGetTargetUri(new Uri(baseUri), "/relay", new Uri(RelayHost + pathAndQuery), out Uri target));
            Assert.Equal(expected, target.AbsoluteUri);
        }

        [Theory]
        [InlineData("http://target:8080/", "/relay/http://evil.example/x")]
        [InlineData("http://target:8080/", "/relay/http%3A%2F%2Fevil.example%2Fx")]
        [InlineData("http://target:8080/", "/relay/HTTP://evil.example/x")]
        [InlineData("http://target:8080/", "/relay///evil.example/x")]
        [InlineData("http://target:8080/", "/relay/%2F%2Fevil.example/x")]
        [InlineData("http://target:8080/", "/relay/\\\\evil.example/x")]
        [InlineData("http://target:8080/", "/relay/%5C%5Cevil.example/x")]
        [InlineData("http://target:8080/", "/relay///x@target:8080/")]
        [InlineData("http://target:8080/", "/relay/http://target:8080@evil.example/x")]
        [InlineData("http://target:8080/", "/relay///target:9090/x")]
        [InlineData("http://target:8080/", "/relay/../x")]
        [InlineData("http://target:8080/", "/relay/%2e%2e/x")]
        [InlineData("http://target:8080/api/v1/", "/relay/a/%252e%252e/b")]
        [InlineData("http://target:8080/api/v1/", "/relay/a/.%2e%5Cb")]
        [InlineData("http://target:8080/api/v1/", "/relay/%2e%2e/%2e%2e/x")]
        [InlineData("http://target:8080/", "/relayX/a")]
        [InlineData("http://target:8080/", "/other/a")]
        public void TargetOutsideConfiguredBaseIsRejected(string baseUri, string pathAndQuery)
        {
            Assert.False(TcpRemoteForwarder.TryGetTargetUri(new Uri(baseUri), "/relay", new Uri(RelayHost + pathAndQuery), out Uri target));
            Assert.Null(target);
        }
    }
}
