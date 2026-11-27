using Ioc.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Ioc.Api.Security;

namespace Ioc.Api.Persistence;

public sealed class IocDbContext(DbContextOptions<IocDbContext> options) : IdentityDbContext<IocAccount, IdentityRole<Guid>, Guid>(options)
{
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();
    public DbSet<MediaAssetEntity> MediaAssets => Set<MediaAssetEntity>();
    public DbSet<BuildingDatasetTile> BuildingDatasetTiles => Set<BuildingDatasetTile>();
    public DbSet<StoredBuilding> StoredBuildings => Set<StoredBuilding>();
    public DbSet<VehicleEntity> Vehicles => Set<VehicleEntity>();
    public DbSet<DockEntity> Docks => Set<DockEntity>();
    public DbSet<VehicleTelemetrySnapshotEntity> VehicleTelemetrySnapshots => Set<VehicleTelemetrySnapshotEntity>();
    public DbSet<DockTelemetrySnapshotEntity> DockTelemetrySnapshots => Set<DockTelemetrySnapshotEntity>();
    public DbSet<MissionDefinitionEntity> MissionDefinitions => Set<MissionDefinitionEntity>();
    public DbSet<MissionWaypointEntity> MissionWaypoints => Set<MissionWaypointEntity>();
    public DbSet<MissionExecutionEntity> MissionExecutions => Set<MissionExecutionEntity>();
    public DbSet<MissionExecutionWaypointEntity> MissionExecutionWaypoints => Set<MissionExecutionWaypointEntity>();
    public DbSet<VehicleCommandEntity> VehicleCommands => Set<VehicleCommandEntity>();
    public DbSet<TrafficAlertEntity> TrafficAlerts => Set<TrafficAlertEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<MediaAssetEntity>(entity =>
        {
            entity.ToTable("media_assets");
            entity.HasKey(m => m.Id);
            entity.Property(m => m.FileName).HasMaxLength(200);
            entity.Property(m => m.StoragePath).HasMaxLength(300);
            entity.HasIndex(m => m.StoragePath).IsUnique();
            entity.Property(m => m.ContentType).HasMaxLength(64);
            entity.Property(m => m.Checksum).HasMaxLength(64);
            entity.Property(m => m.SourceId).HasMaxLength(120);
            entity.Property(m => m.Kind).HasConversion<string>().HasMaxLength(16);
            entity.Property(m => m.SourceType).HasConversion<string>().HasMaxLength(16);
            entity.Property(m => m.Status).HasConversion<string>().HasMaxLength(16);
            entity.Property(m => m.ConcurrencyToken).IsRowVersion();
            entity.HasIndex(m => new { m.SourceType, m.SourceId, m.StartedAt });
            entity.HasIndex(m => m.RetentionUntil);
            entity.HasOne<MissionExecutionEntity>().WithMany().HasForeignKey(m => m.MissionExecutionId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne<TrafficAlertEntity>().WithMany().HasForeignKey(m => m.TrafficAlertId).OnDelete(DeleteBehavior.SetNull);
        });
        modelBuilder.Entity<IocAccount>().ToTable("accounts").Property(a => a.DisplayName).HasMaxLength(120);
        modelBuilder.Entity<IdentityRole<Guid>>().ToTable("permission_groups");
        modelBuilder.Entity<IdentityUserRole<Guid>>().ToTable("account_groups");
        modelBuilder.Entity<IdentityUserClaim<Guid>>().ToTable("account_claims");
        modelBuilder.Entity<IdentityUserLogin<Guid>>().ToTable("account_logins");
        modelBuilder.Entity<IdentityUserToken<Guid>>().ToTable("account_tokens");
        modelBuilder.Entity<IdentityRoleClaim<Guid>>().ToTable("permission_group_claims");
        modelBuilder.Entity<AuditEvent>(entity =>
        {
            entity.ToTable("audit_events");
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.Timestamp);
            entity.HasIndex(e => e.ActorId);
            entity.Property(e => e.Method).HasMaxLength(10);
            entity.Property(e => e.Path).HasMaxLength(1000);
            entity.Property(e => e.TraceId).HasMaxLength(64);
        });
        modelBuilder.HasPostgresExtension("postgis");
        modelBuilder.Entity<BuildingDatasetTile>(entity =>
        {
            entity.ToTable("building_dataset_tiles");
            entity.HasKey(t => t.Id);
            entity.Property(t => t.Bounds).HasColumnType("geometry (polygon, 4326)");
            entity.HasIndex(t => t.Bounds).HasMethod("gist");
        });
        modelBuilder.Entity<StoredBuilding>(entity =>
        {
            entity.ToTable("stored_buildings");
            entity.HasKey(b => new { b.TileId, b.OsmId });
            entity.Property(b => b.Footprint).HasColumnType("geometry (geometry, 4326)");
            entity.HasIndex(b => b.Footprint).HasMethod("gist");
            entity.HasOne<BuildingDatasetTile>().WithMany().HasForeignKey(b => b.TileId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<VehicleEntity>(entity =>
        {
            entity.ToTable("vehicles");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.Id).HasMaxLength(64);
            entity.Property(item => item.DisplayName).HasMaxLength(120);
            entity.Property(item => item.Model).HasMaxLength(120);
            entity.Property(item => item.SerialNumber).HasMaxLength(120);
            entity.Property(item => item.FirmwareVersion).HasMaxLength(64);
            entity.Property(item => item.HomeDockId).HasMaxLength(64);
            entity.HasIndex(item => item.SerialNumber).IsUnique();
            entity.HasIndex(item => item.HomeDockId).IsUnique();
        });

        modelBuilder.Entity<DockEntity>(entity =>
        {
            entity.ToTable("docks");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.Id).HasMaxLength(64);
            entity.Property(item => item.DisplayName).HasMaxLength(120);
            entity.Property(item => item.Model).HasMaxLength(120);
            entity.Property(item => item.SerialNumber).HasMaxLength(120);
            entity.Property(item => item.FirmwareVersion).HasMaxLength(64);
            entity.Property(item => item.PairedVehicleId).HasMaxLength(64);
            entity.Property(item => item.Location).HasColumnType("geography (point, 4326)");
            entity.HasIndex(item => item.SerialNumber).IsUnique();
            entity.HasIndex(item => item.PairedVehicleId).IsUnique();
            entity.HasIndex(item => item.Location).HasMethod("gist");
        });

        modelBuilder.Entity<VehicleTelemetrySnapshotEntity>(entity =>
        {
            entity.ToTable("vehicle_telemetry_snapshots");
            entity.HasKey(item => item.VehicleId);
            entity.Property(item => item.VehicleId).HasMaxLength(64);
            entity.Property(item => item.Payload).HasColumnType("jsonb");
            entity.HasOne<VehicleEntity>()
                .WithOne()
                .HasForeignKey<VehicleTelemetrySnapshotEntity>(item => item.VehicleId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<DockTelemetrySnapshotEntity>(entity =>
        {
            entity.ToTable("dock_telemetry_snapshots");
            entity.HasKey(item => item.DockId);
            entity.Property(item => item.DockId).HasMaxLength(64);
            entity.Property(item => item.Payload).HasColumnType("jsonb");
            entity.HasOne<DockEntity>()
                .WithOne()
                .HasForeignKey<DockTelemetrySnapshotEntity>(item => item.DockId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MissionDefinitionEntity>(entity =>
        {
            entity.ToTable("mission_definitions");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.Name).HasMaxLength(120);
            entity.Property(item => item.VehicleId).HasMaxLength(64);
            entity.Property(item => item.HomeDockId).HasMaxLength(64);
            entity.Property(item => item.Type).HasConversion<string>().HasMaxLength(32);
            entity.Property(item => item.Status).HasConversion<string>().HasMaxLength(32);
            entity.Property(item => item.ConcurrencyToken).IsRowVersion();
            entity.HasIndex(item => item.VehicleId);
            entity.HasIndex(item => item.VehicleId)
                .IsUnique()
                .HasFilter("\"Status\" = 'Active'");
            entity.HasMany(item => item.Waypoints)
                .WithOne()
                .HasForeignKey(item => item.MissionDefinitionId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MissionWaypointEntity>(entity =>
        {
            entity.ToTable("mission_waypoints");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.Location).HasColumnType("geography (point, 4326)");
            entity.Property(item => item.AltitudeReference).HasConversion<string>().HasMaxLength(32)
                .HasDefaultValue(AltitudeReference.Wgs84Ellipsoid).HasSentinel(AltitudeReference.Wgs84Ellipsoid);
            entity.HasIndex(item => new { item.MissionDefinitionId, item.Sequence }).IsUnique();
            entity.HasIndex(item => item.Location).HasMethod("gist");
        });

        modelBuilder.Entity<MissionExecutionEntity>(entity =>
        {
            entity.Property(item => item.LivePlanJson).HasColumnType("jsonb");
            entity.ToTable("mission_executions");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.Type).HasConversion<string>().HasMaxLength(32);
            entity.Property(item => item.VehicleId).HasMaxLength(64);
            entity.Property(item => item.HomeDockId).HasMaxLength(64);
            entity.Property(item => item.Status).HasConversion<string>().HasMaxLength(32);
            entity.Property(item => item.FailureCode).HasMaxLength(64);
            entity.Property(item => item.FailureMessage).HasMaxLength(2000);
            entity.Property(item => item.ConcurrencyToken).IsRowVersion();
            entity.HasIndex(item => item.VehicleId);
            entity.HasIndex(item => item.VehicleId)
                .IsUnique()
                .HasFilter("\"Status\" NOT IN ('Completed', 'Cancelled', 'Failed', 'Aborted')");
            entity.HasMany(item => item.WaypointSnapshot)
                .WithOne()
                .HasForeignKey(item => item.MissionExecutionId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MissionExecutionWaypointEntity>(entity =>
        {
            entity.ToTable("mission_execution_waypoints");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.Location).HasColumnType("geography (point, 4326)");
            entity.Property(item => item.AltitudeReference).HasConversion<string>().HasMaxLength(32)
                .HasDefaultValue(AltitudeReference.Wgs84Ellipsoid).HasSentinel(AltitudeReference.Wgs84Ellipsoid);
            entity.HasIndex(item => new { item.MissionExecutionId, item.Sequence }).IsUnique();
            entity.HasIndex(item => item.Location).HasMethod("gist");
        });

        modelBuilder.Entity<VehicleCommandEntity>(entity =>
        {
            entity.ToTable("vehicle_commands");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.VehicleId).HasMaxLength(64);
            entity.Property(item => item.Type).HasMaxLength(64);
            entity.Property(item => item.IdempotencyKey).HasMaxLength(200);
            entity.Property(item => item.Status).HasConversion<string>().HasMaxLength(32);
            entity.Property(item => item.Message).HasMaxLength(2000);
            entity.Property(item => item.ConcurrencyToken).IsRowVersion();
            entity.HasIndex(item => new { item.VehicleId, item.Type, item.IdempotencyKey }).IsUnique();
            entity.HasIndex(item => item.MissionExecutionId);
            entity.HasIndex(item => item.CreatedAt);
        });

        modelBuilder.Entity<TrafficAlertEntity>(entity =>
        {
            entity.ToTable("traffic_alerts");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.Code).HasMaxLength(64);
            entity.Property(item => item.Title).HasMaxLength(200);
            entity.Property(item => item.Description).HasMaxLength(2000);
            entity.Property(item => item.Type).HasConversion<string>().HasMaxLength(64);
            entity.Property(item => item.Severity).HasConversion<string>().HasMaxLength(32);
            entity.Property(item => item.Status).HasConversion<string>().HasMaxLength(32);
            entity.Property(item => item.Location).HasColumnType("geography (point, 4326)");
            entity.Property(item => item.RoadSegment).HasMaxLength(200);
            entity.Property(item => item.Direction).HasMaxLength(120);
            entity.Property(item => item.Lane).HasMaxLength(64);
            entity.Property(item => item.KilometerMarker).HasMaxLength(64);
            entity.Property(item => item.SourceType).HasConversion<string>().HasMaxLength(32);
            entity.Property(item => item.SourceId).HasMaxLength(120);
            entity.Property(item => item.ConcurrencyToken).IsRowVersion();
            entity.HasIndex(item => item.Code).IsUnique();
            entity.HasIndex(item => item.Status);
            entity.HasIndex(item => item.DetectedAt);
            entity.HasIndex(item => item.Location).HasMethod("gist");
        });
    }
}
