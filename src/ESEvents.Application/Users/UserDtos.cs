using ESEvents.Domain.Users;

namespace ESEvents.Application.Users;

public sealed record RegisterUserRequest(string Email, string Password, string FirstName, string LastName);

public sealed record UpdateUserRequest(string FirstName, string LastName, string? PhoneNumber, string? Bio);

public sealed record CompanyUserDirectoryDto(
    Guid Id,
    string Email,
    string FirstName,
    string LastName,
    string? PhoneNumber,
    string Role,
    string? ProfileImageUrl);

public sealed record UserDto(
    Guid Id,
    string Email,
    string FirstName,
    string LastName,
    string? PhoneNumber,
    string? Bio,
    SystemRole SystemRole,
    UserStatus Status)
{
    public string? ProfileImageUrl { get; init; }

    public static UserDto From(User u) =>
        new(u.Id, u.Email.Value, u.Profile.FirstName, u.Profile.LastName, u.Profile.PhoneNumber, u.Profile.Bio, u.SystemRole, u.Status)
        {
            ProfileImageUrl = ProfileImageUrlFor(u)
        };

    public static string? ProfileImageUrlFor(User user) =>
        user.ProfileImageKey is null
            ? null
            : $"/api/users/{user.Id}/profile-image?v={user.UpdatedAtUtc?.Ticks ?? user.CreatedAtUtc.Ticks}";
}
