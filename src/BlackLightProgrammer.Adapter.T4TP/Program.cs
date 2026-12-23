using System.Globalization;
using System.IO;
using System.Text;
using BlackLightProgrammer.Adapter.T4TP;
using BlackLightProgrammer.Adapter.T4TP.OnPrem;
using BlackLightProgrammer.Core.Rpc;

var runnerExitCode = T4tpAssemblyRunner.RunIfRequested(args);
if (runnerExitCode.HasValue)
{
    return runnerExitCode.Value;
}

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.InvariantCulture;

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
await using var server = new T4tpAdapterServer(channel);
await server.RunAsync();
return 0;
