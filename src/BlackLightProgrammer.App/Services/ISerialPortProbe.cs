using BlackLightProgrammer.Core.Models;

namespace BlackLightProgrammer.App.Services;

public interface ISerialPortProbe
{
    Task<ProgrammerHardwareKind> ProbeComPortAsync(string portName, CancellationToken ct = default);
}
