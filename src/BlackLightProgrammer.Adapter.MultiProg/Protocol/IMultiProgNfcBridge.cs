using BlackLightProgrammer.Core.Models;

namespace BlackLightProgrammer.Adapter.MultiProg.Protocol;

public sealed record MultiProgNfcTagInfo(string Uid, int MemorySize, int IcRef);

public interface IMultiProgNfcBridge : IDisposable
{
    IReadOnlyList<DevicePortInfo> DiscoverReaders();
    void VerifyAndConfigureReader(string portId, Action<string>? log = null);
    void OpenTagSession(string portId, Action<string>? log = null);
    void CloseTagSession();
    void SetChipEndSpace(int nfcChipSpace);
    MultiProgNfcTagInfo GetTagSystemInfo();
    byte[] ReadBytes(uint address, uint length);
    void WriteBytes(uint address, byte[] data);
}
