namespace ESEvents.Application.Companies;

public interface ICompanyAccessRevoker
{
    Task RevokeAsync(Guid companyId, Guid userId, CancellationToken ct = default);
}
