using System.Text;
using NetKitty.Logic.Terminal;
using Xunit;

namespace NetKitty.Tests.Terminal;

public class TerminalCharsetTests
{
    static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);
    static string Text(byte[] bytes) => Encoding.UTF8.GetString(bytes);

    [Fact]
    public void Utf8AndUnknownNamesNeedNoCodec()
    {
        Assert.Null(TerminalTextCodec.Create(null));
        Assert.Null(TerminalTextCodec.Create("UTF-8"));
        Assert.Null(TerminalTextCodec.Create("utf8"));
        Assert.Null(TerminalTextCodec.Create("Shift_JIS")); // not offered here: UTF-8 is used
    }

    [Fact]
    public void EveryOfferedCharsetBuildsAndKeepsAscii()
    {
        foreach (var option in TerminalCharset.Options.Where(o => o.Id != TerminalCharset.Utf8))
        {
            var codec = TerminalTextCodec.Create(option.Id);
            Assert.True(codec is not null, $"{option.Id} does not build");
            var ascii = Utf8("ls -la\r\u001B[31mred\u001B[0m\u007F\b");
            Assert.Equal(ascii, codec!.Decode(ascii));
            Assert.Equal(ascii, codec.Encode(ascii));
            Assert.Equal(option.Id, codec.CharsetId);
        }
    }

    [Fact]
    public void StoredNamesAreMatchedLoosely()
    {
        Assert.Equal("KOI8-R", TerminalCharset.Option("koi8r")?.Id);
        Assert.Equal("Windows-1251", TerminalCharset.Option("cp1251")?.Id);
        Assert.Equal("Windows-1251", TerminalCharset.Option("windows-1251")?.Id);
        Assert.Equal("ISO-8859-1", TerminalCharset.Option("latin1")?.Id);
        Assert.Equal("CP866", TerminalCharset.Option("IBM866")?.Id);
        Assert.Equal("UTF-8", TerminalCharset.Option(null)?.Id);
        Assert.Null(TerminalCharset.Option("EBCDIC"));
        Assert.Null(TerminalCharset.Stored("UTF-8"));
        Assert.Equal("KOI8-R", TerminalCharset.Stored("KOI8-R"));
        Assert.Equal("EBCDIC (not known here, UTF-8 is used)", TerminalCharset.Title("EBCDIC"));
        Assert.Equal("Cyrillic (KOI8-R)", TerminalCharset.Title("koi8-r"));
    }

    [Fact]
    public void Koi8RDecodesAndEncodesRussian()
    {
        var codec = TerminalTextCodec.Create("KOI8-R")!;
        // "Привет" in KOI8-R.
        byte[] koi = [0xF0, 0xD2, 0xC9, 0xD7, 0xC5, 0xD4];
        Assert.Equal("Привет", Text(codec.Decode(koi)));
        Assert.Equal(koi, codec.Encode(Utf8("Привет")));
    }

    [Fact]
    public void Windows1251AndLatin1()
    {
        var cyrillic = TerminalTextCodec.Create("Windows-1251")!;
        Assert.Equal("При", Text(cyrillic.Decode([0xCF, 0xF0, 0xE8])));
        Assert.Equal([0xA8, 0xE6], cyrillic.Encode(Utf8("Ёж")));
        var latin = TerminalTextCodec.Create("ISO-8859-1")!;
        Assert.Equal("café", Text(latin.Decode([0x63, 0x61, 0x66, 0xE9])));
        Assert.Equal([0xFF], latin.Encode(Utf8("ÿ")));
    }

    [Fact]
    public void Cp866AndMacRoman()
    {
        var dos = TerminalTextCodec.Create("cp866")!;
        Assert.Equal("Да", Text(dos.Decode([0x84, 0xA0])));
        var mac = TerminalTextCodec.Create("Mac-Roman")!;
        Assert.Equal("é", Text(mac.Decode([0x8E])));
        Assert.Equal([0x8E], mac.Encode(Utf8("é")));
    }

    [Fact]
    public void OutputSplitAnywhereDecodesTheSame()
    {
        var codec = TerminalTextCodec.Create("KOI8-R")!;
        byte[] koi = [0xF0, 0xD2, 0x20, 0xC9];
        var whole = codec.Decode(koi);
        var split = codec.Decode(koi[..1]).Concat(codec.Decode(koi[1..])).ToArray();
        Assert.Equal(whole, split);
    }

    [Fact]
    public void ACharacterSplitAcrossTwoSendsIsFinishedInTheSecond()
    {
        var codec = TerminalTextCodec.Create("KOI8-R")!;
        var utf8 = Utf8("ж");
        Assert.Equal(2, utf8.Length);
        Assert.Empty(codec.Encode([utf8[0]])); // half a character waits
        Assert.Equal([0xD6, 0x61], codec.Encode([utf8[1], 0x61]));
    }

    [Fact]
    public void WhatTheCharsetCannotWriteIsSentAsAQuestionMark()
    {
        var codec = TerminalTextCodec.Create("KOI8-R")!;
        Assert.Equal([0x61, 0x3F, 0x3F, 0x62], codec.Encode(Utf8("a€😀b")));
        // A stray continuation byte and a lead with no continuation.
        Assert.Equal([0x3F, 0x61], codec.Encode([0x80, 0x61]));
        Assert.Equal([0x3F, 0x61], codec.Encode([0xD0, 0x61]));
    }
}
