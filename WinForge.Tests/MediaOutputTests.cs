using System.Runtime.InteropServices;
using WinForge.Core;

namespace WinForge.Tests;

public sealed class MediaOutputTests
{
    [Fact]
    public void IsoDefaultsAndCustomLabelReachOscdimgAsSingleArguments()
    {
        var defaults = new IsoOptions();
        Assert.Equal(IsoWriter.Auto, defaults.Writer);
        Assert.Equal("WINFORGE", defaults.Label);
        Assert.Contains("-lWINFORGE", MediaEngine.IsoArguments("media", "disc.iso"));
        var options = new IsoOptions(IsoWriter.Oscdimg, "win11.PRO_12345");
        var arguments = MediaEngine.IsoArguments(@"C:\mídia #1", @"D:\destino final.iso", options);
        Assert.Contains("-lwin11.PRO_12345", arguments);
        Assert.DoesNotContain("-lWINFORGE", arguments);
        Assert.Equal(@"C:\mídia #1", arguments[^2]);
        Assert.Equal(@"D:\destino final.iso", arguments[^1]);
        new IsoOptions(Label: "a").Validate();
        Assert.Throws<ArgumentOutOfRangeException>(() => new IsoOptions((IsoWriter)99).Validate());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("1234567890123456")]
    [InlineData("WIN-11")]
    [InlineData("WIN 11")]
    [InlineData("MÍDIA")]
    [InlineData("WIN１１")]
    [InlineData("WIN\n")]
    [InlineData("x#pEF,e,bX")]
    public void InvalidLabelsNeverReachWriterArguments(string? label)
    {
        var options = new IsoOptions(Label: label!);
        Assert.Throws<ArgumentException>(options.Validate);
        Assert.Throws<ArgumentException>(() => MediaEngine.IsoArguments("media", "disc.iso", options));
    }

    [Theory]
    [InlineData(0x80040154u, true)]  // classe COM ausente
    [InlineData(0x80004002u, true)]  // interface ausente
    [InlineData(0x80020003u, true)]  // membro do IDispatch ausente
    [InlineData(0x80070070u, false)] // disco cheio
    [InlineData(0x80030070u, false)] // STG_E_MEDIUMFULL
    [InlineData(0x80070005u, false)] // acesso negado
    [InlineData(0x800704C7u, false)] // cancelamento
    [InlineData(0x80004004u, false)] // E_ABORT
    [InlineData(0x80070057u, false)] // argumento inválido
    [InlineData(0x80004005u, false)] // falha sem diagnóstico
    public void OnlyKnownComCompatibilityFailuresMayRetryInAuto(uint result, bool expected)
    {
        var error = new COMException("IMAPI2", unchecked((int)result));
        Assert.Equal(expected, MediaEngine.CanUseOscdimg(IsoWriter.Auto, error, default));
        Assert.False(MediaEngine.CanUseOscdimg(IsoWriter.Imapi2, error, default));
        Assert.False(MediaEngine.CanUseOscdimg(IsoWriter.Oscdimg, error, default));
        Assert.False(MediaEngine.CanUseOscdimg(IsoWriter.Auto, error, new CancellationToken(true)));
    }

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
