using ESEvents.Application.Companies;
using ESEvents.Domain.Companies;
using ESEvents.Domain.Users;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using ESEvents.Domain.Common;

namespace ESEvents.Infrastructure.Persistence.Companies;

internal sealed class CompanyRepository(AppDbContext db) : ICompanyRepository
{
    public Task<Company?> GetByCodeHashAsync(string hash, CancellationToken ct = default) =>
        db.Companies.Include(company => company.Members)
            .FirstOrDefaultAsync(company => company.MemberCodeHash == hash || company.AdminCodeHash == hash, ct);

    public async Task<Guid?> FindActiveUserByEmailAsync(string email, CancellationToken ct = default) =>
        await db.Users.Where(user => user.NormalizedEmail == email.Trim().ToUpperInvariant() && user.Status == UserStatus.Active)
            .Select(user => (Guid?)user.Id).FirstOrDefaultAsync(ct);

    public Task<bool> IsPlatformAdministratorAsync(Guid userId, CancellationToken ct = default) =>
        db.Users.AnyAsync(user => user.Id == userId && user.Status == UserStatus.Active &&
            user.SystemRole == SystemRole.Administrator, ct);
    public Task<Company?> GetByIdAsync(Guid companyId, CancellationToken ct = default) =>
        db.Companies.Include(company => company.Members)
            .FirstOrDefaultAsync(company => company.Id == companyId, ct);

    public async Task<IReadOnlyList<Company>> GetForUserAsync(Guid userId, CancellationToken ct = default) =>
        await db.Companies
            .Include(company => company.Members)
            .Where(company => company.Members.Any(member => member.UserId == userId))
            .OrderBy(company => company.Name)
            .ToArrayAsync(ct);

    public async Task<IReadOnlyList<CompanyMemberDto>> GetActiveMembersAsync(
        Guid companyId, Guid excludedUserId, CancellationToken ct = default)
    {
        var users = await db.Set<CompanyMember>()
            .Where(member => member.CompanyId == companyId && member.UserId != excludedUserId)
            .Join(db.Users.Where(user => user.Status == UserStatus.Active),
                member => member.UserId,
                user => user.Id,
                (_, user) => user)
            .OrderBy(user => user.LastName)
            .ThenBy(user => user.FirstName)
            .Select(user => new { user.Id, user.FirstName, user.LastName, user.ProfileImageKey, user.UpdatedAtUtc })
            .ToArrayAsync(ct);

        return users.Select(user => new CompanyMemberDto(
            user.Id,
            user.FirstName,
            user.LastName,
            user.ProfileImageKey is null
                ? null
                : $"/api/users/{user.Id}/profile-image?v={user.UpdatedAtUtc?.Ticks ?? 0}")).ToArray();
    }

    public Task<bool> IsMemberAsync(Guid companyId, Guid userId, CancellationToken ct = default) =>
        db.Set<CompanyMember>().AnyAsync(member =>
            member.CompanyId == companyId &&
            member.UserId == userId &&
            db.Users.Any(user => user.Id == userId && user.Status == UserStatus.Active), ct);

    public Task<CompanyRole?> GetRoleAsync(Guid companyId, Guid userId, CancellationToken ct = default) =>
        db.Set<CompanyMember>().AsNoTracking()
            .Where(member => member.CompanyId == companyId && member.UserId == userId)
            .Select(member => (CompanyRole?)member.Role).FirstOrDefaultAsync(ct);

    public async Task<IReadOnlyList<Guid>> LockMembersForShareAsync(
        Guid companyId, IReadOnlyCollection<Guid> userIds, CancellationToken ct = default)
    {
        var ids = userIds.Distinct().Order().ToArray();
        if (ids.Length == 0) return [];
        return await db.Set<CompanyMember>().FromSql($"""
            SELECT * FROM company_members
            WHERE "CompanyId" = {companyId} AND "UserId" = ANY ({ids})
            ORDER BY "UserId"
            FOR SHARE
            """).Select(member => member.UserId).ToArrayAsync(ct);
    }

    public async Task LockMemberForRemovalAsync(Guid companyId, Guid userId, CancellationToken ct = default)
    {
        await db.Set<CompanyMember>().FromSql($"""
            SELECT * FROM company_members
            WHERE "CompanyId" = {companyId} AND "UserId" = {userId}
            FOR UPDATE
            """).ToListAsync(ct);
    }

    public Task<bool> IsActiveUserAsync(Guid userId, CancellationToken ct = default) =>
        db.Users.AnyAsync(user => user.Id == userId && user.Status == UserStatus.Active, ct);

    public Task<bool> NameExistsAsync(string normalizedName, CancellationToken ct = default) =>
        db.Companies.AnyAsync(company => company.NormalizedName == normalizedName, ct);

    public async Task AddAsync(Company company, CancellationToken ct = default) =>
        await db.Companies.AddAsync(company, ct);

    public async Task SaveChangesAsync(CancellationToken ct = default)
    {
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException)
        {
            throw new DomainConflictException("The company was changed by another request. Reload and try again.");
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException pg &&
            pg.SqlState == PostgresErrorCodes.UniqueViolation && pg.ConstraintName == "IX_company_members_UserId")
        {
            throw new DomainConflictException("This account is already assigned to a company.");
        }
    }
}
