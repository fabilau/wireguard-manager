namespace WireguardManager.Core;

public static class WgDumpParser
{
    /// <summary>
    /// Parses `wg show all dump` output into per-interface stats.
    /// Interface line (5 cols): iface \t privkey \t pubkey \t listen-port \t fwmark
    /// Peer line (9 cols):      iface \t pubkey \t psk \t endpoint \t allowed-ips \t latest-handshake \t rx \t tx \t keepalive
    /// </summary>
    public static List<ActiveInterfaceDto> ParseAllDump(string dumpOutput)
    {
        var byIface = new Dictionary<string, ActiveInterfaceDto>(StringComparer.OrdinalIgnoreCase);

        foreach (var raw in dumpOutput.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.Trim();
            if (string.IsNullOrEmpty(line)) continue;
            var cols = line.Split('\t');
            if (cols.Length == 5)
            {
                var iface = cols[0];
                int? listenPort = int.TryParse(cols[3], out var lp) && lp > 0 ? lp : null;
                byIface[iface] = new ActiveInterfaceDto
                {
                    Name = iface,
                    InterfaceName = iface,
                    ListenPort = listenPort
                };
            }
            else if (cols.Length >= 8)
            {
                var iface = cols[0];
                if (!byIface.TryGetValue(iface, out var dto))
                {
                    dto = new ActiveInterfaceDto { Name = iface, InterfaceName = iface };
                    byIface[iface] = dto;
                }

                var ep = cols[3];
                if (!string.IsNullOrWhiteSpace(ep) && ep != "(none)" && string.IsNullOrEmpty(dto.Endpoint))
                    dto.Endpoint = ep;

                var aips = cols[4];
                if (!string.IsNullOrWhiteSpace(aips) && aips != "(none)")
                {
                    foreach (var ip in aips.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        if (!dto.AllowedIPs.Contains(ip))
                            dto.AllowedIPs.Add(ip);
                    }
                }

                if (long.TryParse(cols[5], out var hs) && hs > dto.LastHandshakeUnix)
                    dto.LastHandshakeUnix = hs;

                if (long.TryParse(cols[6], out var rx))
                    dto.Rx += rx;

                if (long.TryParse(cols[7], out var tx))
                    dto.Tx += tx;
            }
        }

        return byIface.Values.ToList();
    }
}
