using Microsoft.EntityFrameworkCore;

namespace AiTestLab.Infrastructure.Persistence;

/// <summary>Maps test runs and ordered measurement rows to the PostgreSQL schema.</summary>
public sealed class AiTestLabDbContext : DbContext
{
    /// <summary>Initializes the context with the supplied EF Core options.</summary>
    /// <param name="options">The options configured by the caller for this context.</param>
    public AiTestLabDbContext(DbContextOptions<AiTestLabDbContext> options)
        : base(options)
    {
    }

    internal DbSet<TestRunRow> TestRuns => Set<TestRunRow>();
    internal DbSet<MeasurementRow> Measurements => Set<MeasurementRow>();

    /// <summary>Configures the relational schema and database constraints for stored runs and readings.</summary>
    /// <param name="modelBuilder">The builder supplied by EF Core.</param>
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        var runs = modelBuilder.Entity<TestRunRow>();
        runs.ToTable("test_runs", table =>
        {
            table.HasCheckConstraint("ck_test_runs_device_id", "device_id ~ '[^[:space:]]'");
            table.HasCheckConstraint("ck_test_runs_offset", "started_at_offset_minutes BETWEEN -840 AND 840");
            table.HasCheckConstraint("ck_test_runs_utc_ticks",
                $"started_at_utc_ticks BETWEEN 0 AND {DateTime.MaxValue.Ticks}");
            // Widen before both operations. PostgreSQL may evaluate this check before the UTC bounds.
            table.HasCheckConstraint("ck_test_runs_local_ticks",
                $"started_at_utc_ticks::numeric + started_at_offset_minutes::numeric * {TimeSpan.TicksPerMinute} " +
                $"BETWEEN 0 AND {DateTime.MaxValue.Ticks}");
        });
        runs.HasKey(row => row.Id);
        runs.Property(row => row.Id).HasColumnName("id").ValueGeneratedNever();
        runs.Property(row => row.DeviceId).HasColumnName("device_id").IsRequired();
        runs.Property(row => row.StartedAtUtcTicks).HasColumnName("started_at_utc_ticks");
        runs.Property(row => row.StartedAtOffsetMinutes).HasColumnName("started_at_offset_minutes");

        var readings = modelBuilder.Entity<MeasurementRow>();
        readings.ToTable("measurements", table =>
        {
            table.HasCheckConstraint("ck_measurements_position", "position >= 0");
            table.HasCheckConstraint("ck_measurements_type", "type ~ '[^[:space:]]'");
            table.HasCheckConstraint("ck_measurements_unit", "unit ~ '[^[:space:]]'");
            table.HasCheckConstraint("ck_measurements_range", "allowed_min <= allowed_max");
            foreach (var column in new[] { "value", "allowed_min", "allowed_max" })
            {
                table.HasCheckConstraint($"ck_measurements_{column}_finite",
                    $"{column} > '-Infinity'::float8 AND {column} < 'Infinity'::float8");
            }
        });
        readings.HasKey(row => new { row.TestRunId, row.Id });
        readings.HasIndex(row => new { row.TestRunId, row.Position }).IsUnique();
        readings.HasOne<TestRunRow>().WithMany(run => run.Measurements)
            .HasForeignKey(row => row.TestRunId).OnDelete(DeleteBehavior.Restrict);
        readings.Property(row => row.TestRunId).HasColumnName("test_run_id").ValueGeneratedNever();
        readings.Property(row => row.Id).HasColumnName("id").ValueGeneratedNever();
        readings.Property(row => row.Position).HasColumnName("position").ValueGeneratedNever();
        readings.Property(row => row.Type).HasColumnName("type").IsRequired();
        readings.Property(row => row.Unit).HasColumnName("unit").IsRequired();
        readings.Property(row => row.Value).HasColumnName("value");
        readings.Property(row => row.AllowedMin).HasColumnName("allowed_min");
        readings.Property(row => row.AllowedMax).HasColumnName("allowed_max");
    }
}
