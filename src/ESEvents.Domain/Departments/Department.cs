using ESEvents.Domain.Common;

namespace ESEvents.Domain.Departments;

public sealed class Department : Entity
{
    public const int MaxNameLength = 100;
    public const int MaxDescriptionLength = 500;
    public const string DefaultColor = "#52616B";

    private readonly List<DepartmentMember> _members = [];

    public string Name { get; private set; } = null!;
    public string NormalizedName { get; private set; } = null!;
    public string? Description { get; private set; }
    public string Color { get; private set; } = DefaultColor;
    public Guid? CompanyId { get; private set; }
    public IReadOnlyCollection<DepartmentMember> Members => _members;

    private Department() { }

    public static Department Create(string? name, string? description = null, Guid? companyId = null, string? color = null)
    {
        if (companyId == Guid.Empty) throw new DomainException("Company id cannot be empty.");
        var department = new Department { CompanyId = companyId };
        department.SetDetails(name, description, color);
        return department;
    }

    public static string Normalize(string name) => name.Trim().ToUpperInvariant();

    public void Update(string? name, string? description, string? color = null)
    {
        SetDetails(name, description, color);
        Touch();
    }

    public void AssignCompany(Guid companyId)
    {
        if (companyId == Guid.Empty) throw new DomainException("Company id cannot be empty.");
        if (CompanyId is not null) throw new DomainConflictException("The department is already assigned to a company.");
        CompanyId = companyId;
        Touch();
    }

    public void AddMember(Guid userId)
    {
        if (userId == Guid.Empty) throw new DomainException("A user is required.");
        if (_members.Any(m => m.UserId == userId))
            throw new DomainException("User is already a member of this department.");

        _members.Add(new DepartmentMember(Id, userId));
        Touch();
    }

    public void RemoveMember(Guid userId)
    {
        var member = _members.FirstOrDefault(m => m.UserId == userId)
            ?? throw new DomainException("User is not a member of this department.");

        _members.Remove(member);
        Touch();
    }

    private void SetDetails(string? name, string? description, string? color)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new DomainException("Department name is required.");
        var trimmedName = name.Trim();
        if (trimmedName.Length > MaxNameLength)
            throw new DomainException($"Department name cannot exceed {MaxNameLength} characters.");

        var trimmedDescription = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        if (trimmedDescription is { Length: > MaxDescriptionLength })
            throw new DomainException($"Department description cannot exceed {MaxDescriptionLength} characters.");
        var normalizedColor = color is null ? Color : color.Trim().ToUpperInvariant();
        if (normalizedColor.Length != 7 ||
            normalizedColor[0] != '#' ||
            !normalizedColor.AsSpan(1).ToString().All(Uri.IsHexDigit))
            throw new DomainException("Department color must be a six-digit hex value, such as #52616B.");

        Name = trimmedName;
        NormalizedName = Normalize(trimmedName);
        Description = trimmedDescription;
        Color = normalizedColor;
    }
}
