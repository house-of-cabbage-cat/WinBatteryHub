using WinBatteryHub.Models;

namespace WinBatteryHub.Services
{
    public interface IHardwareBatteryProvider : IDisposable
    {
        string ProviderName { get; }
        Task<List<DeviceBatteryInfo>> PollDevicesAsync();
    }

    public interface IRealtimeBatteryProvider : IHardwareBatteryProvider
    {
        event EventHandler<DeviceBatteryInfo>? DeviceBatteryUpdated;
    }
}
