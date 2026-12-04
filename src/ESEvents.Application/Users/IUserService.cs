namespace ESEvents.Application.Users;

public interface IUserService
{
    Task<UserDto> RegisterAsync(RegisterUserRequest request, CancellationToken ct = default);
    Task<IReadOnlyList<UserDto>> GetForCompanyAsync(Guid requesterId, CancellationToken ct = default);
    Task<IReadOnlyList<CompanyUserDirectoryDto>> GetCompanyDirectoryAsync(Guid requesterId, CancellationToken ct = default);
    Task<UserDto?> GetAsync(Guid id, Guid requesterId, CancellationToken ct = default);
    Task<UserDto?> UpdateAsync(Guid id, Guid requesterId, UpdateUserRequest request, CancellationToken ct = default);
    Task<string?> GetProfileImageKeyAsync(Guid id, Guid requesterId, CancellationToken ct = default);
    Task<UserDto?> UpdateProfileImageKeyAsync(Guid id, Guid requesterId, string? profileImageKey, CancellationToken ct = default);
    Task<bool> DeleteAsync(Guid id, Guid requesterId, CancellationToken ct = default);
    Task SuspendAsync(Guid id, Guid requesterId, CancellationToken ct = default);
    Task ReinstateAsync(Guid id, Guid requesterId, CancellationToken ct = default);
}
