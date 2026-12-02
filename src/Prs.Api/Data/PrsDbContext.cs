using Microsoft.EntityFrameworkCore;
using Prs.Contracts;

namespace Prs.Api.Data;

public class PrsDbContext(DbContextOptions<PrsDbContext> options) : DbContext(options)
{
    /// <summary>Admins and supervisors are always FTE; only employees can be Consultant or Contractor (set by an admin).</summary>
    private void ApplyEmploymentRules()
    {
        foreach (var e in ChangeTracker.Entries<Employee>().Where(x => x.State is EntityState.Added or EntityState.Modified))
            if (e.Entity.Role != Role.Employee) e.Entity.EmploymentType = EmploymentType.FTE;
    }
    public override int SaveChanges(bool acceptAllChangesOnSuccess) { ApplyEmploymentRules(); return base.SaveChanges(acceptAllChangesOnSuccess); }
    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    { ApplyEmploymentRules(); return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken); }

    public DbSet<Employee> Employees => Set<Employee>();
    public DbSet<Project> Projects => Set<Project>();
    public DbSet<TaskItem> Tasks => Set<TaskItem>();
    public DbSet<Subtask> Subtasks => Set<Subtask>();
    public DbSet<Assignment> Assignments => Set<Assignment>();
    public DbSet<ProductivityEntry> Entries => Set<ProductivityEntry>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<WorkSession> WorkSessions => Set<WorkSession>();
    public DbSet<Device> Devices => Set<Device>();
    public DbSet<ProjectAccess> ProjectAccess => Set<ProjectAccess>();
    public DbSet<Activity> Activities => Set<Activity>();
    public DbSet<AgentEvent> AgentEvents => Set<AgentEvent>();
    public DbSet<WorkBreak> Breaks => Set<WorkBreak>();
    public DbSet<TaskSession> TaskSessions => Set<TaskSession>();
    public DbSet<PasswordRequest> PasswordRequests => Set<PasswordRequest>();

    protected override void ConfigureConventions(ModelConfigurationBuilder c)
    {
        // All timestamps are stored as UTC; mark them as UTC when read so the browser converts correctly.
        c.Properties<DateTime>().HaveConversion<UtcConverter>();
    }

    private class UtcConverter() : Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<DateTime, DateTime>(
        v => v.Kind == DateTimeKind.Utc ? v : v.ToUniversalTime(), v => DateTime.SpecifyKind(v, DateTimeKind.Utc));

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Employee>(e =>
        {
            e.ToTable("employees");
            e.HasIndex(x => x.Code).IsUnique();
            e.HasIndex(x => x.FullName);
            e.Property(x => x.Code).HasMaxLength(20);
            e.Property(x => x.FullName).HasMaxLength(120);
            e.Property(x => x.Email).HasMaxLength(160);
            e.Property(x => x.Department).HasMaxLength(80);
            e.Property(x => x.Position).HasMaxLength(80);
            e.Property(x => x.PasswordHash).HasMaxLength(100);
            e.Property(x => x.Role).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.EmploymentType).HasConversion<string>().HasMaxLength(12);
            e.Property(x => x.Permissions).HasMaxLength(400);
            e.Property(x => x.TimeZone).HasMaxLength(64);
            e.HasOne(x => x.Supervisor).WithMany().HasForeignKey(x => x.SupervisorId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<Project>(e =>
        {
            e.ToTable("projects");
            e.HasIndex(x => x.Code).IsUnique();
            e.HasIndex(x => x.Name).IsUnique();
            e.Property(x => x.Code).HasMaxLength(20);
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.Client).HasMaxLength(120);
        });
        b.Entity<TaskItem>(e =>
        {
            e.ToTable("tasks");
            e.HasIndex(x => new { x.ProjectId, x.Name }).IsUnique();
            e.Property(x => x.Name).HasMaxLength(120);
            e.Property(x => x.UnitType).HasConversion(u => u.Value, s => Prs.Contracts.UnitType.From(s)).HasMaxLength(Prs.Contracts.UnitType.MaxLength);
            e.HasOne(x => x.Project).WithMany(p => p.Tasks).HasForeignKey(x => x.ProjectId);
        });
        b.Entity<Subtask>(e =>
        {
            e.ToTable("subtasks");
            e.HasIndex(x => new { x.TaskId, x.Name }).IsUnique();
            e.Property(x => x.Name).HasMaxLength(120);
            e.HasOne(x => x.Task).WithMany(t => t.Subtasks).HasForeignKey(x => x.TaskId);
        });
        b.Entity<Assignment>(e =>
        {
            e.ToTable("assignments");
            e.HasIndex(x => new { x.EmployeeId, x.ProjectId });
            e.HasOne(x => x.Employee).WithMany().HasForeignKey(x => x.EmployeeId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.AssignedBy).WithMany().HasForeignKey(x => x.AssignedById).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Project).WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Task).WithMany().HasForeignKey(x => x.TaskId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<ProductivityEntry>(e =>
        {
            e.ToTable("productivity_entries");
            e.HasIndex(x => new { x.EmployeeId, x.WorkDate });
            e.HasIndex(x => new { x.ProjectId, x.WorkDate });
            e.HasIndex(x => x.Status);
            e.Property(x => x.UnitType).HasConversion(u => u.Value, s => Prs.Contracts.UnitType.From(s)).HasMaxLength(Prs.Contracts.UnitType.MaxLength);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(12);
            e.HasOne(x => x.Employee).WithMany().HasForeignKey(x => x.EmployeeId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.CreatedBy).WithMany().HasForeignKey(x => x.CreatedById).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Employee>().WithMany().HasForeignKey(x => x.ReviewedById).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Project).WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Task).WithMany().HasForeignKey(x => x.TaskId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Subtask).WithMany().HasForeignKey(x => x.SubtaskId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<WorkSession>(e =>
        {
            e.ToTable("work_sessions");
            e.HasIndex(x => new { x.EmployeeId, x.WorkDate });
            e.Property(x => x.Source).HasMaxLength(10);
            e.HasOne(x => x.Employee).WithMany().HasForeignKey(x => x.EmployeeId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<ProjectAccess>(e =>
        {
            e.ToTable("project_access");
            e.HasKey(x => new { x.EmployeeId, x.ProjectId });
            e.HasOne<Employee>().WithMany().HasForeignKey(x => x.EmployeeId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
        });
        b.Entity<Device>(e =>
        {
            e.ToTable("devices");
            e.HasIndex(x => x.TokenHash).IsUnique();
            e.Property(x => x.TokenHash).HasMaxLength(64);
            e.Property(x => x.Hostname).HasMaxLength(120);
            e.Property(x => x.OsUser).HasMaxLength(120);
            e.Property(x => x.Status).HasMaxLength(10);
            e.Property(x => x.AgentVersion).HasMaxLength(30);
            e.HasOne(x => x.Employee).WithMany().HasForeignKey(x => x.EmployeeId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<Activity>(e =>
        {
            e.ToTable("activities");
            e.HasIndex(x => new { x.DeviceId, x.ClientId }).IsUnique();   // re-sending is an idempotent upsert
            e.HasIndex(x => new { x.EmployeeId, x.LocalDate });
            e.Property(x => x.State).HasMaxLength(10);
            e.Property(x => x.Process).HasMaxLength(120);
            e.Property(x => x.Title).HasMaxLength(200);
            e.HasOne(x => x.Device).WithMany().HasForeignKey(x => x.DeviceId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<AgentEvent>(e =>
        {
            e.ToTable("agent_events");
            e.HasIndex(x => new { x.DeviceId, x.ClientId }).IsUnique();
            e.HasIndex(x => new { x.EmployeeId, x.LocalDate });
            e.Property(x => x.Kind).HasMaxLength(20);
            e.Property(x => x.Detail).HasMaxLength(200);
            e.HasOne(x => x.Device).WithMany().HasForeignKey(x => x.DeviceId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<TaskSession>(e =>
        {
            e.ToTable("task_sessions");
            e.HasIndex(x => new { x.EmployeeId, x.LocalDate });
            e.HasIndex(x => x.Status);   // the end-of-day job looks for open ones
            e.Property(x => x.Status).HasMaxLength(12);
            e.Property(x => x.EndedBy).HasMaxLength(10);
            e.Property(x => x.Source).HasMaxLength(10);
            e.Property(x => x.Note).HasMaxLength(300);
            e.HasOne(x => x.Employee).WithMany().HasForeignKey(x => x.EmployeeId).OnDelete(DeleteBehavior.Cascade);
        });
        b.Entity<PasswordRequest>(e =>
        {
            e.ToTable("password_requests");
            e.HasIndex(x => new { x.Status, x.CreatedUtc });
            e.Property(x => x.Message).HasMaxLength(500);
            e.Property(x => x.Status).HasMaxLength(10);
        });
        b.Entity<WorkBreak>(e =>
        {
            e.ToTable("work_breaks");
            e.HasIndex(x => new { x.EmployeeId, x.LocalDate });
            e.Property(x => x.Source).HasMaxLength(10);
            e.Property(x => x.Status).HasMaxLength(10);
            e.Property(x => x.Reason).HasMaxLength(40);
            e.Property(x => x.DecidedVia).HasMaxLength(10);
            e.HasOne(x => x.Employee).WithMany().HasForeignKey(x => x.EmployeeId).OnDelete(DeleteBehavior.Cascade);
        });
        b.Entity<AuditLog>(e =>
        {
            e.ToTable("audit_log");
            e.HasIndex(x => x.At);
            e.Property(x => x.Action).HasMaxLength(40);
            e.Property(x => x.Entity).HasMaxLength(40);
            e.HasOne(x => x.Actor).WithMany().HasForeignKey(x => x.ActorId).OnDelete(DeleteBehavior.SetNull);
        });
    }
}
