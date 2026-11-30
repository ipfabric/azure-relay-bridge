namespace Microsoft.Azure.Relay.Bridge.Test
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Net;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Text;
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
        [InlineData("Connection", null, true)]
        [InlineData("Keep-Alive", null, true)]
        [InlineData("proxy-connection", null, true)]
        [InlineData("TE", null, true)]
        [InlineData("Trailer", null, true)]
        [InlineData("transfer-encoding", null, true)]
        [InlineData("Upgrade", null, true)]
        [InlineData("X-Hop", "close, x-hop", true)]
        [InlineData("x-hop", "X-Hop", true)]
        [InlineData("X-Other", "close, X-Hop", false)]
        [InlineData("Content-Length", null, false)]
        [InlineData("Content-Type", "close", false)]
        [InlineData("Set-Cookie", null, false)]
        [InlineData("Location", null, false)]
        public void HopByHopResponseHeadersAreNotCopied(string headerName, string connection, bool expected)
        {
            var response = new HttpResponseMessage();
            if (connection != null)
            {
                response.Headers.Add("Connection", connection);
            }
            Assert.Equal(expected, TcpRemoteForwarder.IsHopByHopHeader(headerName, response.Headers));
        }

        [Fact]
        public async Task RequestHeadersReachTheTargetVerbatim()
        {
            var headers = new WebHeaderCollection
            {
                { "Host", "relay.example" },
                { "Content-Type", "not a media type" },
                { "Content-Encoding", "gzip" },
                { "Content-Language", "de" },
                { "If-Modified-Since", "not a date" },
                { "X-Custom", "value" },
            };
            var request = new HttpRequestMessage(HttpMethod.Post, "http://placeholder/")
            {
                Content = new ByteArrayContent(new byte[] { 1, 2, 3 }),
            };

            TcpRemoteForwarder.CopyRequestHeaders(headers, request);
            string head = await SendAndCaptureRequestHead(request);

            Assert.Contains("\r\nContent-Type: not a media type\r\n", head);
            Assert.Contains("\r\nContent-Encoding: gzip\r\n", head);
            Assert.Contains("\r\nContent-Language: de\r\n", head);
            Assert.Contains("\r\nIf-Modified-Since: not a date\r\n", head);
            Assert.Contains("\r\nX-Custom: value\r\n", head);
            Assert.DoesNotContain("relay.example", head);
        }

        [Fact]
        public void ContentHeadersWithoutBodyAreDropped()
        {
            var headers = new WebHeaderCollection { { "Content-Language", "de" }, { "X-Custom", "value" } };
            var request = new HttpRequestMessage(HttpMethod.Get, "http://placeholder/");

            TcpRemoteForwarder.CopyRequestHeaders(headers, request);

            Assert.Null(request.Content);
            Assert.False(request.Headers.NonValidated.Contains("Content-Language"));
            Assert.Equal(new[] { "value" }, request.Headers.GetValues("X-Custom"));
        }

        [Theory]
        [InlineData("X-Custom", "a\r\n X-Injected: 1")]
        [InlineData("X-Custom", "a\r\n\tX-Injected: 1")]
        [InlineData("X-Custom", "a\r\nX-Injected: 1")]
        [InlineData("X-Custom", "a\nX-Injected: 1")]
        [InlineData("X-Custom", "a\rX-Injected: 1")]
        [InlineData("X-Custom", "a\0X-Injected: 1")]
        [InlineData("User-Agent", "a\r\nX-Injected: 1")]
        [InlineData("Content-Type", "a\r\nX-Injected: 1")]
        public void RequestHeaderValuesWithLineBreaksAreRefused(string headerName, string value)
        {
            var headers = new NameValueCollection { { headerName, value } };
            var request = new HttpRequestMessage(HttpMethod.Post, "http://placeholder/")
            {
                Content = new ByteArrayContent(new byte[] { 1 }),
            };

            var e = Assert.Throws<InvalidOperationException>(() => TcpRemoteForwarder.CopyRequestHeaders(headers, request));

            Assert.DoesNotContain("X-Injected", e.Message);
            Assert.False(request.Headers.NonValidated.Contains(headerName));
            Assert.False(request.Content.Headers.NonValidated.Contains(headerName));
        }

        [Fact]
        public void ForwardedResponseHeadersLeaveOutHopByHopHeaders()
        {
            var response = new HttpResponseMessage { Content = new ByteArrayContent(new byte[0]) };
            response.Headers.Add("Connection", "close, X-Hop, Content-Language");
            response.Headers.Add("Keep-Alive", "timeout=5");
            response.Headers.TryAddWithoutValidation("X-Hop", "1");
            response.Headers.Add("Location", "/next");
            response.Content.Headers.Add("Content-Language", "de");
            response.Content.Headers.Add("Content-Type", "text/plain");

            var forwarded = new List<KeyValuePair<string, string>>(TcpRemoteForwarder.ForwardedResponseHeaders(response));

            Assert.Contains(new KeyValuePair<string, string>("Location", "/next"), forwarded);
            Assert.Contains(new KeyValuePair<string, string>("Content-Type", "text/plain"), forwarded);
            Assert.DoesNotContain(forwarded, h => h.Key == "Connection" || h.Key == "Keep-Alive" || h.Key == "X-Hop" || h.Key == "Content-Language");
        }

        static async Task<string> SendAndCaptureRequestHead(HttpRequestMessage request)
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                int port = ((IPEndPoint)listener.LocalEndpoint).Port;
                request.RequestUri = new Uri($"http://127.0.0.1:{port}/");
                var server = Task.Run(async () =>
                {
                    using var socket = await listener.AcceptTcpClientAsync();
                    var stream = socket.GetStream();
                    var received = new StringBuilder();
                    var buffer = new byte[4096];
                    while (!received.ToString().Contains("\r\n\r\n"))
                    {
                        int read = await stream.ReadAsync(buffer, 0, buffer.Length);
                        if (read == 0)
                        {
                            break;
                        }
                        received.Append(Encoding.ASCII.GetString(buffer, 0, read));
                    }
                    byte[] response = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(response, 0, response.Length);
                    return received.ToString();
                });

                using var client = new HttpClient(TcpRemoteForwarder.CreateHttpHandler("127.0.0.1", false));
                using var response = await client.SendAsync(request);
                string received = await server;
                return received.Substring(0, received.IndexOf("\r\n\r\n") + 2);
            }
            finally
            {
                listener.Stop();
            }
        }

        [Theory]
        [InlineData("localhost", false)]
        [InlineData("LocalHost", false)]
        [InlineData("127.0.0.1", false)]
        [InlineData("127.1.2.3", false)]
        [InlineData("::1", false)]
        [InlineData("[::1]", false)]
        [InlineData("localhost.example.com", true)]
        [InlineData("localhostx", true)]
        [InlineData("service.example.com", true)]
        [InlineData("10.1.1.1", true)]
        [InlineData("::2", true)]
        public void ProxyIsSkippedOnlyForLoopbackTargets(string targetServer, bool useProxy)
        {
            using var handler = TcpRemoteForwarder.CreateHttpHandler(targetServer, false);
            Assert.Equal(useProxy, handler.UseProxy);
        }

        [Theory]
        [InlineData("/relay/x", "http://target:8080/api/x")]
        [InlineData("/relay/apiother", "http://target:8080/api/apiother")]
        [InlineData("/relay", "http://target:8080/api/")]
        public void BasePathWithoutTrailingSlashIsADirectory(string pathAndQuery, string expected)
        {
            Uri baseUri = TcpRemoteForwarder.CreateBaseAddress("http", "target", 8080, "/api");
            Assert.True(TcpRemoteForwarder.TryGetTargetUri(baseUri, "/relay", new Uri(RelayHost + pathAndQuery), out Uri target));
            Assert.Equal(expected, target.AbsoluteUri);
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

            using var client = new HttpClient(TcpRemoteForwarder.CreateHttpHandler("127.0.0.1", false));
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
