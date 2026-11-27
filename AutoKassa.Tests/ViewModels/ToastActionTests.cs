using System.Reflection;
using AutoKassa.Views;
using FluentAssertions;
using Xunit;

namespace AutoKassa.Tests.ViewModels;

public class ToastActionTests
{
    [Fact]
    public async Task ExecuteActionAsync_ExceptionAfterAwait_IsReportedWithoutRethrow()
    {
        var method = typeof(ToastOverlayView).GetMethod("ExecuteActionAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
        Exception? observed = null;

        var task = (Task)method.Invoke(null, new object[]
        {
            new Func<Task>(async () =>
            {
                await Task.Yield();
                throw new InvalidOperationException("restore failed");
            }),
            new Action<Exception>(ex => observed = ex)
        })!;
        await task;

        observed.Should().BeOfType<InvalidOperationException>();
    }
}
