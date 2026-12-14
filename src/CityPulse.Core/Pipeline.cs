using CityPulse.Contracts;
using Microsoft.Extensions.Logging;

namespace CityPulse.Core;

// Episode 4: what happens to every batch of readings, wherever it came from
// (the laptop's /ingest endpoint, or the IoT Hub trigger in Azure Functions).
public sealed class Pipeline(
    IStateStore state, IHistoryStore history, IRealtime realtime, IAlertPublisher alerts,
    TimeProvider clock, ILogger<Pipeline> log)
{
    public async Task<int> ProcessAsync(IReadOnlyList<SensorReading> batch, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow();

        // 1. Validate. A bad reading is logged and dropped, never retried forever.
        var good = new List<SensorReading>(batch.Count);
        foreach (var r in batch)
        {
            if (Rules.Validate(r, now) is { } problem) log.LogWarning("Dropped reading from {Device}: {Problem}", r.DeviceId, problem);
            else good.Add(r);
        }
        if (good.Count == 0) return 0;

        // 2. History first: if anything later fails, the raw data is already safe.
        await history.AppendAsync(good, ct);

        // 3. Rules, device by device, oldest reading first.
        var changed = new List<DeviceState>();
        foreach (var group in good.GroupBy(r => r.DeviceId))
        {
            var device = CityMap.Find(group.Key)!;
            var current = await state.GetAsync(device.DeviceId, ct);
            foreach (var r in group.OrderBy(r => r.Timestamp))
            {
                if (current is not null && r.Timestamp <= current.LastSeen) continue;   // duplicate or late: already counted
                var (next, alert) = Rules.Evaluate(device, current, r);
                current = next;
                if (alert is not null)
                {
                    log.LogInformation("{Level} alert: {Message}", alert.Level, alert.Message);
                    await state.AddAlertAsync(alert, ct);
                    await realtime.AlertAsync(alert, ct);
                    await alerts.PublishAsync(alert, ct);
                }
            }
            if (current is not null)
            {
                await state.UpsertAsync(current, ct);
                changed.Add(current);
            }
        }

        // 4. One push for the whole batch, not one per reading.
        await realtime.StateChangedAsync(changed, ct);
        return good.Count;
    }
}
