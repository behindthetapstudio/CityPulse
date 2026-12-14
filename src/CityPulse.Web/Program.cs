using Azure.Core;
using Azure.Identity;
using Azure.Monitor.OpenTelemetry.AspNetCore;
using CityPulse.Contracts;
using CityPulse.Core;
using CityPulse.Web;
using CityPulse.Web.Components;
using Microsoft.Azure.SignalR;

var builder = WebApplication.CreateBuilder(args);
var cfg = builder.Configuration;

// Episode 16: traces, logs and metrics to Application Insights.
if (!string.IsNullOrEmpty(cfg["APPLICATIONINSIGHTS_CONNECTION_STRING"]))
    builder.Services.AddOpenTelemetry().UseAzureMonitor();

builder.Services.AddCityPulseCore(cfg);
builder.Services.AddRazorComponents();   // static server rendering: live updates come from SignalR, not Blazor circuits

// Episode 7: on the laptop the hub runs in this process. In Azure the same hub is backed by
// Azure SignalR Service, which holds every browser connection for us.
var signalR = builder.Services.AddSignalR();
if (cfg["SignalR:Endpoint"] is { Length: > 0 } signalREndpoint)
{
    var credential = new DefaultAzureCredential(new DefaultAzureCredentialOptions { ManagedIdentityClientId = cfg["AZURE_CLIENT_ID"] });
    signalR.AddAzureSignalR(o => o.Endpoints = [new ServiceEndpoint(new Uri(signalREndpoint), credential)]);
}
builder.Services.AddSingleton<IRealtime, HubRealtime>();

// Episode 12: device twins and direct methods need IoT Hub; the laptop keeps settings in memory.
if (cfg["IoTHub:HostName"] is { Length: > 0 }) builder.Services.AddSingleton<IDeviceControl, IoTHubDeviceControl>();
else builder.Services.AddSingleton<IDeviceControl, LocalDeviceControl>();

var app = builder.Build();
await app.Services.EnsureLocalDatabasesAsync();

if (!app.Environment.IsDevelopment()) app.UseExceptionHandler("/error");
app.UseStaticFiles();
app.UseAntiforgery();

app.MapRazorComponents<App>();
app.MapHub<CityHub>("/hubs/city");

var api = app.MapGroup("/api");
api.MapGet("/states", (IStateStore s, CancellationToken ct) => s.GetAllAsync(ct));
api.MapGet("/alerts", (IStateStore s, CancellationToken ct) => s.RecentAlertsAsync(20, ct));
api.MapGet("/history/{deviceId}", (string deviceId, int? hours, IHistoryStore h, CancellationToken ct) =>
    h.QueryAsync(deviceId, Math.Clamp(hours ?? 6, 1, 72), ct));

// Episode 2: on the laptop the simulator posts here, standing in for IoT Hub.
// In Azure this endpoint doesn't exist: devices talk to IoT Hub, never to our web app.
if (cfg["IoTHub:HostName"] is not { Length: > 0 })
{
    api.MapPost("/ingest", async (SensorReading[] batch, Pipeline pipeline, CancellationToken ct) =>
        Results.Ok(new { accepted = await pipeline.ProcessAsync(batch, ct) }));
    api.MapGet("/devices/{deviceId}/settings", (string deviceId, IDeviceControl d, CancellationToken ct) => d.GetAsync(deviceId, ct));
}

// Episode 8: the map. Azure Maps if configured, OpenStreetMap tiles on the laptop.
app.MapGet("/maps/config", () => Results.Ok(new
{
    provider = string.IsNullOrEmpty(cfg["Maps:ClientId"]) ? "osm" : "azure",
    clientId = cfg["Maps:ClientId"],
}));
// The browser never gets a key: we hand it a short-lived Entra token for Azure Maps,
// issued to our managed identity (role: Azure Maps Data Reader).
app.MapGet("/maps/token", async (TokenCredential credential, CancellationToken ct) =>
{
    var token = await credential.GetTokenAsync(new TokenRequestContext(["https://atlas.microsoft.com/.default"]), ct);
    return Results.Text(token.Token);
});

app.Run();
