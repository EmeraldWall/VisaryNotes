using VisaryNotes.Core.Documents;

namespace VisaryNotes.Core.Tests;

public class NumberFormatTests
{
    private const string Lakh = "[>=10000000]##\\,##\\,##\\,##0;[>=100000]##\\,##\\,##0;##,##0";

    [Theory]
    [InlineData(1234.5, "General", "1234.5")]
    [InlineData(0.1 + 0.2, "General", "0.3")]
    [InlineData(1e20, "General", "1E+20")]
    [InlineData(1234567.891, "#,##0.00", "1,234,567.89")]
    [InlineData(-1234.5, "#,##0.00", "-1,234.50")]
    [InlineData(0.125, "0%", "13%")]
    [InlineData(0.1256, "0.0%", "12.6%")]
    [InlineData(7, "000", "007")]
    [InlineData(0.5, "#.##", ".5")]
    [InlineData(3, "0.##", "3")]
    [InlineData(-5, "#,##0;(#,##0)", "(5)")]
    [InlineData(0, "#,##0;-#,##0;\"-\"", "-")]
    [InlineData(1500000, "0.0,,\"M\"", "1.5M")]
    [InlineData(12345, "0.00E+00", "1.23E+04")]
    [InlineData(2.75, "# ?/?", "2 3/4")]
    [InlineData(1250, "[$₹-4009] #,##0.00", "₹ 1,250.00")]
    [InlineData(1250, "\"Rs. \"#,##0", "Rs. 1,250")]
    [InlineData(12.5, "0.0\" kg\"", "12.5 kg")]
    [InlineData(-3, "[Red]-0;[Blue]-0", "-3")]
    [InlineData(9876543210, "00000\\-00000", "98765-43210")]
    [InlineData(-0.001, "0.00", "0.00")]
    public void Numbers(double value, string code, string shown) => Assert.Equal(shown, NumberFormat.Format(value, code));

    [Theory]
    [InlineData(999, "999")]
    [InlineData(54321, "54,321")]
    [InlineData(123456, "1,23,456")]
    [InlineData(12345678, "1,23,45,678")]
    public void Lakhs_and_crores(double value, string shown) => Assert.Equal(shown, NumberFormat.Format(value, Lakh));

    [Theory]
    [InlineData(46382, "dd/mm/yyyy", "26/12/2026")]
    [InlineData(46382, "d-mmm-yy", "26-Dec-26")]
    [InlineData(46382, "dddd, d mmmm yyyy", "Saturday, 26 December 2026")]
    [InlineData(46382.4375, "dd/mm/yyyy hh:mm", "26/12/2026 10:30")]
    [InlineData(46382.75, "h:mm AM/PM", "6:00 PM")]
    [InlineData(0.99999, "h:mm", "23:59")]
    [InlineData(1.5, "[h]:mm", "36:00")]
    [InlineData(0.0423611, "mm:ss", "01:00")]
    [InlineData(1, "dd/mm/yyyy", "01/01/1900")]
    public void Dates_and_times(double value, string code, string shown) => Assert.Equal(shown, NumberFormat.Format(value, code));

    [Fact]
    public void Dates_can_count_from_1904() => Assert.Equal("26/12/2026", NumberFormat.Format(44920, "dd/mm/yyyy", from1904: true));

    [Theory]
    [InlineData("[")]
    [InlineData("\"")]
    [InlineData("[>=x]0")]
    [InlineData(";;;")]
    [InlineData("0.0.0.0")]
    [InlineData("\\")]
    public void Odd_codes_never_fail(string code) => Assert.NotNull(NumberFormat.Format(12.5, code));
}
