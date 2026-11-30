using ESEvents.Domain.Common;

namespace ESEvents.Domain.Notifications;

public sealed class OutboxMessage : Entity
{
    public const int MaxAttempts = 5;
    public const int MaxSubjectLength = 200;
    public const int MaxErrorLength = 500;

    public string RecipientEmail { get; private set; } = null!;
    public string Subject { get; private set; } = null!;
    public string Body { get; private set; } = null!;
    public Guid? CompanyId { get; private set; }
    public Guid? RecipientUserId { get; private set; }
    public int Attempts { get; private set; }
    public DateTime NextAttemptAtUtc { get; private set; }
    public DateTime? SentAtUtc { get; private set; }
    public DateTime? FailedAtUtc { get; private set; }
    public string? LastError { get; private set; }

    public bool IsPending => SentAtUtc is null && FailedAtUtc is null;

    private OutboxMessage() { }

    public static OutboxMessage Create(string? recipientEmail, string? subject, string? body, Guid companyId, Guid recipientUserId)
    {
        if (string.IsNullOrWhiteSpace(recipientEmail)) throw new DomainException("A recipient is required.");
        if (string.IsNullOrWhiteSpace(subject)) throw new DomainException("A subject is required.");
        if (string.IsNullOrWhiteSpace(body)) throw new DomainException("A message body is required.");
        if (companyId == Guid.Empty || recipientUserId == Guid.Empty)
            throw new DomainException("A company and recipient account are required.");

        return new OutboxMessage
        {
            RecipientEmail = recipientEmail.Trim(),
            Subject = SanitizeSubject(subject),
            Body = body,
            CompanyId = companyId,
            RecipientUserId = recipientUserId,
            NextAttemptAtUtc = DateTime.UtcNow
        };
    }

    public void Cancel(string reason, DateTime nowUtc)
    {
        if (!IsPending) throw new DomainException("Only a pending notification can be canceled.");
        FailedAtUtc = nowUtc;
        LastError = reason.Length > MaxErrorLength ? reason[..MaxErrorLength] : reason;
        Touch();
    }

    public void MarkSent(DateTime nowUtc)
    {
        SentAtUtc = nowUtc;
        LastError = null;
        Touch();
    }

    public void MarkFailed(string error, DateTime nowUtc)
    {
        Attempts++;
        LastError = error.Length > MaxErrorLength ? error[..MaxErrorLength] : error;

        if (Attempts >= MaxAttempts)
            FailedAtUtc = nowUtc;
        else
            NextAttemptAtUtc = nowUtc.AddMinutes(Math.Pow(2, Attempts));

        Touch();
    }

    // Line breaks in a subject would let a crafted event title inject mail headers.
    private static string SanitizeSubject(string subject)
    {
        var singleLine = string.Join(' ', subject.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)).Trim();
        return singleLine.Length > MaxSubjectLength ? singleLine[..MaxSubjectLength] : singleLine;
    }
}
