using AutoKassa.Helpers;
using FluentAssertions;
using Xunit;

namespace AutoKassa.Tests.Helpers;

public class TypedCommandTests
{
    [Fact]
    public void Commands_WrongParameterType_AreDisabledAndDoNotExecute()
    {
        var asyncCalls = 0;
        var syncCalls = 0;
        var asyncCommand = new AsyncRelayCommand<int>(_ => { asyncCalls++; return Task.CompletedTask; });
        var syncCommand = new RelayCommand<int>(_ => syncCalls++);

        asyncCommand.CanExecute("wrong").Should().BeFalse();
        syncCommand.CanExecute("wrong").Should().BeFalse();
        asyncCommand.Execute("wrong");
        syncCommand.Execute("wrong");

        asyncCalls.Should().Be(0);
        syncCalls.Should().Be(0);
    }

    [Fact]
    public void Commands_NullableAndReferenceParameters_AcceptNull()
    {
        int? nullableValue = 1;
        string? referenceValue = "value";
        var nullableCommand = new RelayCommand<int?>(value => nullableValue = value);
        var referenceCommand = new RelayCommand<string>(value => referenceValue = value);

        nullableCommand.CanExecute(null).Should().BeTrue();
        referenceCommand.CanExecute(null).Should().BeTrue();
        nullableCommand.Execute(null);
        referenceCommand.Execute(null);

        nullableValue.Should().BeNull();
        referenceValue.Should().BeNull();
    }

    [Fact]
    public void Commands_NonNullableValueType_RejectsNull()
    {
        var asyncCommand = new AsyncRelayCommand<int>(_ => Task.CompletedTask);
        var syncCommand = new RelayCommand<int>(_ => { });

        asyncCommand.CanExecute(null).Should().BeFalse();
        syncCommand.CanExecute(null).Should().BeFalse();
    }
}
