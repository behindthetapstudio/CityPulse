using Azure.Core.Serialization;
using Azure.Messaging.EventGrid;
using System.Text.Json;
using CityPulse.Contracts;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Azure.SignalR;
using Microsoft.Azure.SignalR.Management;
using Microsoft.Extensions.Logging;

namespace CityPulse.Core;

// Episode 7: Azure Functions has no SignalR hub of its own, so it asks Azure SignalR Service
// to send the message. Every browser connected to the same hub ("cityhub") receives it.
public sealed class SignalRServiceRealtime(Uri endpoint, Azure.Core.TokenCredential credential, ILoggerFactory logs) : IRealtime, IAsyncDisposable
{
    readonly Lazy<Task<ServiceHubContext>> hub = new(async () =>
    {
        var manager = new ServiceManagerBuilder()
            .WithOptions(o =>
            {
                o.ServiceEndpoints = [new ServiceEndpoint(endpoint, credential)];
                // Same JSON as ASP.NET Core SignalR on the laptop: camelCase, string enums from the [JsonConverter] attributes.
                // The SDK's default (Newtonsoft, PascalCase, numeric enums) reached the browser, which ignored it.
                o.UseJsonObjectSerializer(new JsonObjectSerializer(new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            })
            .WithLoggerFactory(logs)
            .BuildServiceManager();
        return await manager.CreateHubContextAsync(LiveHub.Name, default);
    });

    public async Task StateChangedAsync(IReadOnlyList<DeviceState> states, CancellationToken ct = default)
    {
        if (states.Count == 0) return;
        var h = await hub.Value;
        await h.Clients.All.SendAsync(LiveHub.StateChanged, states, ct);
    }

    public async Task AlertAsync(CityAlert alert, CancellationToken ct = default) =>
        await (await hub.Value).Clients.All.SendAsync(LiveHub.AlertRaised, alert, ct);

    public async ValueTask DisposeAsync()
    {
        if (hub.IsValueCreated) await (await hub.Value).DisposeAsync();
    }
}

// Episode 13: publish each alert as an event. Anyone can subscribe: a Function that
// posts to Teams, a Logic App that sends an email, a second team's system... CityPulse
// doesn't need to know who is listening.
public sealed class EventGridAlertPublisher(Uri topicEndpoint, Azure.Core.TokenCredential credential) : IAlertPublisher
{
    readonly EventGridPublisherClient client = new(topicEndpoint, credential);

    public Task PublishAsync(CityAlert alert, CancellationToken ct = default) =>
        client.SendEventAsync(new EventGridEvent(
            subject: $"devices/{alert.DeviceId}",
            eventType: $"CityPulse.Alert.{alert.Level}",
            dataVersion: "1.0",
            data: alert), ct);
}

public sealed class LogAlertPublisher(ILogger<LogAlertPublisher> log) : IAlertPublisher
{
    public Task PublishAsync(CityAlert alert, CancellationToken ct = default)
    {
        log.LogInformation("(no Event Grid topic configured) would publish: {Message}", alert.Message);
        return Task.CompletedTask;
    }
}
