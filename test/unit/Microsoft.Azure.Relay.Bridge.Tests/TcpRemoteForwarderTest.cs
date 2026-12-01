namespace Microsoft.Azure.Relay.Bridge.Test
{
    using System;
    using System.Collections.Generic;
    using System.Net;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Threading.Tasks;
    using Xunit;

    public class TcpRemoteForwarderTest
    {
        const string RelayHost = "sb://ns.servicebus.windows.net";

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
        [InlineData("http://[fe80::1%eth0]:8080/", "/relay/http://[fe80::1%25eth1]:8080/x")]
        [InlineData("http://[::1]:8080/", "/relay/http://[::1%25eth0]:8080/x")]
        public void TargetOutsideConfiguredBaseIsRejected(string baseUri, string pathAndQuery)
        {
            Assert.False(TcpRemoteForwarder.TryGetTargetUri(new Uri(baseUri), "/relay", new Uri(RelayHost + pathAndQuery), out Uri target));
            Assert.Null(target);
        }

        [Theory]
        [InlineData("/relay/x")]
        [InlineData("/relay/http://[fe80::1%25eth0]:8080/x")]
        public void ScopedTargetKeepsItsZone(string pathAndQuery)
        {
            var baseUri = new Uri("http://[fe80::1%eth0]:8080/");
            Assert.True(TcpRemoteForwarder.TryGetTargetUri(baseUri, "/relay", new Uri(RelayHost + pathAndQuery), out Uri target));
            Assert.Equal("fe80::1%eth0", target.IdnHost);
            Assert.Equal("/x", target.AbsolutePath);
        }

        [Theory]
        [InlineData("/relay/x", "http://target:8080/api/x")]
        [InlineData("/relay/", "http://target:8080/api/")]
        public void RelayNameWithTrailingSlashMatchesItsSubpaths(string pathAndQuery, string expected)
        {
            Assert.True(TcpRemoteForwarder.TryGetTargetUri(new Uri("http://target:8080/api/"), "/relay/", new Uri(RelayHost + pathAndQuery), out Uri target));
            Assert.Equal(expected, target.AbsoluteUri);
        }

        [Theory]
        [InlineData("/api", "/relay", "http://target:8080/api")]
        [InlineData("/api", "/relay?x=1", "http://target:8080/api?x=1")]
        [InlineData("/api/", "/relay", "http://target:8080/api/")]
        [InlineData("/", "/relay", "http://target:8080/")]
        public void RelayNameMapsToTheBindingPathAsWritten(string targetPath, string pathAndQuery, string expected)
        {
            Uri baseUri = TcpRemoteForwarder.CreateBaseAddress("http", "target", 8080, targetPath);
            Assert.True(TcpRemoteForwarder.TryGetTargetUri(baseUri, "/relay", new Uri(RelayHost + pathAndQuery), out Uri target));
            Assert.Equal(expected, target.AbsoluteUri);
        }

        [Theory]
        [InlineData("/api", "/relay/", "http://target:8080/api/")]
        [InlineData("/api", "/relay/x", "http://target:8080/api/x")]
        [InlineData("/api", "/relay/apiother", "http://target:8080/api/apiother")]
        [InlineData("/api", "/relay/?x=1", "http://target:8080/api/?x=1")]
        [InlineData("/api/", "/relay/x", "http://target:8080/api/x")]
        public void SubpathsMapBelowTheBindingPath(string targetPath, string pathAndQuery, string expected)
        {
            Uri baseUri = TcpRemoteForwarder.CreateBaseAddress("http", "target", 8080, targetPath);
            Assert.True(TcpRemoteForwarder.TryGetTargetUri(baseUri, "/relay", new Uri(RelayHost + pathAndQuery), out Uri target));
            Assert.Equal(expected, target.AbsoluteUri);
        }

        [Fact]
        public void ScopedTargetKeepsItsZoneBelowTheBindingPath()
        {
            Uri baseUri = TcpRemoteForwarder.CreateBaseAddress("http", "fe80::1%eth0", 8080, "/api");
            Assert.True(TcpRemoteForwarder.TryGetTargetUri(baseUri, "/relay", new Uri(RelayHost + "/relay/x"), out Uri target));
            Assert.Equal("fe80::1%eth0", target.IdnHost);
            Assert.Equal("/api/x", target.AbsolutePath);
        }

        [Theory]
        [InlineData("/relay/http://target:8080/apiother")]
        [InlineData("/relay/http://target:8080/api")]
        public void SubpathOutsideBindingPathWithoutTrailingSlashIsRejected(string pathAndQuery)
        {
            Uri baseUri = TcpRemoteForwarder.CreateBaseAddress("http", "target", 8080, "/api");
            Assert.False(TcpRemoteForwarder.TryGetTargetUri(baseUri, "/relay", new Uri(RelayHost + pathAndQuery), out Uri target));
            Assert.Null(target);
        }

        [Fact]
        public async Task ForwarderHandlerDoesNotShareCookiesBetweenRequests()
        {
            var portProbe = new TcpListener(IPAddress.Loopback, 0);
            portProbe.Start();
            int port = ((IPEndPoint)portProbe.LocalEndpoint).Port;
            portProbe.Stop();
            string url = $"http://127.0.0.1:{port}/";

            using var listener = new HttpListener();
            listener.Prefixes.Add(url);
            listener.Start();
            var receivedCookies = new List<string>();
            var server = Task.Run(async () =>
            {
                for (int i = 0; i < 2; i++)
                {
                    var context = await listener.GetContextAsync();
                    receivedCookies.Add(context.Request.Headers["Cookie"]);
                    context.Response.Headers.Add("Set-Cookie", "session=first");
                    context.Response.Close();
                }
            });

            using var client = new HttpClient(TcpRemoteForwarder.CreateHttpHandler(false));
            var firstResponse = await client.GetAsync(url);
            var secondRequest = new HttpRequestMessage(HttpMethod.Get, url);
            secondRequest.Headers.Add("Cookie", "caller=second");
            await client.SendAsync(secondRequest);
            await server;

            Assert.Contains("session=first", firstResponse.Headers.GetValues("Set-Cookie"));
            Assert.Null(receivedCookies[0]);
            Assert.Equal("caller=second", receivedCookies[1]);
        }
    }
}
