using Microsoft.EntityFrameworkCore;


namespace TaskTrackerAPI.Models
{
    public class TaskTrackerContext : DbContext
    {
        public DbSet<User> Users { get; set; }
        public DbSet<Project> Projects { get; set; }
        public DbSet<ProjectTask> Tasks { get; set; }
        public DbSet<Comment> Comments { get; set; }
        public DbSet<LoginAttempt> LoginAttempts { get; set; }
        public DbSet<LoginAttemptOperation> LoginAttemptOperations { get; set; }
        public DbSet<ProjectParticipant> ProjectParticipants { get; set; }
        public DbSet<AccessRole> Roles { get; set; }
        public DbSet<Permission> Permissions { get; set; }
        public DbSet<RolePermission> RolePermissions { get; set; }
        public DbSet<AuditLog> AuditLogs { get; set; }
        public DbSet<PasswordResetToken> PasswordResetTokens { get; set; }
        public TaskTrackerContext(DbContextOptions<TaskTrackerContext> options) : base(options)
        {
        }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.Entity<ProjectTask>()
                .ToTable("Tasks", table => table.HasCheckConstraint("CK_Tasks_Status", "[Status] IN (1, 2, 3, 4)"));

            modelBuilder.Entity<ProjectTask>()
                .HasOne(t => t.Project)
                .WithMany()
                .HasForeignKey(t => t.ProjectId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<ProjectTask>()
                .HasOne(t => t.AssignedUser)
                .WithMany()
                .HasForeignKey(t => t.AssignedUserId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<ProjectParticipant>()
                .HasIndex(m => m.UserId)
                .IsUnique()
                .HasFilter("[IsActive] = 1");
            modelBuilder.Entity<ProjectParticipant>()
                .HasIndex(m => m.ProjectId)
                .IsUnique()
                .HasFilter("[IsActive] = 1 AND [IsOwner] = 1");
            modelBuilder.Entity<ProjectParticipant>()
                .HasOne(m => m.Project).WithMany(p => p.Participants)
                .HasForeignKey(m => m.ProjectId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<ProjectParticipant>()
                .HasOne(m => m.User).WithMany()
                .HasForeignKey(m => m.UserId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<ProjectParticipant>()
                .HasOne(m => m.Role).WithMany(r => r.ProjectParticipants)
                .HasForeignKey(m => m.RoleId).OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<AccessRole>()
                .HasIndex(r => r.NormalizedName).IsUnique();
            modelBuilder.Entity<RolePermission>()
                .HasKey(rp => new { rp.RoleId, rp.PermissionId });
            modelBuilder.Entity<RolePermission>()
                .HasOne(rp => rp.Role).WithMany(r => r.RolePermissions)
                .HasForeignKey(rp => rp.RoleId).OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<RolePermission>()
                .HasOne(rp => rp.Permission).WithMany(p => p.RolePermissions)
                .HasForeignKey(rp => rp.PermissionId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<Permission>()
                .HasIndex(p => p.Key).IsUnique();

            modelBuilder.Entity<AuditLog>()
                .HasIndex(a => new { a.EntityType, a.EntityId, a.CreatedAtUtc });
            modelBuilder.Entity<AuditLog>()
                .HasIndex(a => a.CreatedAtUtc);
            modelBuilder.Entity<AuditLog>()
                .HasOne(a => a.Actor).WithMany()
                .HasForeignKey(a => a.ActorUserId).OnDelete(DeleteBehavior.SetNull);
            modelBuilder.Entity<AuditLog>()
                .HasOne(a => a.Project).WithMany()
                .HasForeignKey(a => a.ProjectId).OnDelete(DeleteBehavior.SetNull);
            modelBuilder.Entity<AuditLog>()
                .HasIndex(a => new { a.ProjectId, a.CreatedAtUtc });

            modelBuilder.Entity<PasswordResetToken>()
                .HasIndex(t => t.TokenHash).IsUnique();
            modelBuilder.Entity<PasswordResetToken>()
                .HasIndex(t => new { t.UserId, t.ExpiresAtUtc });
            modelBuilder.Entity<PasswordResetToken>()
                .HasOne(t => t.User).WithMany()
                .HasForeignKey(t => t.UserId).OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<User>()
                .HasIndex(u => u.Email)
                .IsUnique();

            modelBuilder.Entity<LoginAttempt>()
                .HasIndex(la => la.EmailHash)
                .IsUnique();

            modelBuilder.Entity<LoginAttempt>()
                .HasIndex(la => la.LastFailedAttempt);

            modelBuilder.Entity<LoginAttemptOperation>()
                .HasIndex(operation => operation.CreatedAt);


            modelBuilder.Entity<Comment>()
                .HasOne(c => c.Task)
                .WithMany()
                .HasForeignKey(c => c.TaskId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<Comment>()
              .HasOne(c => c.User)
              .WithMany()
              .HasForeignKey(c => c.UserId)
              .OnDelete(DeleteBehavior.Restrict);

        }
    }
}
