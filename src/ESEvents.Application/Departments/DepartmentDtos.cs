using ESEvents.Domain.Departments;

namespace ESEvents.Application.Departments;

public sealed record CreateDepartmentRequest(string Name, string? Description, string? Color = null);

public sealed record UpdateDepartmentRequest(string Name, string? Description, string? Color = null);

public sealed record DepartmentDto(Guid Id, string Name, string? Description, int MemberCount, string Color = Department.DefaultColor)
{
    public static DepartmentDto From(Department d) => new(d.Id, d.Name, d.Description, d.Members.Count, d.Color);
}

public sealed record DepartmentMemberDto(Guid UserId, string Email, string FirstName, string LastName);

public sealed record DepartmentCalendarInfo(string Name, string Color);

public sealed record DepartmentDetailDto(
    Guid Id,
    string Name,
    string? Description,
    IReadOnlyList<DepartmentMemberDto> Members,
    string Color = Department.DefaultColor);
