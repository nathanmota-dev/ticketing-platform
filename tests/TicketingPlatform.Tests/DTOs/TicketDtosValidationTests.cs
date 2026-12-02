using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ticketing_platform.DTOs;
using ticketing_platform.Services;

namespace TicketingPlatform.Tests.DTOs;

/// <summary>
/// Field rules of ticket generation. Rules that depend on the section (its type and rows) live in the service.
/// </summary>
public class TicketDtosValidationTests
{
    private static List<ValidationResult> Validate(object request)
    {
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(request, new ValidationContext(request), results, validateAllProperties: true);
        return results;
    }

    private static TicketBatchRequest Batch(decimal? price = 200m, int? quantity = null, List<string>? rows = null) => new()
    {
        SectionId = Guid.NewGuid(),
        Price = price,
        Quantity = quantity,
        Rows = rows
    };

    // ---- GenerateTicketsRequest ----

    [Fact]
    public void Generate_IsValid_WithDifferentSections()
    {
        Assert.Empty(Validate(new GenerateTicketsRequest { Sections = [Batch(), Batch()] }));
    }

    [Fact]
    public void Generate_IsInvalid_WithoutSections()
    {
        var error = Assert.Single(Validate(new GenerateTicketsRequest { Sections = [] }));
        Assert.Contains(nameof(GenerateTicketsRequest.Sections), error.MemberNames);
    }

    [Fact]
    public void Generate_IsInvalid_WhenASectionRepeats()
    {
        var batch = Batch();
        var copy = new TicketBatchRequest { SectionId = batch.SectionId, Price = 100m };

        var error = Assert.Single(Validate(new GenerateTicketsRequest { Sections = [batch, copy] }));
        Assert.Contains(nameof(GenerateTicketsRequest.Sections), error.MemberNames);
    }

    // ---- TicketBatchRequest ----

    [Theory]
    [InlineData("1")]
    [InlineData("199.9")]
    [InlineData("199.99")]
    [InlineData("1000000")]
    public void Batch_IsValid_WithPriceInRange(string price)
    {
        Assert.Empty(Validate(Batch(decimal.Parse(price, System.Globalization.CultureInfo.InvariantCulture))));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("0.99")]
    [InlineData("-0.01")]
    [InlineData("1000000.01")]
    [InlineData("10.005")]
    public void Batch_IsInvalid_WithPriceOutOfRangeOrTooManyDecimals(string price)
    {
        var error = Assert.Single(Validate(Batch(decimal.Parse(price, System.Globalization.CultureInfo.InvariantCulture))));
        Assert.Contains(nameof(TicketBatchRequest.Price), error.MemberNames);
    }

    [Theory]
    [InlineData("9.99", false)]
    [InlineData("10", true)]
    public void Batch_UsesTheConfiguredMinimumPrice(string price, bool valid)
    {
        var services = new ServiceCollection()
            .AddSingleton(Options.Create(new TicketSettings { MinPrice = 10m }))
            .BuildServiceProvider();
        var request = Batch(decimal.Parse(price, System.Globalization.CultureInfo.InvariantCulture));

        var results = new List<ValidationResult>();
        Validator.TryValidateObject(
            request, new ValidationContext(request, services, items: null), results, validateAllProperties: true);

        if (valid)
        {
            Assert.Empty(results);
        }
        else
        {
            var error = Assert.Single(results);
            Assert.Equal("Price must be at least 10.00.", error.ErrorMessage);
        }
    }

    [Fact]
    public void Batch_IsInvalid_WithoutPriceOrSection()
    {
        var errors = Validate(new TicketBatchRequest());

        Assert.Contains(errors, e => e.MemberNames.Contains(nameof(TicketBatchRequest.Price)));
        Assert.Contains(errors, e => e.MemberNames.Contains(nameof(TicketBatchRequest.SectionId)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1_000_001)]
    public void Batch_IsInvalid_WithQuantityOutOfRange(int quantity)
    {
        var error = Assert.Single(Validate(Batch(quantity: quantity)));
        Assert.Contains(nameof(TicketBatchRequest.Quantity), error.MemberNames);
    }

    [Fact]
    public void Batch_IsValid_WithDifferentRows()
    {
        Assert.Empty(Validate(Batch(rows: ["A", "B", "AA"])));
    }

    [Fact]
    public void Batch_IsInvalid_WithRowsThatDifferOnlyInCase()
    {
        var error = Assert.Single(Validate(Batch(rows: ["A", " a "])));
        Assert.Contains(nameof(TicketBatchRequest.Rows), error.MemberNames);
    }

    [Theory]
    [InlineData("")]
    [InlineData("ABCDEFGHIJK")]
    public void Batch_IsInvalid_WithBlankOrLongRowLabel(string label)
    {
        var error = Assert.Single(Validate(Batch(rows: [label])));
        Assert.Contains(nameof(TicketBatchRequest.Rows), error.MemberNames);
    }

    [Fact]
    public void Batch_IsInvalid_WithAnEmptyRowList()
    {
        var error = Assert.Single(Validate(Batch(rows: [])));
        Assert.Contains(nameof(TicketBatchRequest.Rows), error.MemberNames);
    }
}
