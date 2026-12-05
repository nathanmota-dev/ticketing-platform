using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ticketing_platform.Common;
using ticketing_platform.Services.Security;
using ticketing_platform.Services.Storage;

namespace TicketingPlatform.Tests.Services.Storage;

public class FileAttacherTests
{
    private static readonly CurrentUser Organizer = new(Guid.NewGuid(), IsAdmin: false);
    private static readonly string CurrentKey = UploadPolicy.NewKey(Organizer.UserId, "image/png");

    private readonly Mock<IFileStorage> _storage = new();
    private readonly FileAttacher _attacher;

    public FileAttacherTests()
    {
        _attacher = new FileAttacher(_storage.Object, NullLogger<FileAttacher>.Instance);
    }

    private static string NewKeyOf(CurrentUser user) => UploadPolicy.NewKey(user.UserId, "image/png");

    private void GivenFile(string key, StoredFileInfo? file) =>
        _storage.Setup(s => s.GetInfoAsync(key, It.IsAny<CancellationToken>())).ReturnsAsync(file);

    private void VerifyDeleted(string key, Func<Times> times) =>
        _storage.Verify(s => s.DeleteAsync(key, It.IsAny<CancellationToken>()), times);

    private void VerifyNothingDeleted() =>
        _storage.Verify(s => s.DeleteAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);

    // ---- Attach: same key or no key ----

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Attach_KeepsTheSameKey_WithoutReachingTheStorage(bool withSpaces)
    {
        var sent = withSpaces ? $" {CurrentKey} " : CurrentKey;

        var result = await _attacher.AttachAsync(CurrentKey, sent, Organizer);
        await result.Data!.CommitAsync();

        Assert.Equal(CurrentKey, result.Data.Key);
        _storage.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    public async Task Attach_WithoutANewKey_RemovesTheFile_AndDeletesItOnCommit(string? newKey)
    {
        var result = await _attacher.AttachAsync(CurrentKey, newKey, Organizer);

        Assert.Null(result.Data!.Key);
        VerifyNothingDeleted();

        await result.Data.CommitAsync();

        _storage.Verify(s => s.DeleteAsync(CurrentKey, CancellationToken.None), Times.Once);
    }

    [Fact]
    public async Task Attach_WithoutAnyKey_DoesNothing()
    {
        var result = await _attacher.AttachAsync(null, null, Organizer);
        await result.Data!.CommitAsync();

        Assert.Null(result.Data.Key);
        _storage.VerifyNoOtherCalls();
    }

    // ---- Attach: a new key ----

    [Fact]
    public async Task Attach_AcceptsAnImageOfTheCallerWithinTheLimit_AndDeletesTheReplacedFileOnlyOnCommit()
    {
        var key = NewKeyOf(Organizer);
        GivenFile(key, new StoredFileInfo(UploadPolicy.MaxBytes, "image/png"));

        var result = await _attacher.AttachAsync(CurrentKey, $" {key} ", Organizer);

        Assert.True(result.IsSuccess);
        Assert.Equal(key, result.Data!.Key);
        VerifyNothingDeleted();

        await result.Data.CommitAsync();

        VerifyDeleted(CurrentKey, Times.Once);
        VerifyDeleted(key, Times.Never);
    }

    [Fact]
    public async Task Attach_FailsWithInvalidUpload_WithoutReachingTheStorage_ForAnotherUsersKey()
    {
        var key = NewKeyOf(new CurrentUser(Guid.NewGuid(), IsAdmin: false));

        // Not even an admin may attach someone else's file: replacing it later would delete it from under its resource.
        var result = await _attacher.AttachAsync(null, key, Organizer with { IsAdmin = true });

        Assert.Equal(ErrorCode.InvalidUpload, result.Error);
        _storage.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Attach_FailsWithInvalidUpload_WhenTheFileWasNotSent()
    {
        var key = NewKeyOf(Organizer);
        GivenFile(key, null);

        var result = await _attacher.AttachAsync(CurrentKey, key, Organizer);

        Assert.Equal(ErrorCode.InvalidUpload, result.Error);
        VerifyNothingDeleted();
    }

    [Fact]
    public async Task Attach_FailsWithInvalidUpload_AndDeletesTheFile_WhenItIsOverTheLimit()
    {
        var key = NewKeyOf(Organizer);
        GivenFile(key, new StoredFileInfo(UploadPolicy.MaxBytes + 1, "image/png"));

        var result = await _attacher.AttachAsync(CurrentKey, key, Organizer);

        Assert.Equal(ErrorCode.InvalidUpload, result.Error);
        VerifyDeleted(key, Times.Once);
        VerifyDeleted(CurrentKey, Times.Never);
    }

    [Theory]
    [InlineData("application/pdf")]
    [InlineData(null)]
    public async Task Attach_FailsWithInvalidUpload_WhenTheStoredContentTypeIsNotAccepted(string? contentType)
    {
        var key = NewKeyOf(Organizer);
        GivenFile(key, new StoredFileInfo(100, contentType));

        var result = await _attacher.AttachAsync(null, key, Organizer);

        Assert.Equal(ErrorCode.InvalidUpload, result.Error);
    }

    [Fact]
    public async Task Attach_FailsWithFileStorageUnavailable_WhenTheStorageIsDown()
    {
        var key = NewKeyOf(Organizer);
        _storage
            .Setup(s => s.GetInfoAsync(key, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new FileStorageException("down", new HttpRequestException()));

        var result = await _attacher.AttachAsync(null, key, Organizer);

        Assert.Equal(ErrorCode.FileStorageUnavailable, result.Error);
    }

    [Fact]
    public async Task Attach_FailsWithFileStorageNotConfigured_WithoutTheStorageSection()
    {
        var key = NewKeyOf(Organizer);
        _storage
            .Setup(s => s.GetInfoAsync(key, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new FileStorageNotConfiguredException());

        var result = await _attacher.AttachAsync(null, key, Organizer);

        Assert.Equal(ErrorCode.FileStorageNotConfigured, result.Error);
    }

    // ---- Detach and commit ----

    [Fact]
    public async Task Detach_RemovesTheFile_AndDeletesItOnCommit()
    {
        var attachment = _attacher.Detach(CurrentKey);

        Assert.Null(attachment.Key);
        VerifyNothingDeleted();

        await attachment.CommitAsync();

        VerifyDeleted(CurrentKey, Times.Once);
    }

    [Fact]
    public async Task Detach_WithoutAFile_DoesNothing()
    {
        await _attacher.Detach(null).CommitAsync();

        _storage.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Commit_DoesNotThrow_WhenTheFileCannotBeDeleted(bool configured)
    {
        Exception error = configured
            ? new FileStorageException("down", new HttpRequestException())
            : new FileStorageNotConfiguredException();
        _storage
            .Setup(s => s.DeleteAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(error);

        await _attacher.Detach(CurrentKey).CommitAsync();
    }
}
