using CampusConnect.Models;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace CampusConnect.Services
{
    public class ApplicationDbContext : IdentityDbContext<ApplicationUser>
    {
        public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : base(options)
        {
        }

        public DbSet<DailyTripEntry> DailyTripEntries => Set<DailyTripEntry>();
        public DbSet<DailyTrip> DailyTrips => Set<DailyTrip>();
        public DbSet<DailyRouteRun> DailyRouteRuns => Set<DailyRouteRun>();
        public DbSet<DailyRouteStopEvent> DailyRouteStopEvents => Set<DailyRouteStopEvent>();
        public DbSet<PushSubscription> PushSubscriptions => Set<PushSubscription>();

        protected override void OnModelCreating(ModelBuilder builder)
        {
            base.OnModelCreating(builder);

            builder.Entity<DailyTripEntry>(entity =>
            {
                entity.HasIndex(e => new { e.UserId, e.TripDate })
                    .IsUnique()
                    .HasDatabaseName("UX_DailyTripEntries_UserId_TripDate");

                entity.HasIndex(e => e.TripDate)
                    .HasDatabaseName("IX_DailyTripEntries_TripDate");

                entity.HasOne(e => e.User)
                    .WithMany()
                    .HasForeignKey(e => e.UserId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<DailyTrip>(entity =>
            {
                entity.HasKey(t => t.TripDate);

                entity.HasOne(t => t.UpdatedByUser)
                    .WithMany()
                    .HasForeignKey(t => t.UpdatedByUserId)
                    .OnDelete(DeleteBehavior.SetNull);
            });

            builder.Entity<DailyRouteRun>(entity =>
            {
                entity.Property(r => r.RouteName).HasMaxLength(100);
                entity.Property(r => r.CurrentStopIndex).HasDefaultValue(-1);

                entity.HasIndex(r => new { r.TripDate, r.RouteName })
                    .IsUnique()
                    .HasDatabaseName("UX_DailyRouteRuns_TripDate_RouteName");

                entity.HasIndex(r => new { r.TripDate, r.DriverUserId })
                    .HasDatabaseName("IX_DailyRouteRuns_TripDate_DriverUserId");

                entity.HasOne(r => r.DriverUser)
                    .WithMany()
                    .HasForeignKey(r => r.DriverUserId)
                    .OnDelete(DeleteBehavior.SetNull);
            });

            builder.Entity<DailyRouteStopEvent>(entity =>
            {
                entity.Property(e => e.StopName).HasMaxLength(100);

                entity.HasIndex(e => new { e.DailyRouteRunId, e.StopIndex })
                    .IsUnique()
                    .HasDatabaseName("UX_DailyRouteStopEvents_Run_StopIndex");

                entity.HasOne(e => e.DailyRouteRun)
                    .WithMany(r => r.StopEvents)
                    .HasForeignKey(e => e.DailyRouteRunId)
                    .OnDelete(DeleteBehavior.Cascade);

                entity.HasOne(e => e.MarkedByUser)
                    .WithMany()
                    .HasForeignKey(e => e.MarkedByUserId)
                    .OnDelete(DeleteBehavior.SetNull);
            });

            builder.Entity<PushSubscription>(entity =>
            {
                entity.Property(p => p.UserId).HasMaxLength(255);
                entity.Property(p => p.Endpoint).HasMaxLength(512);
                entity.Property(p => p.EndpointHash).HasColumnType("char(64)").HasMaxLength(64);
                entity.Property(p => p.P256dh).HasMaxLength(200);
                entity.Property(p => p.Auth).HasMaxLength(100);
                entity.Property(p => p.UserAgent).HasMaxLength(255);

                entity.HasIndex(p => p.EndpointHash)
                    .IsUnique()
                    .HasDatabaseName("UX_PushSubscriptions_EndpointHash");

                entity.HasIndex(p => p.UserId)
                    .HasDatabaseName("IX_PushSubscriptions_UserId");

                entity.HasOne(p => p.User)
                    .WithMany()
                    .HasForeignKey(p => p.UserId)
                    .OnDelete(DeleteBehavior.Cascade);
            });
        }
    }
}
