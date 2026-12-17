using System.Text;
using PayLink.Api.Reconciliation;

namespace PayLink.Api.Tests.Reconciliation;

public class SettlementCsvTests
{
    private static SettlementParseResult Parse(string text) => SettlementCsv.Parse(Encoding.UTF8.GetBytes(text));

    [Fact]
    public void ValidFile_IsRead()
    {
        var result = Parse("reference,amount,status\nPL-1,100.50,SETTLED\npl-2, 5 ,failed\n");

        Assert.Empty(result.Errors);
        Assert.Equal(new[] { new SettlementRow(2, "PL-1", 100.50m, "SETTLED"), new SettlementRow(3, "PL-2", 5m, "FAILED") }, result.Rows);
    }

    [Fact]
    public void LineEndingsAndByteOrderMark_DoNotChangeTheHash() =>
        Assert.Equal(Parse("reference,amount,status\nPL-1,1,SETTLED").Sha256,
            Parse("\uFEFFreference,amount,status\r\nPL-1,1,SETTLED\r\n").Sha256);

    [Theory]
    [InlineData("")]
    [InlineData("reference,amount\nPL-1,1")]
    [InlineData("reference,amount,status")]
    [InlineData("reference,amount,status\nPL-1,1")]
    [InlineData("reference,amount,status\n,1,SETTLED")]
    [InlineData("reference,amount,status\nPL-1,0,SETTLED")]
    [InlineData("reference,amount,status\nPL-1,-1,SETTLED")]
    [InlineData("reference,amount,status\nPL-1,1.001,SETTLED")]
    [InlineData("reference,amount,status\nPL-1,1,PENDING")]
    [InlineData("reference,amount,status\nPL-1,1,SETTLED\nPL-1,1,SETTLED")]
    public void InvalidFile_IsRejected(string text) => Assert.NotEmpty(Parse(text).Errors);
}
