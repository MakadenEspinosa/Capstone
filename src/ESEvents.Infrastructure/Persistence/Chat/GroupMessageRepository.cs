using Cassandra;
using ESEvents.Application.Chat;
using ESEvents.Infrastructure.Persistence.Cassandra;

namespace ESEvents.Infrastructure.Persistence.Chat;

public sealed class GroupMessageRepository(CassandraSessionFactory sessions) : IGroupMessageRepository
{
    public async Task SaveAsync(GroupMessageDto message, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var ttl = (int)Math.Ceiling((message.CreatedAtUtc.AddDays(30) - DateTimeOffset.UtcNow).TotalSeconds);
        if (ttl <= 0) throw new InvalidOperationException("Message retention has expired.");
        var session = await sessions.GetSessionAsync();
        var statement = new SimpleStatement(
            @"INSERT INTO chat_logs.messages_by_group
              (company_id, group_id, message_timestamp, message_id, sender_id, sender_name, content, created_at)
              VALUES (?, ?, ?, ?, ?, ?, ?, ?) USING TTL ?",
            message.CompanyId, message.GroupId, message.Timestamp, message.Id, message.SenderId,
            message.SenderName, message.Content, message.CreatedAtUtc, ttl);
        statement.SetConsistencyLevel(ConsistencyLevel.LocalQuorum);
        await session.ExecuteAsync(statement);
    }

    public async Task<IReadOnlyList<GroupMessageDto>> GetHistoryAsync(Guid companyId, Guid groupId,
        int limit, GroupMessageCursor? cursor, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var session = await sessions.GetSessionAsync();
        var query = @"SELECT * FROM chat_logs.messages_by_group WHERE company_id = ? AND group_id = ?";
        if (cursor is not null) query += " AND (message_timestamp, message_id) < (?, ?)";
        query += " LIMIT ?";
        var statement = cursor is null
            ? new SimpleStatement(query, companyId, groupId, limit)
            : new SimpleStatement(query, companyId, groupId, cursor.Timestamp, cursor.MessageId, limit);
        statement.SetConsistencyLevel(ConsistencyLevel.LocalQuorum);
        var result = await session.ExecuteAsync(statement);
        return result.Select(row => ToMessage(row, companyId, groupId)).ToArray();
    }

    public async Task<GroupMessageDto?> GetMessageAsync(Guid companyId, Guid groupId,
        long timestamp, Guid messageId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var session = await sessions.GetSessionAsync();
        var statement = new SimpleStatement(
            @"SELECT * FROM chat_logs.messages_by_group WHERE company_id = ? AND group_id = ?
              AND message_timestamp = ? AND message_id = ?", companyId, groupId, timestamp, messageId);
        statement.SetConsistencyLevel(ConsistencyLevel.LocalQuorum);
        var row = (await session.ExecuteAsync(statement)).SingleOrDefault();
        return row is null ? null : ToMessage(row, companyId, groupId);
    }

    private static GroupMessageDto ToMessage(Row row, Guid companyId, Guid groupId) =>
        new(row.GetValue<Guid>("message_id"), companyId, groupId,
            row.GetValue<Guid>("sender_id"), row.GetValue<string>("sender_name"), row.GetValue<string>("content"),
            row.GetValue<long>("message_timestamp"), row.GetValue<DateTimeOffset>("created_at"));

    public async Task<int> GetUnreadCountAsync(Guid companyId, Guid groupId, Guid userId,
        long afterTimestamp, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var session = await sessions.GetSessionAsync();
        var statement = new SimpleStatement(
            @"SELECT sender_id FROM chat_logs.messages_by_group
              WHERE company_id = ? AND group_id = ? AND message_timestamp > ?",
            companyId, groupId, afterTimestamp);
        statement.SetConsistencyLevel(ConsistencyLevel.LocalQuorum);
        var result = await session.ExecuteAsync(statement);
        return result.Count(row => row.GetValue<Guid>("sender_id") != userId);
    }
}
