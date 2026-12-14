using System.Net.Http.Json;
using System.Text.Json;
using Azure.Messaging.EventGrid;
using CityPulse.Contracts;
using CityPulse.Core;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace CityPulse.Processing;

public sealed class Functions(Pipeline pipeline, IHttpClientFactory http, IConfiguration cfg, ILogger<Functions> log)
{
    static readonly JsonSerializerOptions json = new(JsonSerializerDefaults.Web);

    // Episode 4: IoT Hub has a built-in endpoint that speaks the Event Hubs protocol,
    // so the ordinary Event Hubs trigger can read it. Messages arrive in batches.
    // If this function throws, the batch is NOT checkpointed and will be read again,
    // so the pipeline must be safe to run twice on the same data (it skips readings it has seen).
    [Function(nameof(IngestFromIoTHub))]
    public async Task IngestFromIoTHub(
        [EventHubTrigger("%IoTHubEventHubName%", Connection = "IoTHubEvents", IsBatched = true)] string[] messages,
        CancellationToken ct)
    {
        var batch = new List<SensorReading>(messages.Length);
        foreach (var m in messages)
        {
            try
            {
                if (JsonSerializer.Deserialize<SensorReading>(m, json) is { } r) batch.Add(r);
            }
            catch (JsonException e)
            {
                log.LogWarning("Skipped a message that isn't a reading: {Error}", e.Message);   // poison message: log and move on
            }
        }
        var accepted = await pipeline.ProcessAsync(batch, ct);
        log.LogInformation("Processed {Accepted}/{Total} readings", accepted, messages.Length);
    }

    // Episode 13: one subscriber to our Event Grid topic. Posts critical alerts to a chat webhook
    // (Teams, Slack or Discord incoming-webhook URL in Alerts:WebhookUrl), or just logs them.
    [Function(nameof(OnCityAlert))]
    public async Task OnCityAlert([EventGridTrigger] EventGridEvent e, CancellationToken ct)
    {
        var alert = e.Data.ToObjectFromJson<CityAlert>(json);
        if (alert is null) return;

        var webhook = cfg["Alerts:WebhookUrl"];
        if (string.IsNullOrEmpty(webhook) || alert.Level != AlertLevel.Critical)
        {
            log.LogInformation("Alert event {Type}: {Message}", e.EventType, alert.Message);
            return;
        }
        var res = await http.CreateClient().PostAsJsonAsync(webhook, new { text = $"🚨 CityPulse: {alert.Message}", content = $"🚨 CityPulse: {alert.Message}" }, ct);
        log.LogInformation("Posted alert to webhook: {Status}", res.StatusCode);
    }
}
