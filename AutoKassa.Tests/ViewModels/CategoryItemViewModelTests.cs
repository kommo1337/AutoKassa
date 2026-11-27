using System.Reflection;
using AutoKassa.Models;
using AutoKassa.Models.Enums;
using AutoKassa.Services;
using AutoKassa.Tests.Infrastructure;
using AutoKassa.ViewModels;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AutoKassa.Tests.ViewModels;

public class CategoryItemViewModelTests
{
    [Fact]
    public async Task Rename_UpdateFailure_RollsBackAndShowsError()
    {
        var toast = new FakeToastNotificationService();
        var vm = CreateItem(toast);
        vm.StartRenameCommand.Execute(null);
        vm.Name = "after";

        vm.CommitRenameCommand.Execute(null);
        await TestWaitHelper.WaitUntilAsync(() => toast.LastError != null);

        vm.Name.Should().Be("before");
        vm.Model.Name.Should().Be("before");
        vm.HasErrors.Should().BeFalse();
        toast.LastError.Should().Be("db failure");
    }

    [Fact]
    public async Task SelectColor_UpdateFailure_RollsBackAndShowsError()
    {
        var toast = new FakeToastNotificationService();
        var vm = CreateItem(toast);

        vm.SelectColorCommand.Execute("#ffffff");
        await TestWaitHelper.WaitUntilAsync(() => toast.LastError != null);

        vm.Color.Should().Be("#112233");
        vm.Model.Color.Should().Be("#112233");
        toast.LastError.Should().Be("db failure");
    }

    [Fact]
    public async Task AddCategory_Failure_ShowsErrorAndDoesNotAddItem()
    {
        var proxy = DispatchProxy.Create<ICategoryService, CategoryServiceProxy>();
        ((CategoryServiceProxy)(object)proxy).AddHandler = _ => throw new InvalidOperationException("db failure");
        var toast = new FakeToastNotificationService();
        using var vm = new CategoryManagerViewModel(proxy, toast);

        vm.AddExpenseCategoryCommand.Execute(null);
        await TestWaitHelper.WaitUntilAsync(() => toast.LastError != null);

        vm.ExpenseCategories.Should().BeEmpty();
        toast.LastError.Should().Be("db failure");
    }

    [Fact]
    public void SystemCategory_RenameIsNotAvailable()
    {
        var vm = new CategoryItemViewModel(
            new Category { Id = 11, Name = "Погашение кредита", Color = "#112233", Type = OperationType.Expense, IsSystem = true },
            DispatchProxy.Create<ICategoryService, CategoryServiceProxy>(),
            _ => { },
            new FakeToastNotificationService());

        vm.StartRenameCommand.Execute(null);

        vm.IsRenaming.Should().BeFalse();
        vm.CanRename.Should().BeFalse();
        vm.CanDelete.Should().BeFalse();
    }

    [Fact]
    public async Task DeleteCategory_WithOnlySoftDeletedHistory_DeactivatesInstead()
    {
        var (factory, connection) = TestDatabase.CreateWithFactory();
        await using var context = factory.CreateDbContext();
        try
        {
            var category = TestDatabase.SeedExpenseCategory(context, "Скрываемая");
            var transaction = TestDatabase.SeedTransaction(context, category.Id, 100m);
            transaction.IsDeleted = true;
            await context.SaveChangesAsync();
            var service = new CategoryService(factory, new ReferenceDataCache(factory, new DataChangeService()));
            var toast = new FakeToastNotificationService();
            using var vm = new CategoryManagerViewModel(service, toast);
            await vm.LoadAsync();
            var item = vm.ExpenseCategories.Single(c => c.Model.Id == category.Id);

            item.DeleteCommand.Execute(null);
            await TestWaitHelper.WaitUntilAsync(() => vm.ExpenseCategories.All(c => c.Model.Id != category.Id));

            context.ChangeTracker.Clear();
            (await context.Categories.SingleAsync(c => c.Id == category.Id)).IsActive.Should().BeFalse();
            toast.LastUndoAction.Should().NotBeNull();
            toast.LastError.Should().BeNull();
        }
        finally
        {
            connection.Dispose();
        }
    }

    private static CategoryItemViewModel CreateItem(FakeToastNotificationService toast)
    {
        var proxy = DispatchProxy.Create<ICategoryService, CategoryServiceProxy>();
        ((CategoryServiceProxy)(object)proxy).UpdateHandler = _ => throw new InvalidOperationException("db failure");
        return new CategoryItemViewModel(
            new Category { Id = 1, Name = "before", Color = "#112233", Type = OperationType.Expense },
            proxy,
            _ => { },
            toast);
    }

    private class CategoryServiceProxy : DispatchProxy
    {
        public Func<Category, Task<Category>>? AddHandler { get; set; }
        public Func<Category, Task<Category>>? UpdateHandler { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == nameof(ICategoryService.AddAsync))
                return AddHandler!((Category)args![0]!);
            if (targetMethod?.Name == nameof(ICategoryService.UpdateAsync))
                return UpdateHandler!((Category)args![0]!);
            throw new NotSupportedException(targetMethod?.Name);
        }
    }
}
