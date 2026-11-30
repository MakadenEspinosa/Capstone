using ESEvents.Application.Abstractions;
using ESEvents.Application.Companies;
using ESEvents.Domain.Common;
using ESEvents.Domain.Users;

namespace ESEvents.Application.Users;

public sealed class UserService(IUserRepository users, IPasswordHasher hasher, IUnitOfWork uow, ICompanyRepository companies) : IUserService
{
    public async Task<UserDto> RegisterAsync(RegisterUserRequest request, CancellationToken ct = default)
    {
        var email = Email.Create(request.Email);
        if (await users.EmailExistsAsync(email, ct))
            throw new DomainException("Email is already registered.");
        if (string.IsNullOrWhiteSpace(request.Password) || request.Password.Length < 8)
            throw new DomainException("Password must be at least 8 characters.");

        var profile = UserProfile.Create(request.FirstName, request.LastName);
        var user = User.Register(email, hasher.Hash(request.Password), profile);

        await users.AddAsync(user, ct);
        await uow.SaveChangesAsync(ct);
        return UserDto.From(user);
    }

    public async Task<UserDto?> GetAsync(Guid id, Guid requesterId, CancellationToken ct = default)
    {
        await EnsureCanManageAsync(id, requesterId, ct);
        var user = await users.GetByIdAsync(id, ct);
        return user is null ? null : UserDto.From(user);
    }

    public async Task<IReadOnlyList<UserDto>> GetForCompanyAsync(Guid requesterId, CancellationToken ct = default)
    {
        var company = await GetCompanyAsync(requesterId, ct);
        var role = company.Members.Single(m => m.UserId == requesterId).Role;
        if (role is not (ESEvents.Domain.Companies.CompanyRole.Owner or ESEvents.Domain.Companies.CompanyRole.Administrator))
            throw new UnauthorizedAccessException("Company administrator access is required.");
        var ids = company.Members.Select(m => m.UserId).ToArray();
        var results = await users.GetByIdsAsync(ids, ct);
        return results.Select(UserDto.From).ToArray();
    }

    public async Task<UserDto?> UpdateAsync(Guid id, Guid requesterId, UpdateUserRequest request, CancellationToken ct = default)
    {
        await EnsureCanManageAsync(id, requesterId, ct);
        var user = await users.GetByIdAsync(id, ct);
        if (user is null) return null;

        user.UpdateProfile(UserProfile.Create(request.FirstName, request.LastName, request.PhoneNumber, request.Bio));
        await users.UpdateAsync(user, ct);
        await uow.SaveChangesAsync(ct);
        return UserDto.From(user);
    }

    public async Task<bool> DeleteAsync(Guid id, Guid requesterId, CancellationToken ct = default)
    {
        await EnsureCanManageAsync(id, requesterId, ct);
        var memberships = await companies.GetForUserAsync(id, ct);
        if (memberships.Any(company => company.Members.Any(member => member.UserId == id && member.Role == ESEvents.Domain.Companies.CompanyRole.Owner)))
            throw new DomainConflictException("Transfer company ownership before deleting this account.");
        if (memberships.Count > 0)
            throw new DomainConflictException("Account deletion is unavailable for company members until safe removal is implemented.");
        var deleted = await users.DeleteAsync(id, ct);
        if (!deleted)
            return false;

        await uow.SaveChangesAsync(ct);
        return true;
    }

    public async Task SuspendAsync(Guid id, Guid requesterId, CancellationToken ct = default)
    {
        await EnsureCanManageAsync(id, requesterId, ct);
        var memberships = await companies.GetForUserAsync(id, ct);
        if (memberships.Any(company => company.Members.Any(member => member.UserId == id && member.Role == ESEvents.Domain.Companies.CompanyRole.Owner)))
            throw new DomainConflictException("Transfer company ownership before suspending this account.");
        if (memberships.Count > 0)
            throw new DomainConflictException("Suspension is unavailable for company members until live access revocation is implemented.");
        await MutateAsync(id, u => u.Suspend(), ct);
    }
    public async Task ReinstateAsync(Guid id, Guid requesterId, CancellationToken ct = default)
    {
        await EnsureCanManageAsync(id, requesterId, ct);
        await MutateAsync(id, u => u.Reinstate(), ct);
    }

    private async Task<ESEvents.Domain.Companies.Company> GetCompanyAsync(Guid requesterId, CancellationToken ct)
    {
        if (!await companies.IsActiveUserAsync(requesterId, ct))
            throw new UnauthorizedAccessException("An active account is required.");
        var memberships = await companies.GetForUserAsync(requesterId, ct);
        if (memberships.Count != 1)
            throw new UnauthorizedAccessException("An active company membership is required.");
        return memberships[0];
    }

    private async Task EnsureCanManageAsync(Guid targetId, Guid requesterId, CancellationToken ct)
    {
        if (targetId == requesterId && await companies.IsActiveUserAsync(requesterId, ct)) return;
        var company = await GetCompanyAsync(requesterId, ct);
        var role = company.Members.Single(m => m.UserId == requesterId).Role;
        if (role is not (ESEvents.Domain.Companies.CompanyRole.Owner or ESEvents.Domain.Companies.CompanyRole.Administrator) ||
            !company.Members.Any(m => m.UserId == targetId))
            throw new UnauthorizedAccessException("You do not have access to this account.");
    }
    private async Task MutateAsync(Guid id, Action<User> action, CancellationToken ct)
    {
        var user = await users.GetByIdAsync(id, ct) ?? throw new DomainException("User not found.");
        action(user);
        await users.UpdateAsync(user, ct);
        await uow.SaveChangesAsync(ct);
    }
}
