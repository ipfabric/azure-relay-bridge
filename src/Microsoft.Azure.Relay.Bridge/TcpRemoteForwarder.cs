// Copyright (c) Microsoft. All rights reserved.
// Licensed under the MIT license. See LICENSE file in the project root for full license information.

namespace Microsoft.Azure.Relay.Bridge
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Diagnostics;
    using System.Globalization;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Net.Http.Headers;
    using System.Net.NetworkInformation;
    using System.Net.Sockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Configuration;
    using Microsoft.Azure.Relay;

    sealed class TcpRemoteForwarder : IRemoteRequestForwarder
    {
        readonly Config config;
        readonly int targetPort;
        readonly string targetServer;
        static Random rnd = new Random();
        private HttpClient httpClient;
        private string relaySubpath;

        internal TcpRemoteForwarder(Config config, string relayName, string portName, string targetServer, int targetPort, string targetPath, bool http, bool insecure)
        {
            this.config = config;
            this.PortName = portName;
            this.targetServer = targetServer;
            this.targetPort = targetPort;

            
            if ( http )
            {
                this.httpClient = new HttpClient(CreateHttpHandler(targetServer, insecure));
                this.httpClient.BaseAddress = CreateBaseAddress(portName, targetServer, targetPort, targetPath);
                this.httpClient.DefaultRequestHeaders.ExpectContinue = false;
                this.relaySubpath = "/" + relayName;
            }
        }

        internal static Uri CreateBaseAddress(string scheme, string targetServer, int targetPort, string targetPath)
        {
            var baseAddress = new UriBuilder(scheme, targetServer, targetPort, targetPath);
            // Relative paths resolve against the last '/', and the target check compares path prefixes,
            // so the base path has to end with '/' to act as a directory.
            if (!baseAddress.Path.EndsWith("/", StringComparison.Ordinal))
            {
                baseAddress.Path += "/";
            }
            return baseAddress.Uri;
        }

        internal static HttpClientHandler CreateHttpHandler(string targetServer, bool insecure)
        {
            // One handler serves all callers, so a shared cookie store would carry cookies between them.
            // Cookie and Set-Cookie still pass through as ordinary headers.
            var httpHandler = new HttpClientHandler { UseCookies = false };
            if ( insecure )
            {
                httpHandler.ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
            }
            // A proxy from the environment or the system settings must not receive requests meant for this machine.
            if ( string.Equals(targetServer, "localhost", StringComparison.OrdinalIgnoreCase) ||
                 (IPAddress.TryParse(targetServer, out var address) && IPAddress.IsLoopback(address)) )
            {
                httpHandler.UseProxy = false;
            }
            return httpHandler;
        }

        public string PortName { get; }

        public async Task HandleConnectionAsync(HybridConnectionStream hybridConnectionStream)
        {
            EventTraceActivity handleConnectionActivity = BridgeEventSource.NewActivity("HandleTcpConnection");

            using (TcpClient client = new TcpClient())
            {
                client.NoDelay = true;
                client.SendBufferSize = client.ReceiveBufferSize = 65536;
                client.SendTimeout = 60000;
                if (config.BindAddress != null)
                {
                    var computerProperties = IPGlobalProperties.GetIPGlobalProperties();
                    var unicastAddresses = computerProperties.GetUnicastAddresses();
                    IList<IPAddress> ipAddresses = null;

                    ipAddresses = IPAddress.TryParse(config.BindAddress, out var ipAddress)
                        ? new[] { ipAddress }
                        : Dns.GetHostEntry(config.BindAddress).AddressList;

                    List<IPAddress> eligibleAddresses = new List<IPAddress>();
                    eligibleAddresses.AddRange(from hostAddress in ipAddresses
                                               where IPAddress.IsLoopback(hostAddress)
                                               select hostAddress);
                    eligibleAddresses.AddRange(from unicastAddress in unicastAddresses
                                               join hostAddress in ipAddresses on unicastAddress.Address equals hostAddress
                                               where !IPAddress.IsLoopback(hostAddress)
                                               select hostAddress);
                    // pick one of those eligible endpoints
                    client.Client.Bind(new IPEndPoint(eligibleAddresses[rnd.Next(eligibleAddresses.Count)], 0));
                }
                await client.ConnectAsync(targetServer, targetPort).ConfigureAwait(false);
                var tcpstream = client.GetStream();

                BridgeEventSource.Log.RemoteForwardTcpSocketAccepted(handleConnectionActivity, $"{targetServer}:{targetPort}");

                CancellationTokenSource socketAbort = new CancellationTokenSource();
                await Task.WhenAll(
                    StreamPump.RunAsync(hybridConnectionStream, tcpstream,
                        () => client.Client.Shutdown(SocketShutdown.Send), socketAbort.Token)
                        .ContinueWith((t) => socketAbort.Cancel(), TaskContinuationOptions.OnlyOnFaulted),
                    StreamPump.RunAsync(tcpstream, hybridConnectionStream, () => hybridConnectionStream.Shutdown(), socketAbort.Token))
                        .ContinueWith((t) => socketAbort.Cancel(), TaskContinuationOptions.OnlyOnFaulted).ConfigureAwait(false);

            }

        }

       
        public async Task HandleRequest(RelayedHttpListenerContext ctx)
        {
            EventTraceActivity handleRequestActivity = BridgeEventSource.NewActivity("HandleRequest");
            
            DateTime startTimeUtc = DateTime.UtcNow;
            try
            {
                if (!TryGetTargetUri(this.httpClient.BaseAddress, this.relaySubpath, ctx.Request.Url, out Uri targetUri))
                {
                    ctx.Response.StatusCode = HttpStatusCode.NotFound;
                    await ctx.Response.CloseAsync();
                    return;
                }
                HttpRequestMessage requestMessage = CreateHttpRequestMessage(ctx, targetUri);
                HttpResponseMessage responseMessage = await this.httpClient.SendAsync(requestMessage);
                await SendResponseAsync(ctx, responseMessage);
                await ctx.Response.CloseAsync();
            }
            catch (Exception e)
            {
                // Keep exception details out of stdout; they go to the event source at warning level.
                Console.WriteLine($"Error: {e.GetType().Name}");
                BridgeEventSource.Log.HandledExceptionAsWarning(handleRequestActivity, e);
                SendErrorResponse(e, ctx);
            }
            finally
            {
                DateTime stopTimeUtc = DateTime.UtcNow;
                StringBuilder buffer = new StringBuilder();
                buffer.Append($"{startTimeUtc.ToString("s", CultureInfo.InvariantCulture)}, ");
                buffer.Append($"\"{ctx.Request.HttpMethod} {ctx.Request.Url.GetComponents(UriComponents.PathAndQuery, UriFormat.Unescaped)}\", ");
                buffer.Append($"{(int)ctx.Response.StatusCode}, ");
                buffer.Append($"{(int)stopTimeUtc.Subtract(startTimeUtc).TotalMilliseconds}");
                BridgeEventSource.Log.RemoteForwardHttpRequestForwarded(handleRequestActivity, buffer.ToString());
            }
        }

        internal static bool TryGetTargetUri(Uri baseUri, string relaySubpath, Uri requestUrl, out Uri target)
        {
            target = null;
            // A relay name may end with '/', and the boundary check below adds its own.
            relaySubpath = relaySubpath.TrimEnd('/');
            string path = requestUrl.GetComponents(UriComponents.PathAndQuery, UriFormat.Unescaped);
            if (!path.StartsWith(relaySubpath, StringComparison.OrdinalIgnoreCase) ||
                (path.Length > relaySubpath.Length && path[relaySubpath.Length] != '/' && path[relaySubpath.Length] != '?'))
            {
                return false;
            }

            string relativePath = path.Substring(relaySubpath.Length);
            if (relativePath.StartsWith("/"))
            {
                relativePath = relativePath.Substring(1);
            }

            int queryStart = relativePath.IndexOf('?');
            if (HasDotSegment(queryStart < 0 ? relativePath : relativePath.Substring(0, queryStart)) ||
                !Uri.TryCreate(baseUri, relativePath, out Uri candidate) ||
                !string.Equals(candidate.Scheme, baseUri.Scheme, StringComparison.OrdinalIgnoreCase) ||
                // IdnHost keeps the IPv6 zone id, which Host drops.
                !string.Equals(candidate.IdnHost, baseUri.IdnHost, StringComparison.OrdinalIgnoreCase) ||
                candidate.Port != baseUri.Port ||
                candidate.UserInfo.Length != 0 ||
                !candidate.AbsolutePath.StartsWith(baseUri.AbsolutePath, StringComparison.Ordinal))
            {
                return false;
            }

            target = candidate;
            return true;
        }

        static bool HasDotSegment(string path)
        {
            // Unescape until stable so that double-encoded dots are found too.
            string previous;
            do
            {
                previous = path;
                path = Uri.UnescapeDataString(path);
            }
            while (path != previous);

            return path.Split('/', '\\').Any(segment => segment == "." || segment == "..");
        }

        HttpRequestMessage CreateHttpRequestMessage(RelayedHttpListenerContext context, Uri targetUri)
        {
            var requestMessage = new HttpRequestMessage();
            if (context.Request.HasEntityBody)
            {
                requestMessage.Content = new StreamContent(context.Request.InputStream);
            }

            requestMessage.RequestUri = targetUri;
            requestMessage.Method = new HttpMethod(context.Request.HttpMethod);
            CopyRequestHeaders(context.Request.Headers, requestMessage);

            return requestMessage;
        }

        internal static void CopyRequestHeaders(NameValueCollection headers, HttpRequestMessage requestMessage)
        {
            foreach (var headerName in headers.AllKeys)
            {
                if (string.Equals(headerName, "Host", StringComparison.OrdinalIgnoreCase))
                {
                    // Don't flow this header here
                    continue;
                }

                string value = headers[headerName];
                // Values are copied without validation, so CR, LF or NUL would reach the target's request head as written.
                if (value != null && value.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0)
                {
                    throw new InvalidOperationException("Invalid request header value. The value is not shown.");
                }
                if (!requestMessage.Headers.TryAddWithoutValidation(headerName, value) && requestMessage.Content != null)
                {
                    requestMessage.Content.Headers.TryAddWithoutValidation(headerName, value);
                }
            }
        }

        async Task SendResponseAsync(RelayedHttpListenerContext context, HttpResponseMessage responseMessage)
        {
            context.Response.StatusCode = responseMessage.StatusCode;
            context.Response.StatusDescription = responseMessage.ReasonPhrase;
            foreach (KeyValuePair<string, string> header in ForwardedResponseHeaders(responseMessage))
            {
                context.Response.Headers.Add(header.Key, header.Value);
            }

            var responseStream = await responseMessage.Content.ReadAsStreamAsync();
            await responseStream.CopyToAsync(context.Response.OutputStream);
        }

        internal static IEnumerable<KeyValuePair<string, string>> ForwardedResponseHeaders(HttpResponseMessage responseMessage)
        {
            return from header in responseMessage.Headers.Concat(responseMessage.Content.Headers)
                   where !IsHopByHopHeader(header.Key, responseMessage.Headers)
                   select new KeyValuePair<string, string>(header.Key, string.Join(",", header.Value));
        }

        static readonly string[] HopByHopHeaders = { "Connection", "Keep-Alive", "Proxy-Connection", "TE", "Trailer", "Transfer-Encoding", "Upgrade" };

        internal static bool IsHopByHopHeader(string headerName, HttpResponseHeaders responseHeaders)
        {
            return HopByHopHeaders.Contains(headerName, StringComparer.OrdinalIgnoreCase) ||
                responseHeaders.Connection.Contains(headerName, StringComparer.OrdinalIgnoreCase);
        }

        void SendErrorResponse(Exception e, RelayedHttpListenerContext context)
        {
            context.Response.StatusCode = HttpStatusCode.InternalServerError;

#if DEBUG || INCLUDE_ERROR_DETAILS
            context.Response.StatusDescription = $"Internal Server Error: {e.GetType().FullName}: {e.Message}";
#endif
            context.Response.Close();
        }

        
    }
}