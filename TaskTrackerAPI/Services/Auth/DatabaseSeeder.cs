using System.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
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

        const int maxAttempts = 6;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await SeedOnceAsync(email, password, name, noCredentials, cancellationToken);
                return;
            }
            // EF Core wraps transient SQL connection failures in InvalidOperationException
            // when retry-on-failure is not globally enabled (the seeder owns a transaction).
            // Inspect the inner exception so the startup retry loop can handle Azure SQL 40613.
            catch (Exception exception) when (attempt < maxAttempts && IsTransient(exception))
            {
                var delay = TimeSpan.FromSeconds(Math.Min(attempt * 10, 30));
                logger.LogWarning(exception,
                    "Azure SQL was temporarily unavailable during startup. Retrying database seeding in {DelaySeconds} seconds (attempt {Attempt} of {MaxAttempts}).",
                    delay.TotalSeconds, attempt + 1, maxAttempts);
                await Task.Delay(delay, cancellationToken);
            }
        }
    }

    private async Task SeedOnceAsync(
        string? email,
        string? password,
        string? name,
        bool noCredentials,
        CancellationToken cancellationToken)
    {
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
        await SyncSystemRolePermissionsAsync(db, memberRole, defaultKeys, cancellationToken);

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
        var ownerPermissionKeys = await db.Permissions.Select(p => p.Key).ToListAsync(cancellationToken);
        await SyncSystemRolePermissionsAsync(db, ownerRole, ownerPermissionKeys, cancellationToken);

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

    private static async Task SyncSystemRolePermissionsAsync(
        TaskTrackerContext db,
        AccessRole role,
        IReadOnlyCollection<string> permissionKeys,
        CancellationToken cancellationToken)
    {
        var targetIds = await db.Permissions.AsNoTracking()
            .Where(permission => permissionKeys.Contains(permission.Key))
            .Select(permission => permission.Id)
            .ToListAsync(cancellationToken);
        var targetIdSet = targetIds.ToHashSet();
        var current = await db.RolePermissions
            .Where(link => link.RoleId == role.Id)
            .ToListAsync(cancellationToken);

        db.RolePermissions.RemoveRange(current.Where(link => !targetIdSet.Contains(link.PermissionId)));
        var currentIds = current.Select(link => link.PermissionId).ToHashSet();
        db.RolePermissions.AddRange(targetIds.Where(id => !currentIds.Contains(id))
            .Select(id => new RolePermission { RoleId = role.Id, PermissionId = id }));
        await db.SaveChangesAsync(cancellationToken);
    }

    private static bool IsTransient(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is SqlException sqlException &&
                sqlException.Number is -2 or 40613 or 40197 or 40501 or 10928 or 10929)
            {
                return true;
            }
        }

        return false;
    }
}
