using LightCalcs.Domain;
using Xunit;

namespace LightCalcs.Tests
{
    public class NumberInputTests
    {
        [Theory]
        [InlineData("0.5", 0.5)]
        [InlineData("0,5", 0.5)]
        [InlineData(" 2,80 ", 2.8)]
        [InlineData(".5", 0.5)]
        [InlineData("0.", 0.0)]
        [InlineData("10", 10.0)]
        [InlineData("-1", -1.0)]
        public void Reads_CommaAndDot_AsDecimals(string text, double expected)
        {
            Assert.True(NumberInput.TryParse(text, out double value));
            Assert.Equal(expected, value, 9);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("abc")]
        [InlineData("1.000,5")]
        [InlineData("0.5 m")]
        [InlineData("NaN")]
        public void Rejects_WhatIsNotOneNumber(string text) => Assert.False(NumberInput.TryParse(text, out _));

        [Theory]
        [InlineData(0.5, "0.5")]
        [InlineData(1.0, "1")]
        [InlineData(0.0, "0")]
        [InlineData(2.75, "2.75")]
        public void Formats_WithADot(double value, string expected) => Assert.Equal(expected, NumberInput.Format(value));
    }
}
