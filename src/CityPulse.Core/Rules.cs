using CityPulse.Contracts;

namespace CityPulse.Core;

// Episode 5: the rules engine. Plain C#, no Stream Analytics (it has no free tier).
//
//  - a 5-minute moving average smooths out single noisy readings
//  - Warning when the AVERAGE crosses the line, Critical when a single VALUE does
//  - we only raise an alert when the level CHANGES, so one jam doesn't send 50 alerts
//  - and a band around each line (hysteresis) stops values near the line from flapping
public static class Rules
{
    public sealed record Thresholds(double Warning, double Critical);

    public static Thresholds For(SensorKind kind) => kind switch
    {
        SensorKind.Traffic => new(60, 90),   // vehicles per minute through the junction
        SensorKind.Air => new(60, 90),       // PM2.5: India's "poor" band starts at 91
        _ => new(85, 97),                    // parking: % of spaces taken
    };

    const double WindowSeconds = 300;
    const double Band = 0.10;

    public static (DeviceState State, CityAlert? Alert) Evaluate(DeviceInfo device, DeviceState? previous, SensorReading r)
    {
        // Exponential moving average: no list of old readings to store, and it
        // copes with uneven gaps between messages (the device interval can change).
        double avg;
        if (previous is null) avg = r.Value;
        else
        {
            var dt = Math.Max(0, (r.Timestamp - previous.LastSeen).TotalSeconds);
            var weight = 1 - Math.Exp(-dt / WindowSeconds);
            avg = previous.Average5m + (r.Value - previous.Average5m) * weight;
        }

        // Hysteresis: once a sensor is in a state, it has to come back 10% past the line to leave it.
        // Without this, a value hovering around 90 would flip Warning/Critical on every reading.
        var t = For(device.Kind);
        var was = previous?.Level ?? AlertLevel.Ok;
        var level =
            r.Value >= t.Critical || (was == AlertLevel.Critical && r.Value >= t.Critical * (1 - Band)) ? AlertLevel.Critical
          : avg >= t.Warning || (was != AlertLevel.Ok && avg >= t.Warning * (1 - Band)) ? AlertLevel.Warning
          : AlertLevel.Ok;

        var state = new DeviceState(device.DeviceId, device.Kind, device.Name, device.Lat, device.Lon,
            Math.Round(r.Value, 1), Math.Round(avg, 1), level, r.Timestamp);

        CityAlert? alert = level == was ? null : new CityAlert(
            device.DeviceId, device.Name, device.Kind, level, state.Value,
            Describe(device, level, state), r.Timestamp);

        return (state, alert);
    }

    static string Describe(DeviceInfo d, AlertLevel level, DeviceState s) => level switch
    {
        AlertLevel.Ok => $"{d.Name} is back to normal ({s.Value} {Units.For(d.Kind)}).",
        AlertLevel.Warning => d.Kind switch
        {
            SensorKind.Traffic => $"Heavy traffic at {d.Name}: {s.Average5m} vehicles/min on average.",
            SensorKind.Air => $"Air quality falling at {d.Name}: PM2.5 {s.Average5m}.",
            _ => $"{d.Name} parking is filling up: {s.Value}% full.",
        },
        _ => d.Kind switch
        {
            SensorKind.Traffic => $"Gridlock at {d.Name}: {s.Value} vehicles/min.",
            SensorKind.Air => $"Unhealthy air at {d.Name}: PM2.5 {s.Value}.",
            _ => $"{d.Name} parking is full.",
        },
    };

    // Episode 4: never trust input, even from your own devices.
    public static string? Validate(SensorReading r, DateTimeOffset now)
    {
        if (CityMap.Find(r.DeviceId) is not { } d) return "unknown device";
        if (d.Kind != r.Kind) return "wrong sensor kind";
        if (double.IsNaN(r.Value) || r.Value < 0 || r.Value > 1000) return "value out of range";
        if (r.Timestamp > now.AddMinutes(5)) return "timestamp in the future";
        if (r.Timestamp < now.AddDays(-1)) return "timestamp too old";
        return null;
    }
}
