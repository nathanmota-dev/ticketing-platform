using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using ticketing_platform.Models;

namespace ticketing_platform.Data;

/// <summary>
/// Also stores the ASP.NET Data Protection keys that encrypt the auth cookie, so cookies
/// stay valid when the app restarts or runs on more than one instance.
/// </summary>
public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options), IDataProtectionKeyContext
{
    public DbSet<User> Users => Set<User>();

    public DbSet<Role> Roles => Set<Role>();

    public DbSet<UserSession> UserSessions => Set<UserSession>();

    public DbSet<Venue> Venues => Set<Venue>();

    public DbSet<VenueSection> VenueSections => Set<VenueSection>();

    public DbSet<Seat> Seats => Set<Seat>();

    public DbSet<Event> Events => Set<Event>();

    public DbSet<TicketBatch> TicketBatches => Set<TicketBatch>();

    public DbSet<Ticket> Tickets => Set<Ticket>();

    public DbSet<Booking> Bookings => Set<Booking>();

    public DbSet<BookingItem> BookingItems => Set<BookingItem>();

    public DbSet<Payment> Payments => Set<Payment>();

    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<User>(user =>
        {
            user.HasKey(u => u.Id);
            user.Property(u => u.Name).HasMaxLength(100);
            user.Property(u => u.Email).HasMaxLength(254);
            user.Property(u => u.PasswordHash).HasMaxLength(100);

            // Deleted users keep their row, so the email only has to be unique among active rows.
            user.HasIndex(u => u.Email).IsUnique().HasFilter("is_deleted = false");

            user.HasQueryFilter(u => !u.IsDeleted);

            user.HasMany(u => u.Roles)
                .WithMany(r => r.Users)
                .UsingEntity(
                    "user_roles",
                    r => r.HasOne(typeof(Role)).WithMany().HasForeignKey("role_id"),
                    u => u.HasOne(typeof(User)).WithMany().HasForeignKey("user_id"),
                    join => join.HasKey("user_id", "role_id"));
        });

        modelBuilder.Entity<Role>(role =>
        {
            role.HasKey(r => r.Id);
            role.Property(r => r.Name).HasMaxLength(50);
            role.Property(r => r.Description).HasMaxLength(200);
            role.HasIndex(r => r.Name).IsUnique();
            role.HasData(Role.Defined.Select(r => new { r.Id, r.Name, r.Description }));
        });

        modelBuilder.Entity<UserSession>(session =>
        {
            session.HasKey(s => s.Id);
            session.Property(s => s.IpAddress).HasMaxLength(45);
            session.Property(s => s.UserAgent).HasMaxLength(512);

            session.HasOne(s => s.User)
                .WithMany()
                .HasForeignKey(s => s.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            session.HasIndex(s => s.UserId);

            // Matches the filter on User: sessions of a deleted user are never returned.
            session.HasQueryFilter(s => !s.User.IsDeleted);
        });

        modelBuilder.Entity<Venue>(venue =>
        {
            venue.HasKey(v => v.Id);
            venue.Property(v => v.Name).HasMaxLength(200);
            venue.Property(v => v.Address).HasMaxLength(300);
            venue.Property(v => v.City).HasMaxLength(100);
            venue.Property(v => v.State).HasMaxLength(100);
            venue.Property(v => v.Country).HasMaxLength(100);

            venue.HasIndex(v => v.City);
            venue.HasIndex(v => v.CreatedById);

            venue.HasQueryFilter(v => !v.IsDeleted);

            // Users are soft deleted, so the row the venue points to never disappears.
            venue.HasOne<User>()
                .WithMany()
                .HasForeignKey(v => v.CreatedById)
                .OnDelete(DeleteBehavior.Restrict);

            venue.HasMany(v => v.Sections)
                .WithOne(s => s.Venue)
                .HasForeignKey(s => s.VenueId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<VenueSection>(section =>
        {
            section.HasKey(s => s.Id);
            section.Property(s => s.Name).HasMaxLength(100);
            section.Property(s => s.Type).HasConversion<string>().HasMaxLength(30);

            section.HasIndex(s => new { s.VenueId, s.Name }).IsUnique();

            // Matches the filter on Venue: sections of a deleted venue are never returned.
            section.HasQueryFilter(s => !s.Venue.IsDeleted);

            section.HasMany(s => s.Seats)
                .WithOne(seat => seat.Section)
                .HasForeignKey(seat => seat.SectionId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Seat>(seat =>
        {
            seat.HasKey(s => s.Id);
            seat.Property(s => s.RowLabel).HasMaxLength(10);

            seat.HasIndex(s => new { s.SectionId, s.RowLabel, s.Number }).IsUnique();

            seat.HasQueryFilter(s => !s.Section.Venue.IsDeleted);
        });

        modelBuilder.Entity<Event>(ev =>
        {
            ev.HasKey(e => e.Id);
            ev.Property(e => e.Name).HasMaxLength(200);
            ev.Property(e => e.Description).HasMaxLength(5000);
            ev.Property(e => e.Category).HasMaxLength(50);
            ev.Property(e => e.Status).HasConversion<string>().HasMaxLength(20);
            ev.Property(e => e.FlyerKey).HasMaxLength(Event.FlyerKeyMaxLength);

            // Replacing a flyer deletes the old file, so two events can never share one.
            ev.HasIndex(e => e.FlyerKey).IsUnique().HasFilter("flyer_key IS NOT NULL");

            // The public list filters published events by start date.
            ev.HasIndex(e => new { e.Status, e.StartsAt });
            ev.HasIndex(e => e.VenueId);
            ev.HasIndex(e => e.OrganizerId);
            ev.HasIndex(e => e.Category);

            // Matches the filter on Venue: events of a deleted venue are never returned. A venue with
            // upcoming events can't be deleted, so this only hides past ones.
            ev.HasQueryFilter(e => !e.IsDeleted && !e.Venue.IsDeleted);

            // Users and venues are soft deleted, so the rows the event points to never disappear.
            ev.HasOne<User>()
                .WithMany()
                .HasForeignKey(e => e.OrganizerId)
                .OnDelete(DeleteBehavior.Restrict);

            ev.HasOne(e => e.Venue)
                .WithMany()
                .HasForeignKey(e => e.VenueId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<TicketBatch>(batch =>
        {
            batch.HasKey(b => b.Id);
            batch.Property(b => b.Price).HasPrecision(10, 2);

            // Numbers are sequential per section of an event. Two generations of the same section at the
            // same time pick the same number, so one of them fails here instead of creating extra tickets.
            batch.HasIndex(b => new { b.EventId, b.SectionId, b.Number }).IsUnique();

            batch.HasQueryFilter(b => !b.Event.IsDeleted && !b.Event.Venue.IsDeleted);

            batch.HasOne(b => b.Event)
                .WithMany()
                .HasForeignKey(b => b.EventId)
                .OnDelete(DeleteBehavior.Restrict);

            // Restrict: a section (or seat) with tickets can't be removed. The services check it first.
            batch.HasOne<VenueSection>()
                .WithMany()
                .HasForeignKey(b => b.SectionId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Ticket>(ticket =>
        {
            ticket.HasKey(t => t.Id);
            ticket.Property(t => t.Price).HasPrecision(10, 2);
            ticket.Property(t => t.Status).HasConversion<string>().HasMaxLength(20);
            ticket.Property(t => t.Version).IsRowVersion();

            // A seat is sold once per event.
            ticket.HasIndex(t => new { t.EventId, t.SeatId }).IsUnique().HasFilter("seat_id IS NOT NULL");
            ticket.HasIndex(t => new { t.EventId, t.SectionId, t.Status });
            ticket.HasIndex(t => t.BatchId);
            ticket.HasIndex(t => t.SectionId);
            ticket.HasIndex(t => t.SeatId);

            ticket.HasQueryFilter(t => !t.Event.IsDeleted && !t.Event.Venue.IsDeleted);

            ticket.HasOne(t => t.Event)
                .WithMany()
                .HasForeignKey(t => t.EventId)
                .OnDelete(DeleteBehavior.Restrict);

            ticket.HasOne<VenueSection>()
                .WithMany()
                .HasForeignKey(t => t.SectionId)
                .OnDelete(DeleteBehavior.Restrict);

            ticket.HasOne<Seat>()
                .WithMany()
                .HasForeignKey(t => t.SeatId)
                .OnDelete(DeleteBehavior.Restrict);

            ticket.HasOne<TicketBatch>()
                .WithMany()
                .HasForeignKey(t => t.BatchId)
                .OnDelete(DeleteBehavior.Restrict);

            // Bookings are never deleted; the services clear booking_id when they release a ticket.
            ticket.HasOne<Booking>()
                .WithMany()
                .HasForeignKey(t => t.BookingId)
                .OnDelete(DeleteBehavior.Restrict);

            ticket.HasIndex(t => t.BookingId);
        });

        modelBuilder.Entity<Booking>(booking =>
        {
            booking.HasKey(b => b.Id);
            booking.Property(b => b.Status).HasConversion<string>().HasMaxLength(20);
            booking.Property(b => b.TotalAmount).HasPrecision(10, 2);
            booking.Property(b => b.Version).IsRowVersion();

            // "My bookings" lists the user's bookings, newest first.
            booking.HasIndex(b => new { b.UserId, b.CreatedAt });
            booking.HasIndex(b => b.EventId);

            // Matches the filter on Ticket. Only drafts are deleted and drafts never sell, so it hides nothing in practice.
            booking.HasQueryFilter(b => !b.Event.IsDeleted && !b.Event.Venue.IsDeleted);

            booking.HasOne<User>()
                .WithMany()
                .HasForeignKey(b => b.UserId)
                .OnDelete(DeleteBehavior.Restrict);

            booking.HasOne(b => b.Event)
                .WithMany()
                .HasForeignKey(b => b.EventId)
                .OnDelete(DeleteBehavior.Restrict);

            booking.HasMany(b => b.Items)
                .WithOne(i => i.Booking)
                .HasForeignKey(i => i.BookingId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<BookingItem>(item =>
        {
            item.HasKey(i => new { i.BookingId, i.TicketId });
            item.Property(i => i.Price).HasPrecision(10, 2);

            item.HasIndex(i => i.TicketId);

            item.HasQueryFilter(i => !i.Booking.Event.IsDeleted && !i.Booking.Event.Venue.IsDeleted);

            item.HasOne<Ticket>()
                .WithMany()
                .HasForeignKey(i => i.TicketId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Payment>(payment =>
        {
            payment.HasKey(p => p.Id);
            payment.Property(p => p.ProviderPaymentId).HasMaxLength(100);
            payment.Property(p => p.Amount).HasPrecision(10, 2);
            payment.Property(p => p.Currency).HasMaxLength(3).IsRequired();
            payment.Property(p => p.Status).HasConversion<string>().HasMaxLength(20);
            payment.Property(p => p.LastError).HasMaxLength(500);
            payment.Property(p => p.Version).IsRowVersion();

            // The webhook finds the payment by the provider's id.
            payment.HasIndex(p => p.ProviderPaymentId).IsUnique();

            // At most one live payment per booking: two checkouts at the same time can't both create one.
            payment.HasIndex(p => p.BookingId, "ix_payments_booking_id_active")
                .IsUnique()
                .HasFilter("status IN ('Pending', 'Succeeded')")
                .HasDatabaseName("ix_payments_booking_id_active");

            // Every payment of a booking (history), for the foreign key.
            payment.HasIndex(p => p.BookingId, "ix_payments_booking_id")
                .HasDatabaseName("ix_payments_booking_id");

            // Matches the filter on Booking.
            payment.HasQueryFilter(p => !p.Booking.Event.IsDeleted && !p.Booking.Event.Venue.IsDeleted);

            payment.HasOne(p => p.Booking)
                .WithMany()
                .HasForeignKey(p => p.BookingId)
                .OnDelete(DeleteBehavior.Restrict);
        });
    }

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        ApplyAuditFields();
        return base.SaveChangesAsync(cancellationToken);
    }

    private void ApplyAuditFields()
    {
        var now = DateTime.UtcNow;

        foreach (var entry in ChangeTracker.Entries<BaseEntity>())
        {
            switch (entry.State)
            {
                case EntityState.Added:
                    entry.Entity.CreatedAt = now;
                    entry.Entity.UpdatedAt = now;
                    break;
                case EntityState.Modified:
                    entry.Entity.UpdatedAt = now;
                    if (entry.Entity.IsDeleted && entry.Entity.DeletedAt is null)
                    {
                        entry.Entity.DeletedAt = now;
                    }
                    break;
            }
        }
    }
}
