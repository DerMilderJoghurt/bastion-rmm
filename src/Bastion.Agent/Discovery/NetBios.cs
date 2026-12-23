using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Bastion.Agent.Discovery;

/// <summary>Fragt ein Gerät direkt nach seinem Computernamen (NetBIOS, UDP 137). Windows, Samba und viele NAS antworten darauf.</summary>
internal static class NetBios
{
    private const int Port = 137, FirstName = 57, EntryLength = 18, NameLength = 15;

    /// <summary>„Node Status Request“ für den Namen „*“.</summary>
    internal static readonly byte[] Query =
        [0x42, 0x52, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0x20, .. "CKAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"u8, 0, 0, 0x21, 0, 1];

    public static async Task<string?> NameAsync(IPAddress ip, TimeSpan timeout)
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        using var limit = new CancellationTokenSource(timeout);
        try
        {
            await socket.ConnectAsync(ip, Port, limit.Token);
            await socket.SendAsync(Query, limit.Token);
            var buffer = new byte[1500];
            return Parse(buffer.AsSpan(0, await socket.ReceiveAsync(buffer, limit.Token)));
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException) { return null; }
    }

    /// <summary>Der Eintrag mit Endung 0, der keine Gruppe ist, ist der Computername.</summary>
    internal static string? Parse(ReadOnlySpan<byte> reply)
    {
        if (reply.Length < FirstName || reply[0] != Query[0] || reply[1] != Query[1]) return null;
        for (int i = 0, at = FirstName; i < reply[FirstName - 1] && at + EntryLength <= reply.Length; i++, at += EntryLength)
        {
            var entry = reply.Slice(at, EntryLength);
            if (entry[NameLength] != 0 || (entry[NameLength + 1] & 0x80) != 0) continue;
            var name = Encoding.Latin1.GetString(entry[..NameLength]).TrimEnd(' ', '\0');
            return name.Length > 0 && !name.Any(char.IsControl) ? name : null;
        }
        return null;
    }
}
