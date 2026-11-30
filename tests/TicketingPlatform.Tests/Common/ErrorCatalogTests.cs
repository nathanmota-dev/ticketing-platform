using ticketing_platform.Common;

namespace TicketingPlatform.Tests.Common;

public class ErrorCatalogTests
{
    public static TheoryData<ErrorCode> AllCodes => new(Enum.GetValues<ErrorCode>());

    /// <summary>
    /// A new ErrorCode without a catalog entry would silently become a 500. This test fails instead.
    /// </summary>
    [Theory]
    [MemberData(nameof(AllCodes))]
    public void EveryErrorCode_HasItsOwnDefinition(ErrorCode code)
    {
        var definition = ErrorCatalog.Get(code);

        if (code != ErrorCode.InternalError)
        {
            Assert.NotEqual(ErrorCatalog.Get(ErrorCode.InternalError), definition);
        }
        Assert.False(string.IsNullOrWhiteSpace(definition.Message));
    }
}
