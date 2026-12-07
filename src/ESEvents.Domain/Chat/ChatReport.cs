using ESEvents.Domain.Common;

namespace ESEvents.Domain.Chat;

public sealed class ChatReport : Entity
{
    public Guid CompanyId { get; private set; }
    public Guid ReporterId { get; private set; }
    public Guid ReportedUserId { get; private set; }
    public string ReporterName { get; private set; } = string.Empty;
    public string ReportedUserName { get; private set; } = string.Empty;
    public string Description { get; private set; } = string.Empty;
    public string ExcerptsJson { get; private set; } = string.Empty;
    public Guid? GroupId { get; private set; }
    public string? GroupName { get; private set; }

    private ChatReport() { }

    public static ChatReport Create(Guid companyId, Guid reporterId, Guid reportedUserId,
        string reporterName, string reportedUserName, string description, string excerptsJson,
        Guid? groupId = null, string? groupName = null) => new()
    {
        CompanyId = companyId,
        ReporterId = reporterId,
        ReportedUserId = reportedUserId,
        ReporterName = reporterName,
        ReportedUserName = reportedUserName,
        Description = description,
        ExcerptsJson = excerptsJson,
        GroupId = groupId,
        GroupName = groupName
    };
}
