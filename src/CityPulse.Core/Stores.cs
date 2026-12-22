using CityPulse.Contracts;

namespace CityPulse.Core;

// The pipeline only talks to these interfaces. Each has a laptop version (SQLite, logs)
// and an Azure version (Cosmos DB, Azure Data Explorer, SignalR Service, Event Grid).

/// Episode 6: the latest state of every device, and recent alerts.
public interface IStateStore
{
    Task<DeviceState?> GetAsync(string deviceId, CancellationToken ct = default);
    Task<IReadOnlyList<DeviceState>> GetAllAsync(CancellationToken ct = default);
    Task UpsertAsync(DeviceState state, CancellationToken ct = default);
    Task AddAlertAsync(CityAlert alert, CancellationToken ct = default);
    Task<IReadOnlyList<CityAlert>> RecentAlertsAsync(int count, CancellationToken ct = default);
}

/// Episodes 9-11: every reading ever, for charts and anomaly detection.
public interface IHistoryStore
{
    Task AppendAsync(IReadOnlyList<SensorReading> readings, CancellationToken ct = default);
    Task<IReadOnlyList<HistoryPoint>> QueryAsync(string deviceId, int hours, CancellationToken ct = default);
}

/// Episode 7: push changes to every open dashboard.
public interface IRealtime
{
    Task StateChangedAsync(IReadOnlyList<DeviceState> states, CancellationToken ct = default);
    Task AlertAsync(CityAlert alert, CancellationToken ct = default);
}

/// Episode 13: tell the rest of the world (Event Grid).
public interface IAlertPublisher
{
    Task PublishAsync(CityAlert alert, CancellationToken ct = default);
}

/// In Azure without the optional Data Explorer cluster (Episode 9) there is no shared place for history:
/// a SQLite file would live inside one Function instance, in a read-only folder. So we keep none, on purpose.
public sealed class NoHistory : IHistoryStore
{
    public Task AppendAsync(IReadOnlyList<SensorReading> readings, CancellationToken ct = default) => Task.CompletedTask;
    public Task<IReadOnlyList<HistoryPoint>> QueryAsync(string deviceId, int hours, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<HistoryPoint>>([]);
}

public sealed class NoRealtime : IRealtime
{
    public Task StateChangedAsync(IReadOnlyList<DeviceState> states, CancellationToken ct = default) => Task.CompletedTask;
    public Task AlertAsync(CityAlert alert, CancellationToken ct = default) => Task.CompletedTask;
}
