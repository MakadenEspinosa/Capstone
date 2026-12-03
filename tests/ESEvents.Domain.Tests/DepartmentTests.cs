using ESEvents.Domain.Common;
using ESEvents.Domain.Departments;

namespace ESEvents.Domain.Tests;

public class DepartmentTests
{
    [Fact]
    public void Create_StoresCompanyWhenProvided()
    {
        var companyId = Guid.NewGuid();
        var department = Department.Create("Sales", companyId: companyId);
        Assert.Equal(companyId, department.CompanyId);
        department.Update("Marketing", null);
        Assert.Equal(companyId, department.CompanyId);
    }

    [Fact]
    public void Create_RejectsEmptyCompanyId() =>
        Assert.Throws<DomainException>(() => Department.Create("Sales", companyId: Guid.Empty));

    [Fact]
    public void Create_WithoutCompanyRemainsUnassigned() =>
        Assert.Null(Department.Create("Sales").CompanyId);

    [Fact]
    public void Create_TrimsAndNormalizesName()
    {
        var department = Department.Create("  Human Resources ", "  People ops ");

        Assert.Equal("Human Resources", department.Name);
        Assert.Equal("HUMAN RESOURCES", department.NormalizedName);
        Assert.Equal("People ops", department.Description);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Create_RequiresName(string? name) =>
        Assert.Throws<DomainException>(() => Department.Create(name));

    [Fact]
    public void Create_RejectsTooLongName() =>
        Assert.Throws<DomainException>(() => Department.Create(new string('x', Department.MaxNameLength + 1)));

    [Fact]
    public void Update_ChangesDetails()
    {
        var department = Department.Create("Sales");

        department.Update("Marketing", null);

        Assert.Equal("MARKETING", department.NormalizedName);
        Assert.Null(department.Description);
        Assert.NotNull(department.UpdatedAtUtc);
    }

    [Fact]
    public void CreateAndUpdate_NormalizeCalendarColorAndPreserveItWhenOmitted()
    {
        var department = Department.Create("Sales", color: "#a1b2c3");

        Assert.Equal("#A1B2C3", department.Color);

        department.Update("Marketing", null, "#D4E5F6");
        Assert.Equal("#D4E5F6", department.Color);

        department.Update("Operations", null);
        Assert.Equal("#D4E5F6", department.Color);
    }

    [Theory]
    [InlineData("red")]
    [InlineData("#12345")]
    [InlineData("#12345G")]
    public void Create_RejectsInvalidCalendarColor(string color) =>
        Assert.Throws<DomainException>(() => Department.Create("Sales", color: color));

    [Fact]
    public void AddMember_RejectsDuplicates()
    {
        var department = Department.Create("Sales");
        var userId = Guid.NewGuid();
        department.AddMember(userId);

        Assert.Single(department.Members);
        Assert.Throws<DomainException>(() => department.AddMember(userId));
    }

    [Fact]
    public void RemoveMember_RemovesOnlyThatMember()
    {
        var department = Department.Create("Sales");
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        department.AddMember(first);
        department.AddMember(second);

        department.RemoveMember(first);

        Assert.Equal(second, Assert.Single(department.Members).UserId);
        Assert.Throws<DomainException>(() => department.RemoveMember(first));
    }
}
