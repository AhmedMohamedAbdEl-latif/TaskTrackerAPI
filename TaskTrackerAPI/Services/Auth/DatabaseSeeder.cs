using System.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace TaskTrackerAPI.Services.Auth;

public sealed class DatabaseSeeder(
    IDbContextFactory<TaskTrackerContext> contextFactory,
    PasswordHasher<User> passwordHasher,
    IConfiguration configuration,
    IWebHostEnvironment environment,
    ILogger<DatabaseSeeder> logger)
{
    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        var email = configuration["AdminBootstrap:Email"]?.Trim().ToLowerInvariant();
        var password = configuration["AdminBootstrap:Password"];
        var name = configuration["AdminBootstrap:Name"];
        var noCredentials = string.IsNullOrWhiteSpace(email) && string.IsNullOrWhiteSpace(password) && string.IsNullOrWhiteSpace(name);
        if (!noCredentials && (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password) ||
                              string.IsNullOrWhiteSpace(name) || password.Length < 12))
            throw new InvalidOperationException("Configure AdminBootstrap:Name, Email, and a Password of at least 12 characters, or omit all three.");

        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        await db.Database.ExecuteSqlRawAsync(@"
            DECLARE @lockResult int;
            EXEC @lockResult = sp_getapplock @Resource = N'TaskTrackerDatabaseSeeder',
                @LockMode = N'Exclusive', @LockOwner = N'Transaction', @LockTimeout = 10000;
            IF @lockResult < 0 THROW 51000, 'Could not acquire the database seeder lock.', 1;", cancellationToken);

        foreach (var (key, description) in ProjectPermissionKeys.Catalog)
        {
            if (!await db.Permissions.AnyAsync(p => p.Key == key, cancellationToken))
                db.Permissions.Add(new Permission { Key = key, Description = description });
        }
        await db.SaveChangesAsync(cancellationToken);

        var defaultKeys = new[]
        {
            ProjectPermissionKeys.ProjectsRead, ProjectPermissionKeys.TasksRead,
            ProjectPermissionKeys.CommentsRead, ProjectPermissionKeys.CommentsCreate,
            ProjectPermissionKeys.CommentsUpdateOwn, ProjectPermissionKeys.CommentsDeleteOwn,
            ProjectPermissionKeys.MembersRead, ProjectPermissionKeys.ReportsRead
        };
        var memberRole = await db.Roles.FirstOrDefaultAsync(r => r.NormalizedName == "MEMBER", cancellationToken);
        if (memberRole is null)
        {
            var permissions = await db.Permissions.Where(p => defaultKeys.Contains(p.Key)).ToListAsync(cancellationToken);
            memberRole = new AccessRole
            {
                Name = "Member", NormalizedName = "MEMBER", IsActive = true,
                IsSystem = true, AssignableByProjectOwner = true
            };
            memberRole.RolePermissions = permissions.Select(p => new RolePermission { Role = memberRole, Permission = p }).ToList();
            db.Roles.Add(memberRole);
            await db.SaveChangesAsync(cancellationToken);
        }

        var ownerRole = await db.Roles.FirstOrDefaultAsync(r => r.NormalizedName == "PROJECT OWNER", cancellationToken);
        if (ownerRole is null)
        {
            var permissions = await db.Permissions.ToListAsync(cancellationToken);
            ownerRole = new AccessRole
            {
                Name = "Project Owner", NormalizedName = "PROJECT OWNER", IsActive = true,
                IsSystem = true, AssignableByProjectOwner = false
            };
            ownerRole.RolePermissions = permissions.Select(p => new RolePermission { Role = ownerRole, Permission = p }).ToList();
            db.Roles.Add(ownerRole);
            await db.SaveChangesAsync(cancellationToken);
        }

        await db.ProjectParticipants.Where(m => m.IsActive && !m.RoleId.HasValue && !m.IsOwner)
            .ExecuteUpdateAsync(setters => setters.SetProperty(m => m.RoleId, memberRole.Id), cancellationToken);
        await db.ProjectParticipants.Where(m => !m.RoleId.HasValue && m.IsOwner)
            .ExecuteUpdateAsync(setters => setters.SetProperty(m => m.RoleId, ownerRole.Id), cancellationToken);

        var hasSuperAdmin = await db.Users.AnyAsync(u => u.IsSuperAdmin && u.IsActive, cancellationToken);
        if (noCredentials)
        {
            if (!hasSuperAdmin && environment.IsProduction())
                throw new InvalidOperationException("No SuperAdmin exists. Configure AdminBootstrap:Name, Email, and Password for the first production initialization.");
            await tx.CommitAsync(cancellationToken);
            return;
        }

        if (hasSuperAdmin)
        {
            logger.LogInformation("Initial administrator seeding skipped because an active SuperAdmin already exists.");
            await tx.CommitAsync(cancellationToken);
            return;
        }
        if (await db.Users.AnyAsync(u => u.Email == email, cancellationToken))
            throw new InvalidOperationException("The configured bootstrap email is already used by another account.");

        var admin = new User { Name = name!.Trim(), Email = email!, IsSuperAdmin = true, IsActive = true };
        admin.PasswordHash = passwordHasher.HashPassword(admin, password!);
        db.Users.Add(admin);
        await db.SaveChangesAsync(cancellationToken);
        logger.LogWarning("Created the initial SuperAdmin account {Email}. Remove AdminBootstrap credentials from configuration.", email);
        await tx.CommitAsync(cancellationToken);
    }
}
