using System.Text.Json;
using ESEvents.Application.Companies;
using ESEvents.Domain.Chat;
using ESEvents.Domain.Companies;
using ESEvents.Application.Abstractions;

namespace ESEvents.Application.Chat;

public sealed class ChatReportService(
    IChatReportRepository reports,
    IChatRepository messages,
    IChatConversationRepository conversations,
    ICompanyRepository companies,
    IGroupConversationRepository groups,
    IGroupMessageRepository groupMessages,
    IUnitOfWork work) : IChatReportService
{
    public async Task SubmitAsync(Guid companyId, Guid reporterId, Guid reportedUserId, string description,
        IReadOnlyList<ReportMessageSelection> selections, CancellationToken ct = default)
    {
        await EnsureActiveMemberAsync(companyId, reporterId, ct);
        await EnsureActiveMemberAsync(companyId, reportedUserId, ct);
        ValidateInput(reporterId, reportedUserId, description, selections);

        var (user1, user2) = reporterId < reportedUserId
            ? (reporterId, reportedUserId) : (reportedUserId, reporterId);
        if (await conversations.GetAsync(companyId, user1, user2, ct) is null)
            throw new KeyNotFoundException("Conversation was not found.");

        var excerpts = new List<ChatReportExcerpt>();
        foreach (var selection in selections)
        {
            var message = await messages.GetMessageAsync(
                companyId, user1, user2, selection.Timestamp, selection.MessageId, ct);
            if (message is null || message.IsDeleted)
                throw new ArgumentException("A selected message is no longer available. Reload and try again.");
            excerpts.Add(new ChatReportExcerpt(message.Id, message.SenderId, message.CreatedAtUtc, message.Content));
        }
        await SaveReportAsync(companyId, reporterId, reportedUserId, description, excerpts, null, null, ct);
    }

    public async Task SubmitGroupAsync(Guid companyId, Guid groupId, Guid reporterId, Guid reportedUserId,
        string description, IReadOnlyList<ReportMessageSelection> selections, CancellationToken ct = default)
    {
        ValidateInput(reporterId, reportedUserId, description, selections);
        await work.ExecuteInTransactionAsync(async token =>
        {
            var locked = await companies.LockMembersForShareAsync(companyId, [reporterId, reportedUserId], token);
            if (locked.Count != 2) throw new UnauthorizedAccessException("Active company memberships are required.");
            await EnsureActiveMemberAsync(companyId, reporterId, token);
            await EnsureActiveMemberAsync(companyId, reportedUserId, token);
            var group = await groups.GetForUpdateAsync(companyId, groupId, token)
                ?? throw new KeyNotFoundException("Group was not found.");
            if (group.IsClosed || !group.Members.Any(member => member.UserId == reporterId) ||
                !group.Members.Any(member => member.UserId == reportedUserId))
                throw new UnauthorizedAccessException("Reporter and reported participant must be current group members.");
            var excerpts = new List<ChatReportExcerpt>();
            foreach (var selection in selections)
            {
                var message = await groupMessages.GetMessageAsync(companyId, groupId, selection.Timestamp, selection.MessageId, token);
                if (message is null)
                    throw new ArgumentException("A selected message is no longer available. Reload and try again.");
                excerpts.Add(new ChatReportExcerpt(message.Id, message.SenderId, message.CreatedAtUtc.UtcDateTime,
                    message.Content, message.SenderName));
            }
            await SaveReportAsync(companyId, reporterId, reportedUserId, description, excerpts, group.Id, group.Name, token);
        }, ct);
    }

    private static void ValidateInput(Guid reporterId, Guid reportedUserId, string description,
        IReadOnlyList<ReportMessageSelection> selections)
    {
        if (reporterId == reportedUserId) throw new ArgumentException("Cannot report yourself.");
        if (string.IsNullOrWhiteSpace(description) || description.Trim().Length > 2000)
            throw new ArgumentException("Enter a description of up to 2000 characters.");
        if (selections is null || selections.Count is < 1 or > 50 ||
            selections.Select(selection => selection.MessageId).Distinct().Count() != selections.Count)
            throw new ArgumentException("Select between 1 and 50 distinct messages.");

    }

    private async Task SaveReportAsync(Guid companyId, Guid reporterId, Guid reportedUserId, string description,
        IReadOnlyList<ChatReportExcerpt> excerpts, Guid? groupId, string? groupName, CancellationToken ct)
    {
        var members = await companies.GetActiveMembersAsync(companyId, Guid.Empty, ct);
        var reporter = members.FirstOrDefault(member => member.UserId == reporterId)
            ?? throw new UnauthorizedAccessException("Reporter is no longer an active company member.");
        var reported = members.FirstOrDefault(member => member.UserId == reportedUserId)
            ?? throw new UnauthorizedAccessException("Reported user is no longer an active company member.");
        await reports.AddAsync(ChatReport.Create(companyId, reporterId, reportedUserId,
            $"{reporter.FirstName} {reporter.LastName}".Trim(),
            $"{reported.FirstName} {reported.LastName}".Trim(),
            description.Trim(), JsonSerializer.Serialize(excerpts), groupId, groupName), ct);
    }

    public async Task<IReadOnlyList<ChatReportDto>> GetForReviewerAsync(
        Guid companyId, Guid reviewerId, CancellationToken ct = default)
    {
        await EnsureReviewerAsync(companyId, reviewerId, ct);
        var found = await reports.GetForReviewerAsync(companyId, reviewerId, ct);
        return found.Where(report => report.CompanyId == companyId && report.ReportedUserId != reviewerId)
            .Select(report => new ChatReportDto(report.Id, report.ReporterId, report.ReportedUserId, report.ReporterName, report.ReportedUserName,
            report.Description, report.CreatedAtUtc,
            JsonSerializer.Deserialize<List<ChatReportExcerpt>>(report.ExcerptsJson)
                ?? throw new InvalidOperationException("Report excerpts are invalid."), report.GroupName)).ToArray();
    }

    public async Task ResolveAsync(Guid companyId, Guid reviewerId, Guid reportId, CancellationToken ct = default)
    {
        await EnsureReviewerAsync(companyId, reviewerId, ct);
        if (!await reports.DeleteForReviewerAsync(companyId, reviewerId, reportId, ct))
            throw new KeyNotFoundException("Report was not found.");
    }

    private async Task EnsureActiveMemberAsync(Guid companyId, Guid userId, CancellationToken ct)
    {
        var memberships = await companies.GetForUserAsync(userId, ct);
        if (memberships.Count != 1 || memberships[0].Id != companyId ||
            !await companies.IsMemberAsync(companyId, userId, ct))
            throw new UnauthorizedAccessException("An active company membership is required.");
    }

    private async Task EnsureReviewerAsync(Guid companyId, Guid userId, CancellationToken ct)
    {
        await EnsureActiveMemberAsync(companyId, userId, ct);
        var role = await companies.GetRoleAsync(companyId, userId, ct);
        if (role is not (CompanyRole.Owner or CompanyRole.Administrator))
            throw new UnauthorizedAccessException("Company administrator access is required.");
    }
}
