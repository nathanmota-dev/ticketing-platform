using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ticketing_platform.Common;
using ticketing_platform.DTOs;
using ticketing_platform.Models;
using ticketing_platform.Repositories;
using ticketing_platform.Services;
using ticketing_platform.Services.Security;

namespace TicketingPlatform.Tests.Services;

public class UserServiceTests
{
    private static readonly Role Admin = Role.Defined.Single(r => r.Name == Role.Names.Admin);
    private static readonly Role Organizer = Role.Defined.Single(r => r.Name == Role.Names.Organizer);
    private static readonly Role Customer = Role.Defined.Single(r => r.Name == Role.Names.Customer);

    private readonly Mock<IUserRepository> _users = new();
    private readonly Mock<IRoleRepository> _roles = new();
    private readonly Mock<ISessionRepository> _sessions = new();
    private readonly Mock<IPasswordHasher> _hasher = new();
    private readonly UserService _service;

    public UserServiceTests()
    {
        _hasher.Setup(h => h.Hash(It.IsAny<string>())).Returns<string>(p => $"hashed:{p}");

        // By default, every role name that exists in Role.Defined resolves.
        _roles
            .Setup(r => r.GetByNamesAsync(It.IsAny<IEnumerable<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IEnumerable<string> names, CancellationToken _) =>
                Role.Defined.Where(r => names.Contains(r.Name)).ToList());

        _service = new UserService(_users.Object, _roles.Object, _sessions.Object, _hasher.Object, NullLogger<UserService>.Instance);
    }

    private static User ExistingUser(params Role[] roles) => new()
    {
        Name = "Maria",
        Email = "maria@example.com",
        PasswordHash = "old-hash",
        Roles = roles.ToList()
    };

    private void GivenUser(User user) =>
        _users.Setup(u => u.GetByIdAsync(user.Id, It.IsAny<CancellationToken>())).ReturnsAsync(user);

    private static CreateUserRequest ValidCreateRequest(params string[] roles) => new()
    {
        Name = "  Maria Silva  ",
        Email = "  Maria@Example.COM ",
        Password = "s3nha-forte",
        Roles = roles.Length > 0 ? roles.ToList() : [Role.Names.Customer]
    };

    // ---- GetById ----

    [Fact]
    public async Task GetById_ReturnsUser_WhenItExists()
    {
        var user = ExistingUser(Customer);
        GivenUser(user);

        var result = await _service.GetByIdAsync(user.Id);

        Assert.True(result.IsSuccess);
        Assert.Equal(user.Id, result.Data!.Id);
        Assert.Equal(["customer"], result.Data.Roles);
    }

    [Fact]
    public async Task GetById_FailsWithUserNotFound_WhenItDoesNotExist()
    {
        var result = await _service.GetByIdAsync(Guid.NewGuid());

        Assert.Equal(ErrorCode.UserNotFound, result.Error);
    }

    // ---- List ----

    [Fact]
    public async Task List_SkipsPreviousPages_AndReturnsTotal()
    {
        _users
            .Setup(u => u.ListAsync("ma", 20, 10, It.IsAny<CancellationToken>()))
            .ReturnsAsync(([ExistingUser(Customer)], 21));

        var result = await _service.ListAsync(new UserQuery { Search = "ma", Page = 3, PageSize = 10 });

        Assert.True(result.IsSuccess);
        Assert.Single(result.Data!.Items);
        Assert.Equal(21, result.Data.Total);
        Assert.Equal(3, result.Data.Page);
        Assert.Equal(10, result.Data.PageSize);
    }

    // ---- Create ----

    [Fact]
    public async Task Create_HashesPassword_NormalizesFields_AndSaves()
    {
        User? added = null;
        _users.Setup(u => u.Add(It.IsAny<User>())).Callback<User>(u => added = u);

        var result = await _service.CreateAsync(ValidCreateRequest());

        Assert.True(result.IsSuccess);
        Assert.NotNull(added);
        Assert.Equal("Maria Silva", added.Name);
        Assert.Equal("maria@example.com", added.Email);
        Assert.Equal("hashed:s3nha-forte", added.PasswordHash);
        Assert.Equal([Customer], added.Roles);
        _users.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Create_FailsWithEmailAlreadyInUse_AndDoesNotSave()
    {
        _users
            .Setup(u => u.EmailExistsAsync("maria@example.com", null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var result = await _service.CreateAsync(ValidCreateRequest());

        Assert.Equal(ErrorCode.EmailAlreadyInUse, result.Error);
        _users.Verify(u => u.Add(It.IsAny<User>()), Times.Never);
        _users.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData("superuser")]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Create_FailsWithInvalidRoles_WhenARoleIsUnknownOrBlank(string role)
    {
        var result = await _service.CreateAsync(ValidCreateRequest(Role.Names.Customer, role));

        Assert.Equal(ErrorCode.InvalidRoles, result.Error);
        _users.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Create_TreatsRoleNamesCaseInsensitively_AndIgnoresDuplicates()
    {
        User? added = null;
        _users.Setup(u => u.Add(It.IsAny<User>())).Callback<User>(u => added = u);

        var result = await _service.CreateAsync(ValidCreateRequest("Customer", "customer", " ORGANIZER "));

        Assert.True(result.IsSuccess);
        Assert.Equal(["customer", "organizer"], added!.Roles.Select(r => r.Name).Order());
    }

    // ---- Update ----

    [Fact]
    public async Task Update_FailsWithUserNotFound_WhenItDoesNotExist()
    {
        var request = new UpdateUserRequest { Name = "X", Email = "x@example.com", Roles = [Role.Names.Customer] };

        var result = await _service.UpdateAsync(Guid.NewGuid(), request);

        Assert.Equal(ErrorCode.UserNotFound, result.Error);
    }

    [Fact]
    public async Task Update_FailsWithEmailAlreadyInUse_WhenAnotherUserHasTheEmail()
    {
        var user = ExistingUser(Customer);
        GivenUser(user);
        _users
            .Setup(u => u.EmailExistsAsync("other@example.com", user.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var request = new UpdateUserRequest { Name = "Maria", Email = "Other@example.com", Roles = [Role.Names.Customer] };
        var result = await _service.UpdateAsync(user.Id, request);

        Assert.Equal(ErrorCode.EmailAlreadyInUse, result.Error);
        _users.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
        _sessions.Verify(s => s.RevokeAllForUserAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Update_RevokesAllSessionsOfTheUser_BeforeSaving()
    {
        var user = ExistingUser(Customer);
        GivenUser(user);
        var calls = new List<string>();
        _sessions
            .Setup(s => s.RevokeAllForUserAsync(user.Id, It.IsAny<CancellationToken>()))
            .Callback(() => calls.Add("revoke"));
        _users
            .Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Callback(() => calls.Add("save"));

        var request = new UpdateUserRequest { Name = "Maria", Email = user.Email, Roles = [Role.Names.Customer] };
        var result = await _service.UpdateAsync(user.Id, request);

        Assert.True(result.IsSuccess);
        // Revoking before the single SaveChanges stores both changes together.
        Assert.Equal(["revoke", "save"], calls);
    }

    [Fact]
    public async Task Update_KeepsPassword_WhenNoneIsGiven()
    {
        var user = ExistingUser(Customer);
        GivenUser(user);

        var request = new UpdateUserRequest { Name = "Maria", Email = user.Email, Roles = [Role.Names.Customer] };
        var result = await _service.UpdateAsync(user.Id, request);

        Assert.True(result.IsSuccess);
        Assert.Equal("old-hash", user.PasswordHash);
        _hasher.Verify(h => h.Hash(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task Update_ReplacesFieldsPasswordAndRoles_AndMarksUserUpdated()
    {
        var user = ExistingUser(Customer, Admin);
        GivenUser(user);

        var request = new UpdateUserRequest
        {
            Name = " Maria Souza ",
            Email = "MARIA.SOUZA@example.com",
            Password = "nova-senha-123",
            Roles = [Role.Names.Organizer]
        };
        var result = await _service.UpdateAsync(user.Id, request);

        Assert.True(result.IsSuccess);
        Assert.Equal("Maria Souza", user.Name);
        Assert.Equal("maria.souza@example.com", user.Email);
        Assert.Equal("hashed:nova-senha-123", user.PasswordHash);
        Assert.Equal([Organizer], user.Roles);
        _users.Verify(u => u.MarkUpdated(user), Times.Once);
        _users.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    // ---- Delete ----

    [Fact]
    public async Task Delete_SoftDeletesTheUser()
    {
        var user = ExistingUser(Customer);
        GivenUser(user);

        var result = await _service.DeleteAsync(user.Id);

        Assert.True(result.IsSuccess);
        Assert.True(user.IsDeleted);
        _sessions.Verify(s => s.RevokeAllForUserAsync(user.Id, It.IsAny<CancellationToken>()), Times.Once);
        _users.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Delete_FailsWithUserNotFound_WhenItDoesNotExist()
    {
        var result = await _service.DeleteAsync(Guid.NewGuid());

        Assert.Equal(ErrorCode.UserNotFound, result.Error);
        _users.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
        _sessions.Verify(s => s.RevokeAllForUserAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}
