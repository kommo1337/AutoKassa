using AutoKassa.Models;
using AutoKassa.Services;
using AutoKassa.Services.Backup;
using AutoKassa.Services.Backup.YandexDisk;
using AutoKassa.Services.Dashboard;
using AutoKassa.Services.Settings;
using AutoKassa.Services.Transactions;
using AutoKassa.ViewModels;
using AutoKassa.ViewModels.Reports;
using AutoKassa.Views;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows;

namespace AutoKassa
{
    /// <summary>
    /// Главный класс приложения с настройкой Dependency Injection
    /// </summary>
    public partial class App : Application
    {
        private ServiceProvider _serviceProvider;

        /// <summary>
        /// Конфигурирование DI контейнера при запуске приложения
        /// </summary>
        protected override void OnStartup(StartupEventArgs e)
        {
            // Инициализируем Serilog ДО всего остального, чтобы ловить ошибки старта
            var logPath = System.IO.Path.Combine(
                System.IO.Path.GetDirectoryName(System.Reflection.Assembly.GetExecutingAssembly().Location)!,
                "logs", "autokassa-.log");

            Log.Logger = new LoggerConfiguration()
                .MinimumLevel.Information()
                .WriteTo.File(
                    logPath,
                    rollingInterval: RollingInterval.Day,
                    retainedFileCountLimit: 30,
                    outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level:u3}] {Message:lj}{NewLine}{Exception}")
                .CreateLogger();

            // Глобальные обработчики необработанных исключений
            DispatcherUnhandledException += (_, args) =>
            {
                args.Handled = HandleFatalUiException(args.Exception, () => ShowFatalError(args.Exception), Shutdown);
            };

            AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            {
                Log.Fatal(args.ExceptionObject as Exception, "Необработанное исключение домена приложения");
                Log.CloseAndFlush();
            };

            System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, args) =>
            {
                Log.Error(args.Exception, "Необработанное исключение в Task");
                args.SetObserved();
            };

            Log.Information("=== AutoKassa запуск, версия {Version} ===",
                System.Reflection.Assembly.GetExecutingAssembly().GetName().Version);

            try
            {
                base.OnStartup(e);
            }
            catch (Exception ex)
            {
                Log.Fatal(ex, "Критическая ошибка при OnStartup(base)");
                ShowFatalError(ex);
                Shutdown(1);
                return;
            }

            // Создаем коллекцию сервисов
            var services = new ServiceCollection();

            // Регистрация сервисов
            ConfigureServices(services);

            // Создаем провайдер сервисов
            try
            {
                _serviceProvider = services.BuildServiceProvider();
            }
            catch (Exception ex)
            {
                Log.Fatal(ex, "Ошибка построения DI контейнера");
                ShowFatalError(ex);
                Shutdown(1);
                return;
            }

            // Асинхронная инициализация выполняется синхронно на фоновом потоке,
            // чтобы избежать deadlock на UI-потоке и позволить обработать ошибки.
            try
            {
                Task.Run(() => InitializeAsync(_serviceProvider)).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                Log.Fatal(ex, "Ошибка инициализации приложения (миграция БД / настройки)");
                ShowFatalError(ex);
                Shutdown(1);
                return;
            }

            try
            {
                // Модальные диалоги до главного окна: при ShutdownMode.OnLastWindowClose
                // (по умолчанию) закрытие единственного на тот момент окна инициирует
                // Application.Shutdown(), и показанный следом MainWindow уже не спасает —
                // приложение завершается сразу после старта. Отключаем на время диалогов.
                ShutdownMode = ShutdownMode.OnExplicitShutdown;

                // Проверяем, установлен ли пароль
                var settingsService = _serviceProvider.GetRequiredService<ISettingsService>();
                var passwordWasSet = settingsService.IsPasswordSet();

                if (!passwordWasSet)
                {
                    // Пароль не установлен - показываем экран первоначальной настройки
                    var setupViewModel = _serviceProvider.GetRequiredService<InitialSetupViewModel>();
                    var setupWindow = new InitialSetupView(setupViewModel);

                    var result = setupWindow.ShowDialog();

                    if (result != true)
                    {
                        // Пользователь закрыл окно настройки - закрываем приложение
                        Log.Information("Пользователь закрыл начальную настройку — завершение");
                        Shutdown();
                        return;
                    }
                }

                // Показываем главное окно
                var mainWindow = _serviceProvider.GetRequiredService<MainWindow>();
                MainWindow = mainWindow;
                mainWindow.Show();

                if (ShouldShowStartupLock(settingsService.GetSettings(), passwordWasSet))
                {
                    var lockService = _serviceProvider.GetRequiredService<ILockService>();
                    lockService.Lock();
                    if (lockService.IsLocked)
                        return;
                }

                // Возвращаем штатное завершение при закрытии последнего окна
                ShutdownMode = ShutdownMode.OnLastWindowClose;
                Log.Information("Главное окно открыто");

                // Координатор автобэкапа: немедленная проверка после открытия главного окна,
                // затем периодическая (раз в час). Исключения рабочего цикла логируются внутри.
                _serviceProvider.GetRequiredService<IAutomaticBackupService>().Start();
            }
            catch (Exception ex)
            {
                Log.Fatal(ex, "Ошибка создания или показа главного окна");
                ShowFatalError(ex);
                Shutdown(1);
            }
        }

        /// <summary>
        /// Асинхронная инициализация: миграции БД и разогрев кеша настроек.
        /// </summary>
        private static async Task InitializeAsync(IServiceProvider serviceProvider)
        {
            var contextFactory = serviceProvider.GetRequiredService<Microsoft.EntityFrameworkCore.IDbContextFactory<AppDbContext>>();
            await SettingsService.MigrateAsync(contextFactory).ConfigureAwait(false);

            var settingsService = serviceProvider.GetRequiredService<ISettingsService>();
            // Разогреваем кеш настроек, чтобы все sync-чтения работали без I/O
            await settingsService.GetSettingsAsync().ConfigureAwait(false);
        }

        internal static bool ShouldShowStartupLock(AppSettings settings, bool passwordWasSet) =>
            passwordWasSet && settings.RequirePasswordOnStartup;

        internal static bool HandleFatalUiException(Exception exception, Action showFatalError, Action<int> shutdown)
        {
            Log.Fatal(exception, "Необработанное исключение UI (Dispatcher)");
            showFatalError();
            shutdown(1);
            return true;
        }

        internal const string FatalErrorMessage =
            "Критическая ошибка. Приложение будет закрыто.\n\n" +
            "Подробности доступны в файле журнала logs/autokassa-*.log, если его удалось создать.";

        private static void ShowFatalError(Exception _)
        {
            var window = new Window
            {
                Title = "AutoKassa — Ошибка",
                Width = 440,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                ResizeMode = ResizeMode.NoResize,
                Content = new System.Windows.Controls.StackPanel
                {
                    Margin = new Thickness(24),
                    Children =
                    {
                        new System.Windows.Controls.TextBlock
                        {
                            Text = FatalErrorMessage,
                            TextWrapping = TextWrapping.Wrap,
                            Margin = new Thickness(0, 0, 0, 20)
                        },
                        new System.Windows.Controls.Button
                        {
                            Content = "Закрыть",
                            Width = 100,
                            HorizontalAlignment = HorizontalAlignment.Right,
                            IsDefault = true
                        }
                    }
                }
            };
            var button = (System.Windows.Controls.Button)((System.Windows.Controls.StackPanel)window.Content).Children[1];
            button.Click += (_, _) => window.Close();
            window.ShowDialog();
        }

        /// <summary>
        /// Конфигурация сервисов для DI
        /// </summary>
        internal static void ConfigureServices(IServiceCollection services)
        {
            // Фабрика DbContext — единственный способ доступа к БД для сервисов.
            // AppDbContext намеренно не регистрируется для прямого инжектирования:
            // контекст создаётся короткоживущим через IDbContextFactory на каждую операцию.
            // Пулинг переиспользует экземпляры контекста и снижает аллокации на слабом железе.
            // Строка подключения задаётся здесь, а не в OnConfiguring: при пулинге контекстов
            // модифицировать DbContextOptions в OnConfiguring запрещено (EF Core бросает
            // InvalidOperationException). Per-connection PRAGMA (synchronous/temp_store/cache_size)
            // выставляет SqlitePragmaInterceptor при каждом открытии соединения.
            services.AddPooledDbContextFactory<AppDbContext>(options =>
            {
                options.UseSqlite(AppDbContext.GetConnectionString());
                options.AddInterceptors(new SqlitePragmaInterceptor());
            });

            // Регистрация базовых сервисов
            services.AddSingleton<INavigationService, AutoKassa.Services.NavigationService>();
            services.AddSingleton<IPasswordService, PasswordService>();
            services.AddSingleton<ISettingsService, SettingsService>();
            services.AddSingleton<IDialogService, DialogService>();
            services.AddSingleton<IToastNotificationService, ToastNotificationService>();
            services.AddSingleton<ILockService, LockService>();
            services.AddTransient<ITransactionService, TransactionService>();
            services.AddTransient<ITransactionListService, TransactionListService>();
            services.AddTransient<ITransactionGroupingService, TransactionGroupingService>();
            services.AddTransient<IInlineTransactionService, InlineTransactionService>();
            services.AddTransient<ITransactionSelectionService, TransactionSelectionService>();
            services.AddTransient<ICategoryService, CategoryService>();
            services.AddTransient<ICounterpartyService, CounterpartyService>();
            services.AddTransient<Services.Receipts.IDebtReceiptService, Services.Receipts.DebtReceiptService>();
            services.AddTransient<Services.Receipts.IDebtReceiptExportService, Services.Receipts.DebtReceiptExportService>();
            services.AddTransient<Services.Receipts.IDebtReceiptPrintService, Services.Receipts.DebtReceiptPrintService>();
            services.AddTransient<Services.Receipts.IOrganizationProfileService, Services.Receipts.OrganizationProfileService>();
            services.AddTransient<IDebtService, DebtService>();
            services.AddTransient<IReportService, ReportService>();
            services.AddTransient<ICreditCardService, CreditCardService>();
            services.AddSingleton<IExportService, ExportService>();
            services.AddSingleton<IDataChangeService, DataChangeService>();
            services.AddSingleton<Services.Debts.IDebtEditViewModelFactory, Services.Debts.DebtEditViewModelFactory>();
            services.AddSingleton<Services.Debts.IDebtReceiptViewModelFactory, Services.Debts.DebtReceiptViewModelFactory>();

            // Кэш справочников: singleton, используется transient-сервисами
            // категорий/контрагентов/карт; инвалидируется ими при мутациях
            // и полностью — по IDataChangeService.DataChanged.
            services.AddSingleton<ReferenceDataCache>();

            // Сервисы настроек (декомпозиция SettingsViewModel)
            services.AddSingleton<ISettingsMapper, SettingsMapper>();
            services.AddSingleton<ISettingsValidator, SettingsValidator>();
            services.AddSingleton<IAppInfoService, AppInfoService>();
            services.AddSingleton<IBackupCoordinator, BackupCoordinator>();

            // Облачное резервное копирование на Яндекс Диск (OAuth/PKCE, папка приложения app:/).
            // Состояние (токен, очередь) — Singleton; координатор сериализует расписание проверок.
            // Общий HttpClient без встроенного Timeout: лимиты запросов и загрузки применяет
            // YandexDiskApiClient через связанные CancellationTokenSource (YD-07) — таймаут
            // превращается в повторяемый YandexDiskTransientException, а не в ложную отмену.
            services.AddSingleton<HttpClient>(_ => new HttpClient { Timeout = Timeout.InfiniteTimeSpan });
            var yandexOptions = YandexDiskOptions.Load();
            // ClientId, введённый пользователем (IYandexDiskClientIdStore), имеет приоритет
            // над appsettings.json — портативная установка может лежать в каталоге без прав записи.
            YandexDiskClientIdStore.ApplyStoredOverride(yandexOptions);
            services.AddSingleton<YandexDiskOptions>(yandexOptions);
            services.AddSingleton<IYandexDiskClientIdStore, YandexDiskClientIdStore>();
            services.AddSingleton<IYandexDiskTokenStore, DpapiYandexDiskTokenStore>();
            services.AddSingleton<IYandexDiskAuthService, YandexDiskAuthService>();
            services.AddSingleton<IYandexDiskApiClient, YandexDiskApiClient>();
            services.AddSingleton<IYandexDiskBackupService, YandexDiskBackupService>();
            services.AddSingleton<IAutomaticBackupService, AutomaticBackupService>();
            // Буфер обмена за интерфейсом: команды VM выполняются на UI-потоке (STA), тесты подменяют фейком.
            services.AddSingleton<IClipboardService, ClipboardService>();

            // Регистрация фабрики отчётных ViewModel (убирает static Service Locator)
            services.AddSingleton<IReportViewModelFactory, ReportViewModelFactory>();

            // Регистрация фабрики редактирования операции (убирает дублирование создания VM)
            services.AddSingleton<ITransactionEditViewModelFactory, TransactionEditViewModelFactory>();

            // Регистрация фасадного сервиса дашборда (декомпозиция God-object VM)
            services.AddTransient<IDashboardService, DashboardService>();

            // Регистрация координаторов дашборда
            services.AddTransient<IDashboardPeriodCoordinator, DashboardPeriodCoordinator>();
            services.AddTransient<IDashboardTransactionCoordinator, DashboardTransactionCoordinator>();

            // Регистрация ViewModels
            services.AddTransient<MainWindowViewModel>();
            services.AddTransient<InitialSetupViewModel>();
            // Страницы верхнего уровня (вкладки) — singleton-ы: живут всё время работы
            // приложения, не пересоздаются при навигации (см. IPageViewModel),
            // обновление данных — через _needsRefresh по IDataChangeService.DataChanged.
            services.AddSingleton<DashboardViewModel>();
            services.AddSingleton<TransactionsViewModel>();
            services.AddTransient<TransactionEditViewModel>();
            services.AddSingleton<CategoriesViewModel>();
            services.AddTransient<CategoryManagerViewModel>();
            services.AddSingleton<ReportsViewModel>();
            services.AddTransient<BalanceReportViewModel>();
            services.AddTransient<CategoryReportViewModel>();
            services.AddTransient<TransactionDetailReportViewModel>();
            services.AddTransient<DebtReportViewModel>();
            services.AddSingleton<DebtsViewModel>();
            services.AddTransient<DebtReceiptViewModel>();
            services.AddTransient<OrganizationProfileEditViewModel>();
            services.AddSingleton<CreditCardsViewModel>();
            services.AddTransient<CreditCardEditViewModel>();
            services.AddTransient<CreditCardRepaymentViewModel>();
            services.AddTransient<ReconciliationViewModel>();
            services.AddSingleton<SettingsViewModel>();
            services.AddTransient<ChangePasswordViewModel>();
            services.AddTransient<LockScreenViewModel>();
            services.AddTransient<PasswordRecoveryViewModel>();
            // Диалог ввода ClientId Яндекс Диска (открывается из облачного региона настроек).
            services.AddTransient<YandexClientIdDialogViewModel>();

            // Регистрация Views
            services.AddTransient<ChangePasswordView>();
            services.AddTransient<LockScreenView>();
            services.AddTransient<YandexClientIdDialogView>();
            services.AddTransient<OrganizationProfileEditView>();

            services.AddSingleton<MainWindow>(provider =>
            {
                var viewModel = provider.GetRequiredService<MainWindowViewModel>();
                var toastService = provider.GetRequiredService<IToastNotificationService>();
                return new MainWindow(viewModel, toastService);
            });
        }

        /// <summary>
        /// Очистка ресурсов при закрытии приложения
        /// </summary>
        protected override void OnExit(ExitEventArgs e)
        {
            Log.Information("=== AutoKassa завершение ===");

            // Останавливаем координатор автобэкапа: отменяем активную операцию и ограниченно
            // ждём её завершения, чтобы не рвать выгрузку посреди записи файла.
            var automaticBackup = _serviceProvider?.GetService<IAutomaticBackupService>();
            var canDisposeProvider = StopAutomaticBackupBeforeExit(automaticBackup);

            Log.CloseAndFlush();
            if (canDisposeProvider)
                _serviceProvider?.Dispose();
            base.OnExit(e);
        }

        internal static bool StopAutomaticBackupBeforeExit(IAutomaticBackupService? automaticBackup)
        {
            if (automaticBackup == null)
                return true;

            try
            {
                return automaticBackup.StopAsync().GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Ошибка остановки координатора автобэкапа при выходе — DI не будет освобождён");
                return false;
            }
        }

    }
}