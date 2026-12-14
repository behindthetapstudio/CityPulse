using CityPulse.Contracts;
using Microsoft.EntityFrameworkCore;

namespace CityPulse.Core;

// Episode 6: one DbContext, two homes. SQLite on the laptop, Cosmos DB in Azure.
// Only the provider changes (see CoreSetup); every query below stays the same.

public sealed class DeviceRow
{
    public string Id { get; set; } = "";
    public SensorKind Kind { get; set; }
    public string Name { get; set; } = "";
    public double Lat { get; set; }
    public double Lon { get; set; }
    public double Value { get; set; }
    public double Average5m { get; set; }
    public AlertLevel Level { get; set; }
    public DateTimeOffset LastSeen { get; set; }
}

public sealed class AlertRow
{
    public string Id { get; set; } = Guid.NewGuid().ToString("n");
    public string DeviceId { get; set; } = "";
    public string Name { get; set; } = "";
    public SensorKind Kind { get; set; }
    public AlertLevel Level { get; set; }
    public double Value { get; set; }
    public string Message { get; set; } = "";
    public DateTimeOffset At { get; set; }
}

public sealed class StateDb(DbContextOptions<StateDb> options) : DbContext(options)
{
    public DbSet<DeviceRow> Devices => Set<DeviceRow>();
    public DbSet<AlertRow> Alerts => Set<AlertRow>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<DeviceRow>().Property(d => d.Kind).HasConversion<string>();
        b.Entity<DeviceRow>().Property(d => d.Level).HasConversion<string>();
        b.Entity<AlertRow>().Property(a => a.Kind).HasConversion<string>();
        b.Entity<AlertRow>().Property(a => a.Level).HasConversion<string>();

        if (Database.IsCosmos())
        {
            // Devices: point reads by id. Alerts: one partition per device, and Cosmos
            // deletes them by itself after a day (time to live), so the container never grows.
            b.Entity<DeviceRow>().ToContainer("devices").HasPartitionKey(d => d.Id);
            b.Entity<AlertRow>().ToContainer("alerts").HasPartitionKey(a => a.DeviceId).HasDefaultTimeToLive(86_400);
        }
        else
        {
            b.Entity<AlertRow>().HasIndex(a => a.At);
        }
    }
}

public sealed class EfStateStore(StateDb db) : IStateStore
{
    public async Task<DeviceState?> GetAsync(string deviceId, CancellationToken ct = default)
    {
        var row = await db.Devices.FindAsync([deviceId], ct);
        return row is null ? null : ToState(row);
    }

    public async Task<IReadOnlyList<DeviceState>> GetAllAsync(CancellationToken ct = default) =>
        (await db.Devices.AsNoTracking().ToListAsync(ct)).Select(ToState).OrderBy(s => s.Kind).ThenBy(s => s.Name).ToList();

    public async Task UpsertAsync(DeviceState s, CancellationToken ct = default)
    {
        var row = await db.Devices.FindAsync([s.DeviceId], ct);
        if (row is null) db.Devices.Add(row = new DeviceRow { Id = s.DeviceId });
        row.Kind = s.Kind; row.Name = s.Name; row.Lat = s.Lat; row.Lon = s.Lon;
        row.Value = s.Value; row.Average5m = s.Average5m; row.Level = s.Level; row.LastSeen = s.LastSeen;
        await db.SaveChangesAsync(ct);
    }

    public async Task AddAlertAsync(CityAlert a, CancellationToken ct = default)
    {
        db.Alerts.Add(new AlertRow
        {
            DeviceId = a.DeviceId, Name = a.Name, Kind = a.Kind, Level = a.Level,
            Value = a.Value, Message = a.Message, At = a.At,
        });
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<CityAlert>> RecentAlertsAsync(int count, CancellationToken ct = default)
    {
        // SQLite can't ORDER BY a DateTimeOffset, so sort that one in memory (it's a small table locally).
        var rows = db.Database.IsCosmos()
            ? await db.Alerts.AsNoTracking().OrderByDescending(a => a.At).Take(count).ToListAsync(ct)
            : (await db.Alerts.AsNoTracking().ToListAsync(ct)).OrderByDescending(a => a.At).Take(count).ToList();
        return rows.Select(a => new CityAlert(a.DeviceId, a.Name, a.Kind, a.Level, a.Value, a.Message, a.At)).ToList();
    }

    static DeviceState ToState(DeviceRow r) =>
        new(r.Id, r.Kind, r.Name, r.Lat, r.Lon, r.Value, r.Average5m, r.Level, r.LastSeen);
}
