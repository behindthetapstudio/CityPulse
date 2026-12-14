using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Azure.Identity;
using CityPulse.Contracts;
using CityPulse.Core;
using Microsoft.Azure.Devices.Client;
using Microsoft.Azure.Devices.Shared;
using DeviceRegistry = Microsoft.Azure.Devices.RegistryManager;

// Episode 2: ten pretend sensors. Real ones would be small boards on a pole; the code they run
// looks just like this: read a value, send it, sleep, repeat.
//
//   dotnet run                         → posts to the local web app (http://localhost:5400)
//   IoTHub__HostName=<hub>.azure-devices.net dotnet run   → real IoT Hub over MQTT

var hubHost = Environment.GetEnvironmentVariable("IoTHub__HostName");
var ingestUrl = Environment.GetEnvironmentVariable("Ingest__Url") ?? "http://localhost:5400";
var speedUp = double.TryParse(Environment.GetEnvironmentVariable("SIM_SPEEDUP"), out var s) ? s : 1;   // demo: 10 = ten times faster
var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };

Console.WriteLine($"CityPulse simulator: {CityMap.Devices.Count} sensors → {(hubHost is null ? ingestUrl : hubHost)}" +
                  (speedUp != 1 ? $" (×{speedUp} speed)" : ""));

// Optional: --backfill 24  → send the last 24 hours of readings (one per 5 minutes) so the
// history charts have something to show on day one. Local mode only; then keeps running.
var bf = Array.IndexOf(args, "--backfill");
if (bf >= 0 && hubHost is null)
{
    var hours = bf + 1 < args.Length && int.TryParse(args[bf + 1], out var h) ? h : 24;
    using var http = new HttpClient { BaseAddress = new Uri(ingestUrl) };
    var start = DateTimeOffset.UtcNow.AddHours(-hours);
    foreach (var d in CityMap.Devices)
    {
        var model = new SensorModel(d);
        var batch = new List<SensorReading>();
        for (var t = start; t < DateTimeOffset.UtcNow.AddMinutes(-5); t = t.AddMinutes(5)) batch.Add(model.Next(t));
        foreach (var chunk in batch.Chunk(100)) (await http.PostAsJsonAsync("/api/ingest", chunk, json)).EnsureSuccessStatusCode();
        Console.WriteLine($"{d.DeviceId,-22} backfilled {batch.Count} readings");
    }
}

var tasks = CityMap.Devices.Select(d => hubHost is null
    ? RunLocalAsync(d, stop.Token)
    : RunIoTHubAsync(d, hubHost, stop.Token));
await Task.WhenAll(tasks);

// ───────────────────────── laptop: HTTP to the web app ─────────────────────────
async Task RunLocalAsync(DeviceInfo d, CancellationToken ct)
{
    using var http = new HttpClient { BaseAddress = new Uri(ingestUrl) };
    var sensor = new SensorModel(d);
    var interval = 120;
    var nextSettingsCheck = DateTime.MinValue;
    await Task.Delay(Random.Shared.Next(0, 3000), ct);   // don't all fire at the same instant

    while (!ct.IsCancellationRequested)
    {
        if (DateTime.UtcNow > nextSettingsCheck)   // stand-in for a device twin: poll for settings
        {
            try { interval = (await http.GetFromJsonAsync<DeviceSettings>($"/api/devices/{d.DeviceId}/settings", json, ct))!.IntervalSeconds; } catch { }
            nextSettingsCheck = DateTime.UtcNow.AddSeconds(20);
        }
        var reading = sensor.Next();
        try
        {
            var res = await http.PostAsJsonAsync("/api/ingest", new[] { reading }, json, ct);
            Console.WriteLine($"{d.DeviceId,-22} {reading.Value,6:0.0} {Units.For(d.Kind),-14} → {(int)res.StatusCode}");
        }
        catch (HttpRequestException e) { Console.WriteLine($"{d.DeviceId}: web app not reachable ({e.Message}), retrying"); }
        await Sleep(interval, ct);
    }
}

// ───────────────────────── Azure: IoT Hub over MQTT ─────────────────────────
async Task RunIoTHubAsync(DeviceInfo d, string host, CancellationToken ct)
{
    // Episode 3: each sensor needs its own identity in IoT Hub. We register it here using our
    // managed identity (role: IoT Hub Data Contributor), then connect AS the device with its key.
    // A real fleet would use the Device Provisioning Service and X.509 certificates instead.
    var credential = new DefaultAzureCredential(new DefaultAzureCredentialOptions
    {
        ManagedIdentityClientId = Environment.GetEnvironmentVariable("AZURE_CLIENT_ID"),
    });
    using var registry = DeviceRegistry.Create(host, credential);
    var device = await registry.GetDeviceAsync(d.DeviceId, ct)
                 ?? await registry.AddDeviceAsync(new Microsoft.Azure.Devices.Device(d.DeviceId), ct);
    var key = device.Authentication.SymmetricKey.PrimaryKey;

    using var client = DeviceClient.Create(host,
        new DeviceAuthenticationWithRegistrySymmetricKey(d.DeviceId, key), TransportType.Mqtt);
    await client.OpenAsync(ct);

    var interval = 120;
    var started = DateTimeOffset.UtcNow;

    // Episode 12: device twin. Read the desired interval at start-up, then listen for changes.
    var twin = await client.GetTwinAsync(ct);
    if (twin.Properties.Desired.Contains("intervalSeconds")) interval = (int)twin.Properties.Desired["intervalSeconds"];
    await Report();
    await client.SetDesiredPropertyUpdateCallbackAsync(async (desired, _) =>
    {
        if (desired.Contains("intervalSeconds")) interval = Math.Clamp((int)desired["intervalSeconds"], 10, 3600);
        Console.WriteLine($"{d.DeviceId}: cloud asked for every {interval}s");
        await Report();
    }, null, ct);

    // Episode 12: direct method. The cloud calls "ping" and waits for our answer.
    await client.SetMethodHandlerAsync("ping", (req, _) =>
    {
        var body = JsonSerializer.Serialize(new { ok = true, intervalSeconds = interval, upSeconds = (int)(DateTimeOffset.UtcNow - started).TotalSeconds });
        return Task.FromResult(new MethodResponse(Encoding.UTF8.GetBytes(body), 200));
    }, null, ct);

    var sensor = new SensorModel(d);
    await Task.Delay(Random.Shared.Next(0, 5000), ct);
    while (!ct.IsCancellationRequested)
    {
        var reading = sensor.Next();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(reading, json);   // ~110 bytes: one 0.5 KB free-tier unit
        using var msg = new Message(bytes) { ContentType = "application/json", ContentEncoding = "utf-8" };
        try
        {
            await client.SendEventAsync(msg, ct);
            Console.WriteLine($"{d.DeviceId,-22} {reading.Value,6:0.0} → IoT Hub");
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Console.WriteLine($"{d.DeviceId}: send failed ({e.Message}); the SDK retries, we'll try again next tick");
        }
        await Sleep(interval, ct);
    }

    Task Report()
    {
        var reported = new TwinCollection();
        reported["intervalSeconds"] = interval;
        return client.UpdateReportedPropertiesAsync(reported, ct);
    }
}

Task Sleep(int seconds, CancellationToken ct) =>
    Task.Delay(TimeSpan.FromSeconds(seconds / speedUp), ct).ContinueWith(_ => { });

// ───────────────────────── what each sensor "measures" ─────────────────────────
sealed class SensorModel(DeviceInfo d)
{
    static readonly TimeZoneInfo India = TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata");
    readonly Random rnd = new(d.DeviceId.GetHashCode());
    readonly double scale = 0.8 + new Random(d.DeviceId.Length * 7919).NextDouble() * 0.5;   // each place is a bit different
    DateTimeOffset incidentUntil = DateTimeOffset.MinValue;
    double incident;

    public SensorReading Next() => Next(DateTimeOffset.UtcNow);

    public SensorReading Next(DateTimeOffset now)
    {
        var hour = TimeZoneInfo.ConvertTime(now, India).TimeOfDay.TotalHours;

        // Rush hours around 9:30 and 18:30 (India time).
        double rush = Bump(hour, 9.5, 1.5) + Bump(hour, 18.5, 1.8);
        double daytime = Bump(hour, 14, 5);

        // Now and then something happens: an accident, a fire, a big event. ~1% chance per reading.
        if (now > incidentUntil && rnd.NextDouble() < 0.01)
        {
            incidentUntil = now.AddMinutes(10 + rnd.Next(20));
            incident = 30 + rnd.NextDouble() * 40;
        }
        var extra = now < incidentUntil ? incident : 0;

        var value = d.Kind switch
        {
            SensorKind.Traffic => (18 + 55 * rush) * scale + extra + Noise(4),
            SensorKind.Air => (28 + 35 * rush + 10 * daytime) * scale + extra + Noise(5),
            _ => Math.Min(100, (15 + 75 * daytime) * scale + extra / 2 + Noise(3)),
        };
        return new SensorReading(d.DeviceId, d.Kind, Math.Round(Math.Max(0, value), 1), now);
    }

    static double Bump(double x, double center, double width) => Math.Exp(-Math.Pow((x - center) / width, 2));
    double Noise(double size) => (rnd.NextDouble() * 2 - 1) * size;
}
