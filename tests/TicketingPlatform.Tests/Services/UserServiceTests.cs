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
        var request = new UpdateUserRequest { Name = "X", Email = "x@example.com" };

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

        var request = new UpdateUserRequest { Name = "Maria", Email = "Other@example.com" };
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

        var request = new UpdateUserRequest { Name = "Maria", Email = user.Email };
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

        var request = new UpdateUserRequest { Name = "Maria", Email = user.Email };
        var result = await _service.UpdateAsync(user.Id, request);

        Assert.True(result.IsSuccess);
        Assert.Equal("old-hash", user.PasswordHash);
        _hasher.Verify(h => h.Hash(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task Update_ReplacesFieldsAndPassword_KeepsRoles_AndMarksUserUpdated()
    {
        var user = ExistingUser(Customer, Admin);
        GivenUser(user);

        var request = new UpdateUserRequest
        {
            Name = " Maria Souza ",
            Email = "MARIA.SOUZA@example.com",
            Password = "nova-senha-123"
        };
        var result = await _service.UpdateAsync(user.Id, request);

        Assert.True(result.IsSuccess);
        Assert.Equal("Maria Souza", user.Name);
        Assert.Equal("maria.souza@example.com", user.Email);
        Assert.Equal("hashed:nova-senha-123", user.PasswordHash);
        Assert.Equal([Customer, Admin], user.Roles);
        _users.Verify(u => u.MarkUpdated(user), Times.Once);
        _users.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    // ---- UpdateRoles ----

    private void GivenAdminCount(int count) =>
        _users
            .Setup(u => u.CountWithRoleAsync(Role.Names.Admin, It.IsAny<CancellationToken>()))
            .ReturnsAsync(count);

    [Fact]
    public async Task UpdateRoles_ReplacesRoles_RevokesSessions_AndSaves()
    {
        var user = ExistingUser(Customer);
        GivenUser(user);

        var result = await _service.UpdateRolesAsync(
            user.Id, new UpdateUserRolesRequest { Roles = [Role.Names.Customer, Role.Names.Organizer] });

        Assert.True(result.IsSuccess);
        Assert.Equal(["customer", "organizer"], result.Data!.Roles);
        Assert.Equal(["customer", "organizer"], user.Roles.Select(r => r.Name).Order());
        _users.Verify(u => u.MarkUpdated(user), Times.Once);
        _sessions.Verify(s => s.RevokeAllForUserAsync(user.Id, It.IsAny<CancellationToken>()), Times.Once);
        _users.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task UpdateRoles_FailsWithUserNotFound_WhenItDoesNotExist()
    {
        var result = await _service.UpdateRolesAsync(
            Guid.NewGuid(), new UpdateUserRolesRequest { Roles = [Role.Names.Customer] });

        Assert.Equal(ErrorCode.UserNotFound, result.Error);
        _users.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task UpdateRoles_FailsWithInvalidRoles_AndDoesNotSave()
    {
        var user = ExistingUser(Customer);
        GivenUser(user);

        var result = await _service.UpdateRolesAsync(
            user.Id, new UpdateUserRolesRequest { Roles = [Role.Names.Customer, "superuser"] });

        Assert.Equal(ErrorCode.InvalidRoles, result.Error);
        Assert.Equal([Customer], user.Roles);
        _users.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task UpdateRoles_FailsWithLastAdmin_WhenRemovingAdminFromTheOnlyAdmin()
    {
        var user = ExistingUser(Admin);
        GivenUser(user);
        GivenAdminCount(1);

        var result = await _service.UpdateRolesAsync(
            user.Id, new UpdateUserRolesRequest { Roles = [Role.Names.Customer] });

        Assert.Equal(ErrorCode.LastAdmin, result.Error);
        Assert.Equal([Admin], user.Roles);
        _sessions.Verify(s => s.RevokeAllForUserAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        _users.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task UpdateRoles_RemovesAdmin_WhenAnotherAdminExists()
    {
        var user = ExistingUser(Admin);
        GivenUser(user);
        GivenAdminCount(2);

        var result = await _service.UpdateRolesAsync(
            user.Id, new UpdateUserRolesRequest { Roles = [Role.Names.Customer] });

        Assert.True(result.IsSuccess);
        Assert.Equal([Customer], user.Roles);
    }

    [Fact]
    public async Task UpdateRoles_KeepingAdmin_DoesNotCountAdmins()
    {
        var user = ExistingUser(Admin);
        GivenUser(user);

        var result = await _service.UpdateRolesAsync(
            user.Id, new UpdateUserRolesRequest { Roles = [Role.Names.Admin, Role.Names.Organizer] });

        Assert.True(result.IsSuccess);
        _users.Verify(u => u.CountWithRoleAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ---- UpdateProfile ----

    [Fact]
    public async Task UpdateProfile_ChangesNameAndEmail_WithoutCurrentPassword_WhenPasswordIsNotChanged()
    {
        var user = ExistingUser(Customer);
        GivenUser(user);

        var result = await _service.UpdateProfileAsync(
            user.Id, Guid.NewGuid(), new UpdateProfileRequest { Name = " Maria Souza ", Email = "MARIA.SOUZA@example.com" });

        Assert.True(result.IsSuccess);
        Assert.Equal("Maria Souza", user.Name);
        Assert.Equal("maria.souza@example.com", user.Email);
        Assert.Equal("old-hash", user.PasswordHash);
        Assert.Equal([Customer], user.Roles);
        _hasher.Verify(h => h.Verify(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        _users.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task UpdateProfile_ChangesPassword_WhenCurrentPasswordIsRight()
    {
        var user = ExistingUser(Customer);
        GivenUser(user);
        _hasher.Setup(h => h.Verify("s3nha-atual", "old-hash")).Returns(true);

        var result = await _service.UpdateProfileAsync(user.Id, Guid.NewGuid(), new UpdateProfileRequest
        {
            Name = "Maria",
            Email = user.Email,
            Password = "nova-senha-123",
            CurrentPassword = "s3nha-atual"
        });

        Assert.True(result.IsSuccess);
        Assert.Equal("hashed:nova-senha-123", user.PasswordHash);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("senha-errada")]
    public async Task UpdateProfile_FailsWithInvalidCurrentPassword_AndDoesNotSave(string? currentPassword)
    {
        var user = ExistingUser(Customer);
        GivenUser(user);
        _hasher.Setup(h => h.Verify(It.IsAny<string>(), It.IsAny<string>())).Returns(false);

        var result = await _service.UpdateProfileAsync(user.Id, Guid.NewGuid(), new UpdateProfileRequest
        {
            Name = "Maria",
            Email = user.Email,
            Password = "nova-senha-123",
            CurrentPassword = currentPassword
        });

        Assert.Equal(ErrorCode.InvalidCurrentPassword, result.Error);
        Assert.Equal("old-hash", user.PasswordHash);
        _users.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task UpdateProfile_FailsWithEmailAlreadyInUse_AndDoesNotSave()
    {
        var user = ExistingUser(Customer);
        GivenUser(user);
        _users
            .Setup(u => u.EmailExistsAsync("other@example.com", user.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var result = await _service.UpdateProfileAsync(
            user.Id, Guid.NewGuid(), new UpdateProfileRequest { Name = "Maria", Email = "other@example.com" });

        Assert.Equal(ErrorCode.EmailAlreadyInUse, result.Error);
        _users.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task UpdateProfile_FailsWithUserNotFound_WhenItDoesNotExist()
    {
        var result = await _service.UpdateProfileAsync(
            Guid.NewGuid(), Guid.NewGuid(), new UpdateProfileRequest { Name = "Maria", Email = "maria@example.com" });

        Assert.Equal(ErrorCode.UserNotFound, result.Error);
    }

    [Fact]
    public async Task UpdateProfile_RevokesOnlyTheOtherSessions_BeforeSaving()
    {
        var user = ExistingUser(Customer);
        GivenUser(user);
        var currentSessionId = Guid.NewGuid();
        var calls = new List<string>();
        _sessions
            .Setup(s => s.RevokeOthersForUserAsync(user.Id, currentSessionId, It.IsAny<CancellationToken>()))
            .Callback(() => calls.Add("revoke-others"));
        _users
            .Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Callback(() => calls.Add("save"));

        var result = await _service.UpdateProfileAsync(
            user.Id, currentSessionId, new UpdateProfileRequest { Name = "Maria", Email = user.Email });

        Assert.True(result.IsSuccess);
        Assert.Equal(["revoke-others", "save"], calls);
        _sessions.Verify(s => s.RevokeAllForUserAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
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

    [Fact]
    public async Task Delete_FailsWithLastAdmin_WhenDeletingTheOnlyAdmin()
    {
        var user = ExistingUser(Admin);
        GivenUser(user);
        GivenAdminCount(1);

        var result = await _service.DeleteAsync(user.Id);

        Assert.Equal(ErrorCode.LastAdmin, result.Error);
        Assert.False(user.IsDeleted);
        _users.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Delete_DeletesAnAdmin_WhenAnotherAdminExists()
    {
        var user = ExistingUser(Admin);
        GivenUser(user);
        GivenAdminCount(2);

        var result = await _service.DeleteAsync(user.Id);

        Assert.True(result.IsSuccess);
        Assert.True(user.IsDeleted);
    }
}
