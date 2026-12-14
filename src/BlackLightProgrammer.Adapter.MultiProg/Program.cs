using System.IO;
using System.Text;
using BlackLightProgrammer.Adapter.MultiProg;
using BlackLightProgrammer.Core.Rpc;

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

// Keep BLP-RPC stdout framing clean by redirecting any stray stdout writes to stderr.
Console.SetOut(Console.Error);

var channel = new JsonRpcLineChannel(protocolReader, protocolWriter);
await using var server = new MultiProgAdapterServer(channel);
await server.RunAsync();
return 0;
