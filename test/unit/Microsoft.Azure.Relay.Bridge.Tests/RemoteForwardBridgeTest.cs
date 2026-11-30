namespace Microsoft.Azure.Relay.Bridge.Test
{
    using System.Collections.Generic;
    using System.Threading.Tasks;
    using Microsoft.Azure.Relay.Bridge.Configuration;
    using Xunit;

    public class RemoteForwardBridgeTest
    {
        static HybridConnectionListener CreateListener(bool refuseStreamConnections)
        {
            var connectionString = new RelayConnectionStringBuilder(
                "Endpoint=sb://relay.example/;SharedAccessKeyName=name;SharedAccessKey=a2V5;EntityPath=web");
            var bridge = new RemoteForwardBridge(new Config(), connectionString, new Dictionary<string, IRemoteForwarder>(), refuseStreamConnections);
            return bridge.CreateListener();
        }

        [Fact]
        public async Task ListenerRefusesStreamConnectionsWhenConfigured()
        {
            var listener = CreateListener(true);

            Assert.NotNull(listener.AcceptHandler);
            Assert.False(await listener.AcceptHandler(null));
        }

        [Fact]
        public void ListenerAcceptsStreamConnectionsByDefault()
        {
            Assert.Null(CreateListener(false).AcceptHandler);
        }
    }
}
