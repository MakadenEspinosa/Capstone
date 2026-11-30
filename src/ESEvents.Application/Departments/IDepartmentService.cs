namespace ESEvents.Application.Departments;

public interface IDepartmentService
{
    Task<IReadOnlyList<DepartmentDto>> GetForCompanyAsync(Guid companyId, Guid requesterId, CancellationToken ct = default);
    Task<IReadOnlyList<DepartmentDto>> GetForUserAsync(Guid userId, Guid requesterId, CancellationToken ct = default);
    Task<IReadOnlyList<DepartmentDto>> SetForUserAsync(Guid userId, Guid requesterId, IReadOnlyCollection<Guid> departmentIds, CancellationToken ct = default);
    Task<DepartmentDetailDto?> GetAsync(Guid id, Guid requesterId, CancellationToken ct = default);
    Task<DepartmentDetailDto> CreateAsync(Guid requesterId, CreateDepartmentRequest request, CancellationToken ct = default);
    Task<DepartmentDetailDto?> UpdateAsync(Guid id, Guid requesterId, UpdateDepartmentRequest request, CancellationToken ct = default);
    Task<bool> DeleteAsync(Guid id, Guid requesterId, CancellationToken ct = default);
    Task<DepartmentDetailDto?> AddMemberAsync(Guid departmentId, Guid userId, Guid requesterId, CancellationToken ct = default);
    Task<DepartmentDetailDto?> RemoveMemberAsync(Guid departmentId, Guid userId, Guid requesterId, CancellationToken ct = default);
}
