using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using ticketing_platform.Common;
using ticketing_platform.Controllers;
using ticketing_platform.DTOs;
using ticketing_platform.Models;
using ticketing_platform.Services.Security;
using ticketing_platform.Services.Storage;

namespace TicketingPlatform.Tests.Controllers;

/// <summary>Only the HTTP mapping; the rules are in UploadServiceTests.</summary>
public class UploadsControllerTests
{
    private static readonly Guid UserId = Guid.NewGuid();

    private readonly Mock<IUploadService> _service = new();
    private readonly UploadsController _controller;

    private static readonly CreateUploadRequest Request = new()
    {
        ContentType = "image/png",
        Size = 1024
    };

    public UploadsControllerTests()
    {
        _controller = new UploadsController(_service.Object);

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, UserId.ToString()),
            new(ClaimTypes.Role, Role.Names.Organizer)
        };
        _controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test")) }
        };
    }

    [Fact]
    public void Create_Returns200WithTheUploadUrl_ForTheCaller()
    {
        var upload = new UploadUrlResponse
        {
            UploadUrl = "https://bucket.example.com/signed",
            Key = "uploads/a/b.png",
            ExpiresAt = DateTime.UtcNow.AddMinutes(10)
        };
        _service
            .Setup(s => s.CreateUploadUrl(It.Is<CurrentUser>(c => c.UserId == UserId && !c.IsAdmin), Request))
            .Returns(ServiceResult<UploadUrlResponse>.Success(upload));

        var response = _controller.Create(Request);

        var ok = Assert.IsType<OkObjectResult>(response.Result);
        Assert.Same(upload, ok.Value);
    }

    [Fact]
    public void Create_Returns401_WhenNotLoggedIn()
    {
        _controller.ControllerContext.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity());

        var response = _controller.Create(Request);

        var error = Assert.IsType<ObjectResult>(response.Result);
        Assert.Equal(StatusCodes.Status401Unauthorized, error.StatusCode);
        Assert.Equal(ErrorCode.Unauthorized, Assert.IsType<ErrorResponse>(error.Value).Code);
        _service.Verify(s => s.CreateUploadUrl(It.IsAny<CurrentUser>(), It.IsAny<CreateUploadRequest>()), Times.Never);
    }
}
