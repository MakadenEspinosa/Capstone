using ESEvents.Application.Abstractions;
using ESEvents.Application.Companies;
using ESEvents.Application.Users;
using ESEvents.Domain.Common;
using ESEvents.Domain.Departments;
using ESEvents.Domain.Companies;

namespace ESEvents.Application.Departments;

public sealed class DepartmentService(
    IDepartmentRepository departments,
    IUserRepository users,
    ICompanyRepository companies,
    IUnitOfWork uow) : IDepartmentService
{
    public async Task<IReadOnlyList<DepartmentDto>> GetForCompanyAsync(Guid companyId, Guid requesterId, CancellationToken ct = default)
    {
        if (!await companies.IsMemberAsync(companyId, requesterId, ct))
            throw new UnauthorizedAccessException("An active company membership is required.");
        return (await departments.GetForCompanyAsync(companyId, ct)).Select(DepartmentDto.From).ToArray();
    }

    public async Task<IReadOnlyList<DepartmentDto>> GetForUserAsync(Guid userId, Guid requesterId, CancellationToken ct = default)
    {
        var company = await GetCompanyAsync(requesterId, false, ct);
        if (userId != requesterId)
        {
            EnsureManager(company, requesterId);
            if (!company.Members.Any(m => m.UserId == userId))
                throw new UnauthorizedAccessException("The user is not a member of your company.");
        }
        return (await departments.GetForUserAsync(userId, ct))
            .Where(d => d.CompanyId == company.Id).Select(DepartmentDto.From).ToArray();
    }

    public async Task<IReadOnlyList<DepartmentDto>> SetForUserAsync(
        Guid userId,
        Guid requesterId,
        IReadOnlyCollection<Guid> departmentIds,
        CancellationToken ct = default)
    {
        IReadOnlyList<DepartmentDto> result = [];
        await uow.ExecuteInTransactionAsync(async token =>
        {
            var company = await GetCompanyAsync(requesterId, true, token);
            await LockMembersAsync(company.Id, [requesterId, userId], token);
            await EnsureManagerRoleAsync(company.Id, requesterId, token);
            await EnsureCompanyMemberAsync(company.Id, userId, token);
            var user = await users.GetByIdAsync(userId, token) ?? throw new DomainException("User not found.");
            if (!user.IsActive) throw new DomainException("Only active users can be assigned to departments.");

            var requestedIds = departmentIds.ToHashSet();
            if (requestedIds.Contains(Guid.Empty)) throw new DomainException("Department id cannot be empty.");

            var currentDepartments = (await departments.GetForUserAsync(userId, token))
                .Where(d => d.CompanyId == company.Id).ToArray();
            var currentById = currentDepartments.ToDictionary(d => d.Id);
            var requestedDepartments = new Dictionary<Guid, Department>();

            foreach (var departmentId in requestedIds)
            {
                if (currentById.TryGetValue(departmentId, out var currentDepartment))
                {
                    requestedDepartments.Add(departmentId, currentDepartment);
                    continue;
                }

                var department = await departments.GetByIdAsync(departmentId, token)
                    ?? throw new DomainException("One or more selected departments no longer exist.");
                if (department.CompanyId != company.Id)
                    throw new DomainException("One or more selected departments do not belong to your company.");
                requestedDepartments.Add(departmentId, department);
            }

            foreach (var department in currentDepartments.Where(d => !requestedIds.Contains(d.Id)))
                department.RemoveMember(userId);
            foreach (var department in requestedDepartments.Values.Where(d => !currentById.ContainsKey(d.Id)))
                department.AddMember(userId);

            await uow.SaveChangesAsync(token);
            result = (await departments.GetForUserAsync(userId, token))
                .Where(d => d.CompanyId == company.Id).Select(DepartmentDto.From).ToArray();
        }, ct);
        return result;
    }

    public async Task<DepartmentDetailDto?> GetAsync(Guid id, Guid requesterId, CancellationToken ct = default)
    {
        var company = await GetCompanyAsync(requesterId, false, ct);
        var department = await departments.GetByIdAsync(id, ct);
        return department is null || department.CompanyId != company.Id ? null : await ToDetailAsync(department, ct);
    }

    public async Task<DepartmentDetailDto> CreateAsync(Guid requesterId, CreateDepartmentRequest request, CancellationToken ct = default)
    {
        DepartmentDetailDto? result = null;
        await uow.ExecuteInTransactionAsync(async token =>
        {
            var company = await GetCompanyAsync(requesterId, true, token);
            await EnsureManagerLockedAsync(company.Id, requesterId, token);
            var department = Department.Create(request.Name, request.Description, company.Id, request.Color);
            await EnsureNameAvailableAsync(department, token);
            await departments.AddAsync(department, token);
            await uow.SaveChangesAsync(token);
            result = await ToDetailAsync(department, token);
        }, ct);
        return result!;
    }

    public async Task<DepartmentDetailDto?> UpdateAsync(Guid id, Guid requesterId, UpdateDepartmentRequest request, CancellationToken ct = default)
    {
        DepartmentDetailDto? result = null;
        await uow.ExecuteInTransactionAsync(async token =>
        {
            var company = await GetCompanyAsync(requesterId, true, token);
            await EnsureManagerLockedAsync(company.Id, requesterId, token);
            var department = await departments.GetByIdAsync(id, token);
            if (department is null || department.CompanyId != company.Id) return;
            department.Update(request.Name, request.Description, request.Color);
            await EnsureNameAvailableAsync(department, token);
            await uow.SaveChangesAsync(token);
            result = await ToDetailAsync(department, token);
        }, ct);
        return result;
    }

    public async Task<bool> DeleteAsync(Guid id, Guid requesterId, CancellationToken ct = default)
    {
        var deleted = false;
        await uow.ExecuteInTransactionAsync(async token =>
        {
            var company = await GetCompanyAsync(requesterId, true, token);
            await EnsureManagerLockedAsync(company.Id, requesterId, token);
            var department = await departments.GetByIdAsync(id, token);
            if (department is null || department.CompanyId != company.Id) return;
            await departments.RemoveAsync(department, token);
            await uow.SaveChangesAsync(token);
            deleted = true;
        }, ct);
        return deleted;
    }

    public async Task<DepartmentDetailDto?> AddMemberAsync(Guid departmentId, Guid userId, Guid requesterId, CancellationToken ct = default)
    {
        DepartmentDetailDto? result = null;
        await uow.ExecuteInTransactionAsync(async token =>
        {
            var company = await GetCompanyAsync(requesterId, true, token);
            await LockMembersAsync(company.Id, [requesterId, userId], token);
            await EnsureManagerRoleAsync(company.Id, requesterId, token);
            var department = await departments.GetByIdAsync(departmentId, token);
            if (department is null || department.CompanyId != company.Id) return;
            await EnsureCompanyMemberAsync(company.Id, userId, token);
            var user = await users.GetByIdAsync(userId, token) ?? throw new DomainException("User not found.");
            if (!user.IsActive) throw new DomainException("Only active users can be added to a department.");
            department.AddMember(userId);
            await uow.SaveChangesAsync(token);
            result = await ToDetailAsync(department, token);
        }, ct);
        return result;
    }

    public async Task<DepartmentDetailDto?> RemoveMemberAsync(Guid departmentId, Guid userId, Guid requesterId, CancellationToken ct = default)
    {
        DepartmentDetailDto? result = null;
        await uow.ExecuteInTransactionAsync(async token =>
        {
            var company = await GetCompanyAsync(requesterId, true, token);
            await EnsureManagerLockedAsync(company.Id, requesterId, token);
            var department = await departments.GetByIdAsync(departmentId, token);
            if (department is null || department.CompanyId != company.Id) return;
            department.RemoveMember(userId);
            await uow.SaveChangesAsync(token);
            result = await ToDetailAsync(department, token);
        }, ct);
        return result;
    }

    private async Task EnsureNameAvailableAsync(Department department, CancellationToken ct)
    {
        if (await departments.NameExistsAsync(department.CompanyId!.Value, department.NormalizedName, department.Id, ct))
            throw new DomainException("A department with this name already exists.");
    }

    private async Task<Company> GetCompanyAsync(Guid requesterId, bool manager, CancellationToken ct)
    {
        if (!await companies.IsActiveUserAsync(requesterId, ct))
            throw new UnauthorizedAccessException("An active company membership is required.");
        var memberships = await companies.GetForUserAsync(requesterId, ct);
        if (memberships.Count != 1)
            throw new UnauthorizedAccessException("An active company membership is required.");
        var company = memberships[0];
        if (manager) EnsureManager(company, requesterId);
        return company;
    }

    private static void EnsureManager(Company company, Guid requesterId)
    {
        var role = company.Members.Single(m => m.UserId == requesterId).Role;
        if (role is not (CompanyRole.Owner or CompanyRole.Administrator))
            throw new UnauthorizedAccessException("Company administrator access is required.");
    }

    private async Task EnsureCompanyMemberAsync(Guid companyId, Guid userId, CancellationToken ct)
    {
        if (!await companies.IsMemberAsync(companyId, userId, ct))
            throw new DomainException("The user must be an active member of your company.");
    }

    private async Task EnsureManagerLockedAsync(Guid companyId, Guid requesterId, CancellationToken ct)
    {
        await LockMembersAsync(companyId, [requesterId], ct);
        await EnsureManagerRoleAsync(companyId, requesterId, ct);
    }

    private async Task EnsureManagerRoleAsync(Guid companyId, Guid requesterId, CancellationToken ct)
    {
        var role = await companies.GetRoleAsync(companyId, requesterId, ct);
        if (role is not (CompanyRole.Owner or CompanyRole.Administrator))
            throw new UnauthorizedAccessException("Company administrator access is required.");
    }

    private async Task LockMembersAsync(Guid companyId, IReadOnlyCollection<Guid> userIds, CancellationToken ct)
    {
        var required = userIds.Distinct().Order().ToArray();
        var locked = await companies.LockMembersForShareAsync(companyId, required, ct);
        if (locked.Count != required.Length)
            throw new UnauthorizedAccessException("All selected accounts must remain active company members.");
        foreach (var userId in required)
            await EnsureCompanyMemberAsync(companyId, userId, ct);
    }

    private async Task<DepartmentDetailDto> ToDetailAsync(Department department, CancellationToken ct)
    {
        var memberIds = new List<Guid>();
        foreach (var member in department.Members)
            if (await companies.IsMemberAsync(department.CompanyId!.Value, member.UserId, ct))
                memberIds.Add(member.UserId);
        var memberUsers = memberIds.Count == 0
            ? []
            : await users.GetByIdsAsync(memberIds, ct);

        var members = memberUsers
            .OrderBy(u => u.Profile.LastName)
            .ThenBy(u => u.Profile.FirstName)
            .Select(u => new DepartmentMemberDto(u.Id, u.Email.Value, u.Profile.FirstName, u.Profile.LastName))
            .ToArray();

        return new DepartmentDetailDto(department.Id, department.Name, department.Description, members, department.Color);
    }
}
