using System;
using GetCEP.Providers;
using Xunit;

namespace GetCEP.Tests
{
    public class CepUtilAndJsonTests
    {
        [Theory]
        [InlineData("01001000", "01001000")]
        [InlineData("01001-000", "01001000")]
        [InlineData(" 01.001-000 ", "01001000")]
        public void TryNormalize_AcceptsCommonFormats(string input, string expected)
        {
            Assert.True(CepUtil.TryNormalize(input, out var normalized));
            Assert.Equal(expected, normalized);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("0100100")]
        [InlineData("010010000")]
        [InlineData("01001a00")]
        [InlineData("01001/000")]
        public void TryNormalize_RejectsInvalid(string? input)
        {
            Assert.False(CepUtil.TryNormalize(input, out _));
        }

        [Fact]
        public void Format_AddsHyphen()
        {
            Assert.Equal("01001-000", CepUtil.Format("01001000"));
            Assert.Equal("abc", CepUtil.Format("abc"));
        }

        [Fact]
        public void Json_FlattensNestedObjectsArraysAndEscapes()
        {
            var j = JsonFields.Parse("\uFEFF{\"a\":\"S\\u00e3o \\\"x\\\"\",\"n\":-23.5e1,\"b\":true,\"z\":null,\"o\":{\"p\":{\"q\":\"1\"}},\"arr\":[{\"m\":\"x\"},2],\"e\":{}}");

            Assert.Equal("São \"x\"", j["a"]);
            Assert.Equal(-235d, j.GetDouble("n"));
            Assert.Equal("true", j["b"]);
            Assert.False(j.Contains("z"));
            Assert.Equal("1", j["o.p.q"]);
            Assert.Equal("x", j["arr[0].m"]);
            Assert.Equal("2", j["arr[1]"]);
            Assert.Equal(string.Empty, j.Get("missing"));
        }

        [Theory]
        [InlineData("<html>")]
        [InlineData("{\"a\":}")]
        [InlineData("{\"a\":\"x\"")]
        [InlineData("{\"a\":1} x")]
        public void Json_InvalidThrowsFormatException(string json)
        {
            Assert.Throws<FormatException>(() => JsonFields.Parse(json));
        }
    }
}
