using BlackLightProgrammer.Core.Models;

namespace BlackLightProgrammer.Adapter.Tridonic.Protocol;

internal interface ITridonicNfcBridge : IDisposable
{
    IReadOnlyList<DevicePortInfo> DiscoverReaders();
    void ConnectReader(string portId, Action<string>? log = null);
    void DisconnectReader();
    IReadOnlyList<string> InventoryTags();
    byte[] ReadBlocks(string tagUidHex, uint startBlock, uint blockCount);
    void WriteBlocks(string tagUidHex, uint startBlock, byte[] data);
    void UnlockPwm(string tagUidHex);
    void LockPwm();
    void SignalSuccess();
    void SignalError();
}
