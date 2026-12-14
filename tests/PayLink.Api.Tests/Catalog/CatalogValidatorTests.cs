using PayLink.Api.Catalog;

namespace PayLink.Api.Tests.Catalog;

public class CatalogValidatorTests
{
    private static InputFieldDefinition Field(string name = "meter_number", string type = "string", string? pattern = null) =>
        new(name, "Meter number", type, true, pattern);

    [Theory]
    [InlineData("ELECTROCO")]
    [InlineData("A1")]
    [InlineData("TOP_UP_NET")]
    public void ValidateBiller_AcceptsGoodCodes(string code) =>
        CatalogValidator.ValidateBiller(code, "Some biller", "adapter_key");

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("electroco")]
    [InlineData("1ABC")]
    [InlineData("A")]
    [InlineData("HAS SPACE")]
    [InlineData("THIS_CODE_IS_WAY_TOO_LONG_FOR_A_BILLER")]
    public void ValidateBiller_RejectsBadCodes(string code) =>
        Assert.Throws<ArgumentException>(() => CatalogValidator.ValidateBiller(code, "Some biller", "adapter_key"));

    [Theory]
    [InlineData("")]
    [InlineData("Has-Dash")]
    [InlineData("UPPER")]
    [InlineData("x")]
    public void ValidateBiller_RejectsBadAdapterKeys(string key) =>
        Assert.Throws<ArgumentException>(() => CatalogValidator.ValidateBiller("ELECTROCO", "ElectroCo", key));

    [Fact]
    public void ValidateBiller_RejectsBlankOrOverlongName()
    {
        Assert.Throws<ArgumentException>(() => CatalogValidator.ValidateBiller("ELECTROCO", " ", "electroco"));
        Assert.Throws<ArgumentException>(() => CatalogValidator.ValidateBiller("ELECTROCO", new string('x', 121), "electroco"));
    }

    [Fact]
    public void ValidateService_AcceptsAServiceWithFields() =>
        CatalogValidator.ValidateService("ELECTRICITY_BILL", "Electricity bill", [Field(pattern: "^[0-9]{6,12}$")], 5m, 10000m);

    [Theory]
    [InlineData(0, 100)]
    [InlineData(-5, 100)]
    [InlineData(50, 10)]
    [InlineData(5.005, 100)]
    [InlineData(5, 100.123)]
    public void ValidateService_RejectsBadAmountRanges(decimal min, decimal max) =>
        Assert.Throws<ArgumentException>(() => CatalogValidator.ValidateService("WATER_BILL", "Water", [Field()], min, max));

    [Fact]
    public void ValidateService_MinEqualToMax_IsAllowed() =>
        CatalogValidator.ValidateService("FIXED_PRICE", "Fixed price", [Field()], 50m, 50m);

    [Fact]
    public void ValidateService_RejectsDuplicateFieldNames() =>
        Assert.Throws<ArgumentException>(() =>
            CatalogValidator.ValidateService("WATER_BILL", "Water", [Field("a_field"), Field("a_field")], 5m, 100m));

    [Theory]
    [InlineData("Meter")]
    [InlineData("1meter")]
    [InlineData("has space")]
    [InlineData("")]
    public void ValidateService_RejectsBadFieldNames(string name) =>
        Assert.Throws<ArgumentException>(() =>
            CatalogValidator.ValidateService("WATER_BILL", "Water", [Field(name)], 5m, 100m));

    [Fact]
    public void ValidateService_RejectsUnknownFieldType() =>
        Assert.Throws<ArgumentException>(() =>
            CatalogValidator.ValidateService("WATER_BILL", "Water", [Field(type: "blob")], 5m, 100m));

    [Fact]
    public void ValidateService_RejectsInvalidRegexPattern() =>
        Assert.Throws<ArgumentException>(() =>
            CatalogValidator.ValidateService("WATER_BILL", "Water", [Field(pattern: "([unclosed")], 5m, 100m));

    [Fact]
    public void ValidateService_NullFields_MeansNoInputsAndReturnsEmptyList()
    {
        var fields = CatalogValidator.ValidateService("WATER_BILL", "Water", null, 5m, 100m);

        Assert.Empty(fields);
    }
}
