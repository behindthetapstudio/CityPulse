using CityPulse.Contracts;

namespace CityPulse.Core;

// Episode 2: our "city" — ten sensors around central Bengaluru.
// Ten devices, one message every two minutes each = 7,200 messages a day:
// just under the IoT Hub free tier's 8,000.
public static class CityMap
{
    public static readonly IReadOnlyList<DeviceInfo> Devices =
    [
        new("traffic-silkboard", SensorKind.Traffic, "Silk Board junction", 12.9177, 77.6238),
        new("traffic-hebbal",    SensorKind.Traffic, "Hebbal flyover",      13.0358, 77.5970),
        new("traffic-mgroad",    SensorKind.Traffic, "MG Road",             12.9756, 77.6066),
        new("traffic-kr-puram",  SensorKind.Traffic, "KR Puram bridge",     13.0050, 77.6960),
        new("air-peenya",        SensorKind.Air,     "Peenya industrial",   13.0329, 77.5273),
        new("air-btm",           SensorKind.Air,     "BTM Layout",          12.9166, 77.6101),
        new("air-cubbon",        SensorKind.Air,     "Cubbon Park",         12.9763, 77.5929),
        new("parking-majestic",  SensorKind.Parking, "Majestic bus stand",  12.9767, 77.5713),
        new("parking-indiranagar", SensorKind.Parking, "Indiranagar 100 ft road", 12.9719, 77.6412),
        new("parking-whitefield", SensorKind.Parking, "Whitefield tech park", 12.9698, 77.7500),
    ];

    static readonly Dictionary<string, DeviceInfo> byId = Devices.ToDictionary(d => d.DeviceId);

    public static DeviceInfo? Find(string id) => byId.GetValueOrDefault(id);

    public const int DailyMessageBudget = 8_000;   // IoT Hub F1
}
