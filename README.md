# CityPulse

A live smart-city dashboard: traffic, air-quality and parking sensors stream readings through
**Azure IoT Hub**, a **Functions** pipeline applies rules and raises alerts, and a map updates in
real time over **SignalR**. History lives in **Azure Data Explorer** with KQL charts and anomaly detection.
.NET 10 on Azure, free tiers throughout.

Project 4 of the free .NET on Azure course on the Behind the Tap YouTube channel (after CloudStart,
ShopSwift and StreamForge). The sensors are simulated; no real city data is used.

```
 10 sensors ──MQTT──▶ IoT Hub (F1) ──built-in endpoint──▶ Functions: IngestFromIoTHub
 (simulator)              ▲                                   │  validate → rules → state
      ▲  twin / ping      │                                   ├──▶ Cosmos DB        (latest state, alerts)
      └───────────────────┘                                   ├──▶ Data Explorer    (history, KQL)
                    Devices page (Web)                         ├──▶ SignalR Service  ──▶ browsers (live map)
                                                               └──▶ Event Grid topic ──▶ OnCityAlert ──▶ Teams/Slack
 Browser ◀── Blazor Web (Container Apps) ◀── Azure Maps (Entra token, no keys)
```

## Run it on your laptop

Only the .NET 10 SDK is needed. SQLite stands in for Cosmos DB and Data Explorer, an in-process hub
for SignalR Service, and the simulator posts straight to the web app instead of IoT Hub.

```bash
./scripts/dev.sh                    # http://localhost:5400
SIM_SPEEDUP=20 ./scripts/dev.sh     # 20x faster sensors, for demos
```

## Run it on Azure (Episode 17)

In Azure Cloud Shell:

```bash
git clone https://github.com/behindthetapstudio/CityPulse && cd CityPulse
KUSTO=https://<your-free-cluster>.kusto.windows.net ./scripts/azure-live.sh deploy
./scripts/azure-live.sh kusto       # paste the output into your free Data Explorer cluster
./scripts/azure-live.sh functions
./scripts/azure-live.sh events
./scripts/azure-live.sh status
./scripts/azure-live.sh delete      # when you're done: removes everything
```

| Service | Tier | Free allowance |
|---|---|---|
| IoT Hub | F1 | 8,000 messages/day, 500 devices |
| Functions | Flex Consumption | monthly free grant |
| Cosmos DB | free tier | 1000 RU/s, 25 GB |
| Azure Data Explorer | free cluster | ~100 GB, no subscription needed |
| SignalR Service | Free_F1 | 20 connections, 20,000 messages/day |
| Azure Maps | Gen2 | thousands of free tile requests/month |
| Event Grid | Basic | 100,000 operations/month |
| Container Apps | Consumption | monthly free grant |
| Key Vault, Managed Identity | | a handful of operations |

## Episodes

1. CityPulse: a live city on Azure · 2. Simulated sensors · 3. IoT Hub · 4. Reading the stream with Functions ·
5. Rules and alerts in plain C# · 6. Device state in Cosmos DB · 7. Real-time with SignalR Service ·
8. Azure Maps without keys · 9. History in Azure Data Explorer · 10. KQL time series ·
11. Anomaly detection · 12. Device twins and direct methods · 13. Alerts with Event Grid ·
14. Hosting on Container Apps · 15. Secrets, identity and deploys · 16. Monitoring and the free-tier budget ·
17. The full run on Azure, then delete everything
