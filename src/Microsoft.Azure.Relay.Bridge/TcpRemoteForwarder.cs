// Copyright (c) Microsoft. All rights reserved.
// Licensed under the MIT license. See LICENSE file in the project root for full license information.

namespace Microsoft.Azure.Relay.Bridge
{
    using System;
    using System.Collections.Generic;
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
                this.httpClient = new HttpClient(CreateHttpHandler(insecure));
                this.httpClient.BaseAddress = CreateBaseAddress(portName, targetServer, targetPort, targetPath);
                this.httpClient.DefaultRequestHeaders.ExpectContinue = false;
                this.relaySubpath = "/" + relayName;
            }
        }

        internal static Uri CreateBaseAddress(string scheme, string targetServer, int targetPort, string targetPath)
        {
            return new UriBuilder(scheme, targetServer, targetPort, targetPath).Uri;
        }

        internal static HttpClientHandler CreateHttpHandler(bool insecure)
        {
            // One handler serves all callers, so a shared cookie store would carry cookies between them.
            // Cookie and Set-Cookie still pass through as ordinary headers.
            var httpHandler = new HttpClientHandler { UseCookies = false };
            if ( insecure )
            {
                httpHandler.ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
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
                Console.WriteLine($"Error: {e.GetType().Name}: {e.Message}");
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

            // The relay name alone maps to the binding path as written. Below it, the binding path acts as a
            // directory: relative paths resolve against the last '/', and the check below compares path prefixes.
            string relativePath = path.Substring(relaySubpath.Length);
            Uri directory = baseUri;
            if (relativePath.StartsWith("/"))
            {
                relativePath = relativePath.Substring(1);
                if (!baseUri.AbsolutePath.EndsWith("/", StringComparison.Ordinal))
                {
                    // Resolving keeps an IPv6 zone id, which AbsoluteUri drops.
                    directory = new Uri(baseUri, "./" + baseUri.Segments[baseUri.Segments.Length - 1] + "/");
                }
            }

            int queryStart = relativePath.IndexOf('?');
            if (HasDotSegment(queryStart < 0 ? relativePath : relativePath.Substring(0, queryStart)) ||
                !Uri.TryCreate(directory, relativePath, out Uri candidate) ||
                !string.Equals(candidate.Scheme, baseUri.Scheme, StringComparison.OrdinalIgnoreCase) ||
                // IdnHost keeps the IPv6 zone id, which Host drops.
                !string.Equals(candidate.IdnHost, baseUri.IdnHost, StringComparison.OrdinalIgnoreCase) ||
                candidate.Port != baseUri.Port ||
                candidate.UserInfo.Length != 0 ||
                !candidate.AbsolutePath.StartsWith(directory.AbsolutePath, StringComparison.Ordinal))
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
                string contentType = context.Request.Headers[HttpRequestHeader.ContentType];
                if (!string.IsNullOrEmpty(contentType))
                {
                    if (MediaTypeHeaderValue.TryParse(contentType, out var mediaTypeHeaderValue))
                    {
                        requestMessage.Content.Headers.ContentType = mediaTypeHeaderValue;
                    }
                    else
                    {
                        throw new InvalidOperationException($"Invalid Content-Type header value: {contentType}");
                    }
                }
            }

            requestMessage.RequestUri = targetUri;
            requestMessage.Method = new HttpMethod(context.Request.HttpMethod);

            foreach (var headerName in context.Request.Headers.AllKeys)
            {
                if (string.Equals(headerName, "Host", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(headerName, "Content-Type", StringComparison.OrdinalIgnoreCase))
                {
                    // Don't flow these headers here
                    continue;
                }

                requestMessage.Headers.Add(headerName, context.Request.Headers[headerName]);
            }

            return requestMessage;
        }

        async Task SendResponseAsync(RelayedHttpListenerContext context, HttpResponseMessage responseMessage)
        {
            context.Response.StatusCode = responseMessage.StatusCode;
            context.Response.StatusDescription = responseMessage.ReasonPhrase;
            foreach (KeyValuePair<string, IEnumerable<string>> header in responseMessage.Headers)
            {
                if (string.Equals(header.Key, "Transfer-Encoding"))
                {
                    continue;
                }

                context.Response.Headers.Add(header.Key, string.Join(",", header.Value));
            }

            foreach (KeyValuePair<string, IEnumerable<string>> header in responseMessage.Content.Headers)
            {
                context.Response.Headers.Add(header.Key, string.Join(",", header.Value));
            }

            var responseStream = await responseMessage.Content.ReadAsStreamAsync();
            await responseStream.CopyToAsync(context.Response.OutputStream);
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