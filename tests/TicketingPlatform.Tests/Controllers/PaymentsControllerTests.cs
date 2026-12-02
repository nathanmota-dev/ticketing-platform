using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using ticketing_platform.Common;
using ticketing_platform.Controllers;
using ticketing_platform.DTOs;
using ticketing_platform.Services.Payments;

namespace TicketingPlatform.Tests.Controllers;

/// <summary>
/// The webhook hands the raw body and the signature header to the service and maps the result. The rules are in
/// PaymentServiceTests.
/// </summary>
public class PaymentsControllerTests
{
    private const string Body = """{"id":"evt_1","type":"payment_intent.succeeded"}""";

    private readonly Mock<IPaymentService> _service = new();
    private readonly PaymentsController _controller;

    public PaymentsControllerTests()
    {
        _controller = new PaymentsController(_service.Object);
        var http = new DefaultHttpContext();
        http.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(Body));
        http.Request.Headers["Stripe-Signature"] = "t=1,v1=abc";
        _controller.ControllerContext = new ControllerContext { HttpContext = http };
    }

    [Fact]
    public async Task StripeWebhook_Returns200_PassingTheRawBodyAndSignature()
    {
        _service
            .Setup(s => s.HandleWebhookAsync(Body, "t=1,v1=abc", It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult.Success());

        var response = await _controller.StripeWebhook(CancellationToken.None);

        Assert.IsType<OkResult>(response);
    }

    [Fact]
    public async Task StripeWebhook_Returns400_WhenTheSignatureIsInvalid()
    {
        _service
            .Setup(s => s.HandleWebhookAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult.Failure(ErrorCode.InvalidWebhookSignature));

        var response = await _controller.StripeWebhook(CancellationToken.None);

        var error = Assert.IsType<ObjectResult>(response);
        Assert.Equal(StatusCodes.Status400BadRequest, error.StatusCode);
        Assert.Equal(ErrorCode.InvalidWebhookSignature, Assert.IsType<ErrorResponse>(error.Value).Code);
    }

    [Fact]
    public async Task StripeWebhook_Returns502_WhenARefundFails_SoStripeRetries()
    {
        _service
            .Setup(s => s.HandleWebhookAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ServiceResult.Failure(ErrorCode.PaymentProviderUnavailable));

        var response = await _controller.StripeWebhook(CancellationToken.None);

        var error = Assert.IsType<ObjectResult>(response);
        Assert.Equal(StatusCodes.Status502BadGateway, error.StatusCode);
        Assert.Equal(ErrorCode.PaymentProviderUnavailable, Assert.IsType<ErrorResponse>(error.Value).Code);
    }
}
