using System.Text.Json.Serialization;

namespace CityPulse.Contracts;

// Episode 2: what a sensor sends. Keep it under 512 bytes: the IoT Hub free tier
// meters messages in 0.5 KB blocks, so a 600-byte message would count twice.
[JsonConverter(typeof(JsonStringEnumConverter<SensorKind>))]
public enum SensorKind { Traffic, Air, Parking }

public sealed record SensorReading(
    string DeviceId,
    SensorKind Kind,
    double Value,          // Traffic: vehicles/min · Air: PM2.5 µg/m³ · Parking: % occupied
    DateTimeOffset Timestamp);

public sealed record DeviceInfo(string DeviceId, SensorKind Kind, string Name, double Lat, double Lon);

// Episode 5: what the rules engine decides.
[JsonConverter(typeof(JsonStringEnumConverter<AlertLevel>))]
public enum AlertLevel { Ok, Warning, Critical }

public sealed record DeviceState(
    string DeviceId, SensorKind Kind, string Name, double Lat, double Lon,
    double Value, double Average5m, AlertLevel Level, DateTimeOffset LastSeen);

public sealed record CityAlert(
    string DeviceId, string Name, SensorKind Kind, AlertLevel Level,
    double Value, string Message, DateTimeOffset At);

// Episode 10: history for the charts.
public sealed record HistoryPoint(DateTimeOffset At, double Value, bool Anomaly);

// Episode 12: settings the cloud pushes to a device (device twin "desired" properties).
public sealed record DeviceSettings(int IntervalSeconds);

public static class LiveHub
{
    public const string Name = "cityhub";        // SignalR hub (same name locally and in Azure SignalR Service)
    public const string StateChanged = "state";  // payload: DeviceState
    public const string AlertRaised = "alert";   // payload: CityAlert
}

public static class Units
{
    public static string For(SensorKind k) => k switch
    {
        SensorKind.Traffic => "vehicles/min",
        SensorKind.Air => "PM2.5 µg/m³",
        _ => "% full",
    };
}
