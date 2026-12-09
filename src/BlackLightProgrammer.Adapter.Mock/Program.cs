using System.Text;
using BlackLightProgrammer.Core.Rpc;

namespace BlackLightProgrammer.Adapter.Mock;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        using var protocolReader = new StreamReader(
            Console.OpenStandardInput(),
            utf8NoBom,
            detectEncodingFromByteOrderMarks: false);
        using var protocolWriter = new StreamWriter(
            Console.OpenStandardOutput(),
            utf8NoBom)
        {
            AutoFlush = true
        };

        // Isolate Console.Out so any stray writes go to stderr and never corrupt BLP-RPC stdout framing.
        Console.SetOut(Console.Error);

        var channel = new JsonRpcLineChannel(protocolReader, protocolWriter);
        var server = new MockAdapterServer(channel);
        await server.RunAsync();
        return 0;
    }
}
