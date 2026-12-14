using CityPulse.Contracts;
using CityPulse.Core;
using Microsoft.AspNetCore.SignalR;

namespace CityPulse.Web;

// Episode 7: the hub. Browsers only listen, so it needs no methods at all.
public sealed class CityHub : Hub;

// Used when the pipeline runs inside the web app (on the laptop).
public sealed class HubRealtime(IHubContext<CityHub> hub) : IRealtime
{
    public Task StateChangedAsync(IReadOnlyList<DeviceState> states, CancellationToken ct = default) =>
        states.Count == 0 ? Task.CompletedTask : hub.Clients.All.SendAsync(LiveHub.StateChanged, states, ct);

    public Task AlertAsync(CityAlert alert, CancellationToken ct = default) =>
        hub.Clients.All.SendAsync(LiveHub.AlertRaised, alert, ct);
}
