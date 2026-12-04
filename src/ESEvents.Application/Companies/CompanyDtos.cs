namespace ESEvents.Application.Companies;

/// <summary>Company available to the authenticated user.</summary>
public sealed record CompanyDto(Guid Id, string Name, int MemberCount, string? CurrentUserRole = null);

/// <summary>Company member and their company-specific role.</summary>
public sealed record CompanyManagementMemberDto(Guid UserId, string FirstName, string LastName, string Role);

/// <summary>Company join code supplied by an unassigned account.</summary>
public sealed record JoinCompanyRequest(string Code);

/// <summary>Email of an unassigned account to add.</summary>
public sealed record AddCompanyMemberRequest(string Email);

/// <summary>Company administrator status to assign.</summary>
public sealed record ChangeCompanyRoleRequest(bool Administrator);

/// <summary>Existing company administrator to receive ownership.</summary>
public sealed record TransferCompanyOwnershipRequest(Guid UserId);

/// <summary>Company member available to start a chat with.</summary>
public sealed record CompanyMemberDto(Guid UserId, string FirstName, string LastName, string? ProfileImageUrl = null);

/// <summary>Request to create a company.</summary>
public sealed record CreateCompanyRequest(string Name);

/// <summary>Organizer choice for a sole-organizer event during member removal.</summary>
public sealed record EventOrganizerReplacement(Guid EventId, Guid UserId);

/// <summary>Event requiring a replacement organizer before a member can be removed.</summary>
public sealed record MemberRemovalRequirement(
    Guid EventId, string Title, DateTimeOffset Start, IReadOnlyList<CompanyMemberDto> EligibleOrganizers);

/// <summary>Replacement organizers selected while removing a company member.</summary>
public sealed record RemoveCompanyMemberRequest(IReadOnlyList<EventOrganizerReplacement> Replacements);

/// <summary>Request to assign a legacy record to a company.</summary>
public sealed record AssignLegacyRecordRequest(Guid CompanyId);
