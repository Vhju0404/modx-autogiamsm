using System;
using System.Text;

namespace AutoGiamSM.ClientMod
{
    public sealed class ServerEndpoint
    {
        public int Index { get; private set; }
        public string Name { get; private set; }
        public string Host { get; private set; }
        public int Port { get; private set; }

        public ServerEndpoint(int index, string name, string host, int port)
        {
            Index = index;
            Name = name;
            Host = host;
            Port = port;
        }
    }

    public static class ServerEndpointTable
    {
        public static readonly ServerEndpoint[] OfficialServers = new ServerEndpoint[]
        {
            new ServerEndpoint(0, "Vũ Trụ 1", "dragon1.teamobi.com", 14445),
            new ServerEndpoint(1, "Vũ Trụ 2", "dragon2.teamobi.com", 14445),
            new ServerEndpoint(2, "Vũ Trụ 3", "dragon3.teamobi.com", 14445),
            new ServerEndpoint(3, "Vũ Trụ 4", "dragon4.teamobi.com", 14445),
            new ServerEndpoint(4, "Vũ Trụ 5", "dragon5.teamobi.com", 14445),
            new ServerEndpoint(5, "Vũ Trụ 6", "dragon6.teamobi.com", 14445),
            new ServerEndpoint(6, "Vũ Trụ 7", "dragon7.teamobi.com", 14445),
            new ServerEndpoint(7, "Vũ Trụ 8", "dragon10.teamobi.com", 14446),
            new ServerEndpoint(8, "Vũ Trụ 9", "dragon10.teamobi.com", 14447),
            new ServerEndpoint(9, "Vũ Trụ 10", "dragon10.teamobi.com", 14445),
            new ServerEndpoint(10, "Vũ Trụ 11", "dragon11.teamobi.com", 14445),
            new ServerEndpoint(11, "Vũ Trụ 12", "dragon12.teamobi.com", 14445),
            new ServerEndpoint(12, "Vũ Trụ 13", "dragon13.teamobi.com", 14446),
            new ServerEndpoint(13, "Vũ Trụ 14", "dragon14.teamobi.com", 18001),
            new ServerEndpoint(14, "Vũ Trụ 15", "dragon15.teamobi.com", 14445),
            new ServerEndpoint(15, "Super 1", "dragon11.teamobi.com", 14446),
            new ServerEndpoint(16, "Super 2", "dragonsuper.teamobi.com", 17001),
            new ServerEndpoint(17, "Super 3", "dragonsuper3.teamobi.com", 17001),
            new ServerEndpoint(18, "VIP 2", "dragon11.teamobi.com", 18001),
            new ServerEndpoint(19, "Universe 1", "dragon.indonaga.com", 14445),
            new ServerEndpoint(20, "Naga", "dragon.indonaga.com", 14446),
        };

        public static string BuildDefaultLinkString()
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < OfficialServers.Length; i++)
            {
                ServerEndpoint ep = OfficialServers[i];
                sb.Append(ep.Name);
                sb.Append(':');
                sb.Append(ep.Host);
                sb.Append(':');
                sb.Append(ep.Port);
                sb.Append(":0,");
            }
            sb.Append("0,0");
            return sb.ToString();
        }

        public static bool TryGetByIndex(int index, out ServerEndpoint endpoint)
        {
            if (index >= 0 && index < OfficialServers.Length)
            {
                endpoint = OfficialServers[index];
                return true;
            }
            endpoint = null;
            return false;
        }

        public static bool TryFindByName(string name, out ServerEndpoint endpoint)
        {
            if (!string.IsNullOrEmpty(name))
            {
                string trimmed = name.Trim();
                for (int i = 0; i < OfficialServers.Length; i++)
                {
                    if (string.Equals(OfficialServers[i].Name, trimmed, StringComparison.OrdinalIgnoreCase))
                    {
                        endpoint = OfficialServers[i];
                        return true;
                    }
                }
            }
            endpoint = null;
            return false;
        }

        public static bool Resolve(
            int requestedIndex,
            string cliHost,
            int cliPort,
            string cliName,
            out string host,
            out int port,
            out string name,
            out int resolvedIndex)
        {
            string trimmedHost = cliHost != null ? cliHost.Trim() : string.Empty;
            string trimmedName = cliName != null ? cliName.Trim() : string.Empty;

            ServerEndpoint byIndex;
            bool hasByIndex = TryGetByIndex(requestedIndex, out byIndex);
            if (!hasByIndex && trimmedName.Length > 0)
            {
                hasByIndex = TryFindByName(trimmedName, out byIndex);
            }

            if (trimmedHost.Length > 0 && cliPort > 0 && cliPort <= 65535)
            {
                host = trimmedHost;
                port = cliPort;
                resolvedIndex = hasByIndex ? byIndex.Index : 0;
                name = trimmedName.Length > 0
                    ? trimmedName
                    : (hasByIndex ? byIndex.Name : host);
                return true;
            }

            if (hasByIndex)
            {
                host = byIndex.Host;
                port = byIndex.Port;
                name = trimmedName.Length > 0 ? trimmedName : byIndex.Name;
                resolvedIndex = byIndex.Index;
                return true;
            }

            ServerEndpoint fallback = OfficialServers[0];
            host = fallback.Host;
            port = fallback.Port;
            name = fallback.Name;
            resolvedIndex = fallback.Index;
            return false;
        }
    }
}
