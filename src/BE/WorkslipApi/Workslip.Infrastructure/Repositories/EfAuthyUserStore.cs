using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Workslip.Application.Auth.Authy;
using Workslip.Domain;
using Workslip.Domain.Models;
using Workslip.Infrastructure.Schema;

namespace Workslip.Infrastructure.Repositories;

/// <summary>
/// The unscoped user reads and writes Authy admission needs before a Workslip
/// actor exists. Every write is narrow: create one row, or set the role of one
/// non-Superadmin row inside its own organization.
/// </summary>
public sealed class EfAuthyUserStore(SqlDbContext dbContext) : IAuthyUserStore
{
    public async Task<IReadOnlyList<UserDataRow>> FindByEntraIdAsync(string entraObjectId, CancellationToken cancellationToken)
    {
        var normalized = entraObjectId.Trim().ToLowerInvariant();
        return await dbContext.Users
            .AsNoTracking()
            .Where(user => user.EntraId.ToLower() == normalized)
            .OrderBy(user => user.Id)
            .Take(2)
            .ToListAsync(cancellationToken);
    }

    public async Task<AuthyUserCreateResult> CreateAsync(UserDataRow user, CancellationToken cancellationToken)
    {
        var entraId = user.EntraId.Trim().ToLowerInvariant();
        var email = user.Email.Trim().ToLowerInvariant();

        // Serializable keeps two simultaneous first logins of the same person from
        // both passing the "not there yet" check (the EntraId column has no unique
        // index). The EF in-memory provider has no transactions.
        await using var transaction = dbContext.Database.IsRelational()
            ? await dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken)
            : null;

        try
        {
            var existing = await dbContext.Users
                .AsNoTracking()
                .Where(row => row.EntraId.ToLower() == entraId)
                .OrderBy(row => row.Id)
                .FirstOrDefaultAsync(cancellationToken);
            if (existing is not null)
            {
                return new AuthyUserCreateResult(AuthyUserCreateStatus.AlreadyExists, existing);
            }

            var emailTaken = await dbContext.Users
                .AsNoTracking()
                .AnyAsync(
                    row => row.Email.Trim().ToLower() == email || row.EntraEmail.Trim().ToLower() == email,
                    cancellationToken);
            if (emailTaken)
            {
                return new AuthyUserCreateResult(AuthyUserCreateStatus.EmailInUse, null);
            }

            user.EntraId = entraId;
            user.Email = email;
            dbContext.Users.Add(user);
            await dbContext.SaveChangesAsync(cancellationToken);
            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken);
            }

            dbContext.Entry(user).State = EntityState.Detached;
            return new AuthyUserCreateResult(AuthyUserCreateStatus.Created, user);
        }
        catch (Exception exception) when (IsLockConflict(exception))
        {
            // Serializable range locks can deadlock two simultaneous first logins.
            // The loser writes nothing and the person can simply try again.
            dbContext.Entry(user).State = EntityState.Detached;
            return new AuthyUserCreateResult(AuthyUserCreateStatus.Busy, null);
        }
    }

    private static bool IsLockConflict(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            // 1205: chosen as deadlock victim. 1222: lock request time-out.
            if (current is SqlException sql && sql.Errors.Cast<SqlError>().Any(error => error.Number is 1205 or 1222))
            {
                return true;
            }
        }

        return false;
    }

    public async Task<bool> SetRoleAsync(
        Guid userId,
        Guid organizationId,
        string role,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken)
    {
        if (string.Equals(role, Roles.Superadmin, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Authy never grants Workslip Superadmin.", nameof(role));
        }

        var user = await dbContext.Users.FirstOrDefaultAsync(
            row => row.Id == userId
                && row.OrganizationId == organizationId
                && row.Role != Roles.Superadmin,
            cancellationToken);
        if (user is null)
        {
            return false;
        }

        user.Role = role;
        user.UpdatedAt = updatedAt;
        await dbContext.SaveChangesAsync(cancellationToken);
        dbContext.Entry(user).State = EntityState.Detached;
        return true;
    }

    public async Task<IReadOnlyList<AuthyOrganizationChoice>> GetOrganizationsAsync(
        IReadOnlyCollection<Guid> organizationIds,
        CancellationToken cancellationToken)
    {
        if (organizationIds.Count == 0)
        {
            return [];
        }

        var ids = organizationIds.Distinct().ToArray();
        return await dbContext.Organizations
            .AsNoTracking()
            .Where(organization => ids.Contains(organization.Id))
            .OrderBy(organization => organization.Name)
            .Select(organization => new AuthyOrganizationChoice(organization.Id, organization.Name))
            .ToListAsync(cancellationToken);
    }
}
