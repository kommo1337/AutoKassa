using System.Globalization;
using System.Windows;
using AutoKassa.Helpers.Converters;
using AutoKassa.Models.Enums;
using FluentAssertions;
using Xunit;

namespace AutoKassa.Tests.Helpers;

public class ConverterRegressionTests
{
    private static readonly CultureInfo RuCulture = new("ru-RU");

    [Theory]
    [InlineData(OperationType.Income, "+")]
    [InlineData(OperationType.Expense, "−")]
    public void TransactionAmount_PreservesKopecks(OperationType type, string sign)
    {
        var converter = new TransactionAmountConverter();
        var result = converter.Convert(new object[] { 1234.56m, type }, typeof(string), null, RuCulture);
        var expected = $"{sign}{1234.56m.ToString("N2", RuCulture)} ₽";
        result.Should().Be(expected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("wrong")]
    public void TransactionAmount_InvalidInput_ReturnsUnsetValue(object? amount)
    {
        var converter = new TransactionAmountConverter();
        var values = new object[] { amount!, OperationType.Income };
        var result = converter.Convert(values, typeof(string), null, RuCulture);
        result.Should().Be(DependencyProperty.UnsetValue);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData(" ", true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(0, true)]
    public void BoolToVisibility_HandlesBoundValues(object? value, bool visible)
    {
        var converter = new BoolToVisibilityConverter();
        var result = converter.Convert(value, typeof(Visibility), null, RuCulture);
        result.Should().Be(visible ? Visibility.Visible : Visibility.Collapsed);
    }

    [Fact]
    public void BoolToVisibility_UnsetValue_IsCollapsed_AndInverseVisible()
    {
        var converter = new BoolToVisibilityConverter();
        converter.Convert(DependencyProperty.UnsetValue, typeof(Visibility), null, RuCulture)
            .Should().Be(Visibility.Collapsed);
        converter.Convert(DependencyProperty.UnsetValue, typeof(Visibility), "inverse", RuCulture)
            .Should().Be(Visibility.Visible);
    }
}
