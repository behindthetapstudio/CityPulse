using System.Collections.Concurrent;
using CityPulse.Contracts;
using CityPulse.Core;
using Microsoft.Azure.Devices;
using Microsoft.Azure.Devices.Shared;

namespace CityPulse.Web;

// Episode 12: talking BACK to devices.
//  - Device twin "desired" properties: settings the device picks up whenever it's online.
//  - Direct methods: call a function on the device right now, and get an answer (or a timeout).
public interface IDeviceControl
{
    Task<DeviceSettings> GetAsync(string deviceId, CancellationToken ct = default);
    Task SetIntervalAsync(string deviceId, int seconds, CancellationToken ct = default);
    Task<string> PingAsync(string deviceId, CancellationToken ct = default);
}

public static class Intervals
{
    public const int Default = 120;
    public static readonly int[] Choices = [30, 60, 120, 300, 600];
}

public sealed class LocalDeviceControl(IServiceScopeFactory scopes) : IDeviceControl
{
    readonly ConcurrentDictionary<string, int> intervals = new();

    public Task<DeviceSettings> GetAsync(string deviceId, CancellationToken ct = default) =>
        Task.FromResult(new DeviceSettings(intervals.GetValueOrDefault(deviceId, Intervals.Default)));

    public Task SetIntervalAsync(string deviceId, int seconds, CancellationToken ct = default)
    {
        intervals[deviceId] = seconds;   // the simulator polls /api/devices/{id}/settings
        return Task.CompletedTask;
    }

    public async Task<string> PingAsync(string deviceId, CancellationToken ct = default)
    {
        using var scope = scopes.CreateScope();   // the state store is per-request; we're a singleton
        var s = await scope.ServiceProvider.GetRequiredService<IStateStore>().GetAsync(deviceId, ct);
        return s is null ? "No data yet." : $"Last message {(DateTimeOffset.UtcNow - s.LastSeen).TotalSeconds:0}s ago. (Direct methods need IoT Hub.)";
    }
}

public sealed class IoTHubDeviceControl : IDeviceControl
{
    readonly RegistryManager registry;
    readonly ServiceClient service;

    public IoTHubDeviceControl(IConfiguration cfg, Azure.Core.TokenCredential credential)
    {
        // No connection string: our managed identity has the "IoT Hub Data Contributor" role.
        var host = cfg["IoTHub:HostName"]!;
        registry = RegistryManager.Create(host, credential);
        service = ServiceClient.Create(host, credential);
    }

    public async Task<DeviceSettings> GetAsync(string deviceId, CancellationToken ct = default)
    {
        var twin = await registry.GetTwinAsync(deviceId, ct);
        if (twin is null) return new DeviceSettings(Intervals.Default);
        // "reported" is what the device says it is using; fall back to what we asked for.
        if (twin.Properties.Reported.Contains("intervalSeconds")) return new DeviceSettings((int)twin.Properties.Reported["intervalSeconds"]);
        if (twin.Properties.Desired.Contains("intervalSeconds")) return new DeviceSettings((int)twin.Properties.Desired["intervalSeconds"]);
        return new DeviceSettings(Intervals.Default);
    }

    public async Task SetIntervalAsync(string deviceId, int seconds, CancellationToken ct = default)
    {
        var patch = new Twin();
        patch.Properties.Desired["intervalSeconds"] = seconds;
        await registry.UpdateTwinAsync(deviceId, patch, "*", ct);
    }

    public async Task<string> PingAsync(string deviceId, CancellationToken ct = default)
    {
        try
        {
            var method = new CloudToDeviceMethod("ping") { ResponseTimeout = TimeSpan.FromSeconds(10) };
            var result = await service.InvokeDeviceMethodAsync(deviceId, method, ct);
            return $"{result.Status}: {result.GetPayloadAsJson()}";
        }
        catch (Exception e) when (e is Microsoft.Azure.Devices.Common.Exceptions.IotHubException)
        {
            return $"No answer: {e.Message}";
        }
    }
}
