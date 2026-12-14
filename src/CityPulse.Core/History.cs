using System.Text;
using CityPulse.Contracts;
using Kusto.Data;
using Kusto.Data.Common;
using Kusto.Data.Net.Client;
using Kusto.Ingest;
using Microsoft.EntityFrameworkCore;

namespace CityPulse.Core;

// ───────────── On the laptop: SQLite, plus a simple anomaly check in C# ─────────────

public sealed class ReadingRow
{
    public long Id { get; set; }
    public string DeviceId { get; set; } = "";
    public double Value { get; set; }
    public long UnixMs { get; set; }   // SQLite has no real date type: store milliseconds
}

public sealed class HistoryDb(DbContextOptions<HistoryDb> options) : DbContext(options)
{
    public DbSet<ReadingRow> Readings => Set<ReadingRow>();
    protected override void OnModelCreating(ModelBuilder b) =>
        b.Entity<ReadingRow>().HasIndex(r => new { r.DeviceId, r.UnixMs });
}

public sealed class SqliteHistory(HistoryDb db) : IHistoryStore
{
    public async Task AppendAsync(IReadOnlyList<SensorReading> readings, CancellationToken ct = default)
    {
        db.Readings.AddRange(readings.Select(r => new ReadingRow
        {
            DeviceId = r.DeviceId, Value = r.Value, UnixMs = r.Timestamp.ToUnixTimeMilliseconds(),
        }));
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<HistoryPoint>> QueryAsync(string deviceId, int hours, CancellationToken ct = default)
    {
        var from = DateTimeOffset.UtcNow.AddHours(-hours).ToUnixTimeMilliseconds();
        var rows = await db.Readings.AsNoTracking()
            .Where(r => r.DeviceId == deviceId && r.UnixMs >= from)
            .OrderBy(r => r.UnixMs).ToListAsync(ct);

        // 5-minute buckets, like make-series in KQL.
        var buckets = rows.GroupBy(r => r.UnixMs / 300_000)
            .Select(g => (At: DateTimeOffset.FromUnixTimeMilliseconds(g.Key * 300_000), Value: g.Average(r => r.Value)))
            .ToList();
        return Anomalies.Flag(buckets);
    }
}

// Episode 11 (laptop version): flag a point that is more than 3 standard deviations
// away from the 12 points before it. Simple, and good enough to see the idea.
public static class Anomalies
{
    public static IReadOnlyList<HistoryPoint> Flag(IReadOnlyList<(DateTimeOffset At, double Value)> series, int window = 12, double z = 3)
    {
        var result = new List<HistoryPoint>(series.Count);
        for (var i = 0; i < series.Count; i++)
        {
            var anomaly = false;
            if (i >= window)
            {
                var prev = series.Skip(i - window).Take(window).Select(p => p.Value).ToArray();
                var mean = prev.Average();
                var sd = Math.Sqrt(prev.Sum(v => (v - mean) * (v - mean)) / prev.Length);
                anomaly = sd > 0.5 && Math.Abs(series[i].Value - mean) > z * sd;
            }
            result.Add(new HistoryPoint(series[i].At, Math.Round(series[i].Value, 1), anomaly));
        }
        return result;
    }
}

// ───────────── In Azure: Azure Data Explorer (the free cluster) ─────────────
//
// Episode 9: create the free cluster at dataexplorer.azure.com, then run scripts/kusto-setup.kql.
// Episode 10: make-series turns raw readings into an evenly spaced time series.
// Episode 11: series_decompose_anomalies finds the spikes, taking daily patterns into account.
public sealed class KustoHistory : IHistoryStore, IDisposable
{
    readonly string database;
    readonly IKustoIngestClient ingest;
    readonly ICslQueryProvider query;

    public KustoHistory(string clusterUri, string database, Azure.Core.TokenCredential credential)
    {
        this.database = database;
        var kcsb = new KustoConnectionStringBuilder(clusterUri).WithAadAzureTokenCredentialsAuthentication(credential);
        // Streaming ingestion: rows are queryable within seconds (enabled on the table by the setup script).
        ingest = KustoIngestFactory.CreateStreamingIngestClient(kcsb);
        query = KustoClientFactory.CreateCslQueryProvider(kcsb);
    }

    public async Task AppendAsync(IReadOnlyList<SensorReading> readings, CancellationToken ct = default)
    {
        // CSV in the table's column order: DeviceId, Kind, Value, Timestamp
        var csv = new StringBuilder();
        foreach (var r in readings)
            csv.Append(r.DeviceId).Append(',').Append(r.Kind).Append(',')
               .Append(r.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append(',')
               .Append(r.Timestamp.UtcDateTime.ToString("o")).Append('\n');

        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv.ToString()));
        await ingest.IngestFromStreamAsync(stream, new KustoIngestionProperties(database, "Readings") { Format = DataSourceFormat.csv });
    }

    const string SeriesQuery = """
        declare query_parameters(dev:string, hours:int);
        Readings
        | where DeviceId == dev and Timestamp > ago(1h * hours)
        | make-series Value = avg(Value) default = double(null) on Timestamp from bin(ago(1h * hours), 5m) to now() step 5m
        | extend Value = series_fill_linear(Value)
        | extend (Flag, Score, Baseline) = series_decompose_anomalies(Value, 2.5)
        | mv-expand Timestamp to typeof(datetime), Value to typeof(double), Flag to typeof(int)
        | where isnotnull(Value)
        | project Timestamp, Value, Flag
        """;

    public async Task<IReadOnlyList<HistoryPoint>> QueryAsync(string deviceId, int hours, CancellationToken ct = default)
    {
        var props = new ClientRequestProperties();
        props.SetParameter("dev", deviceId);
        props.SetParameter("hours", hours);

        using var reader = await query.ExecuteQueryAsync(database, SeriesQuery, props, ct);
        var points = new List<HistoryPoint>();
        while (reader.Read())
        {
            var at = new DateTimeOffset(DateTime.SpecifyKind(reader.GetDateTime(0), DateTimeKind.Utc));
            points.Add(new HistoryPoint(at, Math.Round(reader.GetDouble(1), 1), reader.GetInt32(2) != 0));
        }
        return points;
    }

    public void Dispose() { ingest.Dispose(); query.Dispose(); }
}
