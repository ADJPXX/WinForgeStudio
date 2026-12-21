using WinForge.Core;

namespace WinForge.Tests;

public sealed class MediaOutputTests
{
    [Theory]
    [InlineData("Index : 1")]
    [InlineData("PackageName : Microsoft.Paint_11.0.0.0_x64__8wekyb3d8bbwe")]
    [InlineData("Arquivo %TEMP%")]
    public void MetadataDoesNotReportProgress(string line) =>
        Assert.Null(MediaEngine.ReadPercentage(line));

    [Theory]
    [InlineData("[=== 0% ]", 0)]
    [InlineData(" 28,5 %", 28.5)]
    [InlineData("[=== 65.75% ===]", 65.75)]
    [InlineData("125%", 100)]
    public void ProgressAcceptsBothDecimalSeparatorsAndStaysInRange(string line, double expected) =>
        Assert.Equal(expected, MediaEngine.ReadPercentage(line));

    [Fact]
    public void DiagnosticsKeepLastEightNonemptyLinesWithErrorsLast()
    {
        string tail = MediaEngine.CommandErrorTail("1\r2\r3\r\n4\n5\n6\n7\n\n8", "9\r\n10\r\n");
        Assert.Equal(string.Join(Environment.NewLine, Enumerable.Range(3, 8)), tail);
        Assert.Empty(MediaEngine.CommandErrorTail("\r\n", ""));
    }

    [Fact]
    public void HugeInventoryDoesNotObscureTheFinalError()
    {
        string output = new string('x', 1_048_576) + "fim da lista\r\n";
        string tail = MediaEngine.CommandErrorTail(output, "erro do DISM\r\n");
        Assert.InRange(tail.Length, 1, 4096);
        Assert.EndsWith("fim da lista" + Environment.NewLine + "erro do DISM", tail);
    }

    [Fact]
    public void ClippingLargeErrorsDoesNotSplitUtf16Pairs()
    {
        string error = "antes\U0001F4BE" + new string('a', 4095);
        string tail = MediaEngine.CommandErrorTail("ignorado", error);
        Assert.Equal(new string('a', 4095), tail);
    }
}
