// SPDX-License-Identifier: AGPL-3.0-only
using System.Buffers;
using System.Net;
using System.Net.Sockets;

namespace Assinador.Core.Trust;

public sealed class CrlDownloader : IDisposable
{
    public const int MaximumBytes = 20 * 1024 * 1024;

    private readonly HttpClient client = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        ConnectTimeout = TimeSpan.FromSeconds(8),
        ConnectCallback = ConnectPublicAsync
    });

    public async Task<byte[]> DownloadAsync(Uri uri, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 4; attempt++)
        {
            if (!IsEligible(uri))
                throw new IOException("Endereço de LCR fora da política de transporte.");
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(8));
            using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
            {
                if (response.Headers.Location is not { } location || !Uri.TryCreate(uri, location, out var next) ||
                    (uri.Scheme == "https" && next.Scheme != "https") ||
                    (next.Scheme == "http" && !next.IdnHost.Equals(uri.IdnHost, StringComparison.OrdinalIgnoreCase)))
                    throw new IOException("Redirecionamento de LCR fora da política de transporte.");
                uri = next;
                continue;
            }
            if (response.StatusCode != HttpStatusCode.OK)
                throw new IOException($"LCR indisponível (HTTP {(int)response.StatusCode}).");
            if (response.Content.Headers.ContentLength > MaximumBytes)
                throw new IOException("LCR excede o limite de tamanho.");

            using var output = new MemoryStream();
            using var stream = await response.Content.ReadAsStreamAsync(deadline.Token);
            var buffer = ArrayPool<byte>.Shared.Rent(8192);
            try
            {
                int count;
                while ((count = await stream.ReadAsync(buffer.AsMemory(), deadline.Token)) != 0)
                {
                    if (output.Length + count > MaximumBytes)
                        throw new IOException("LCR excede o limite de tamanho.");
                    output.Write(buffer, 0, count);
                }
                return output.ToArray();
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }
        throw new IOException("Redirecionamentos excessivos na consulta de LCR.");
    }

    internal static bool IsEligible(Uri uri) => uri.IsAbsoluteUri &&
        uri.Scheme is "https" or "http" && uri.IsDefaultPort &&
        uri.HostNameType == UriHostNameType.Dns && uri.IdnHost.Contains('.') &&
        uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0;

    private static async ValueTask<Stream> ConnectPublicAsync(SocketsHttpConnectionContext context, CancellationToken token)
    {
        var endpoint = context.DnsEndPoint;
        var addresses = await Dns.GetHostAddressesAsync(endpoint.Host, token);
        foreach (var address in addresses.Where(IsPublic))
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, endpoint.Port), token);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (SocketException)
            {
                socket.Dispose();
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }
        throw new IOException("O servidor público da LCR não está acessível.");
    }

    private static bool IsPublic(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        var octets = address.GetAddressBytes();
        if (octets.Length == 16)
        {
            // Global unicast. Exclude documentation, special-use, translation and 6to4 ranges.
            return (octets[0] & 0xe0) == 0x20 &&
                !(octets[0] == 0x20 && octets[1] == 0x01 && (octets[2] < 2 ||
                    (octets[2] == 0x0d && octets[3] == 0xb8))) &&
                !(octets[0] == 0x20 && octets[1] == 0x02) &&
                !(octets[0] == 0x3f && octets[1] == 0xff);
        }
        return octets[0] is > 0 and < 224 and not (10 or 127) &&
            !(octets[0] == 100 && octets[1] is >= 64 and <= 127) &&
            !(octets[0] == 169 && octets[1] == 254) &&
            !(octets[0] == 172 && octets[1] is >= 16 and <= 31) &&
            !(octets[0] == 192 && (octets[1] == 168 || (octets[1] == 0 && octets[2] is 0 or 2))) &&
            !(octets[0] == 198 && (octets[1] is 18 or 19 || (octets[1] == 51 && octets[2] == 100))) &&
            !(octets[0] == 203 && octets[1] == 0 && octets[2] == 113);
    }

    public void Dispose() => client.Dispose();
}
