using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Workslip.Application;
using Workslip.Application.Auth;
using Workslip.Application.Auth.Authy;
using Workslip.Application.Auditing;
using Workslip.Application.Common;
using Workslip.Application.Conversations;
using Workslip.Application.Customers;
using Workslip.Application.Diagnostics;
using Workslip.Application.Documents;
using Workslip.Application.Images;
using Workslip.Application.Invitations;
using Workslip.Application.Inventory;
using Workslip.Application.Jobs;
using Workslip.Application.Notifications;
using Workslip.Application.Operations;
using Workslip.Application.ModuleAccess;
using Workslip.Application.Organizations;
using Workslip.Application.Users;
using Workslip.Application.Worksheets;
using Workslip.Infrastructure.Configuration;
using Workslip.Infrastructure.Diagnostics;
using Workslip.Infrastructure.Invitations;
using Workslip.Infrastructure.Jobs;
using Workslip.Infrastructure.Notifications;
using Workslip.Infrastructure.Operations;
using Workslip.Infrastructure.ModuleAccess;
using Workslip.Infrastructure.Repositories;
using Workslip.Application.Integrations;
using Workslip.Application.LeaderAnalysis;
using Microsoft.Extensions.Options;
using Workslip.Infrastructure.Reporting;
using Workslip.Infrastructure.Resilience;
using Workslip.Infrastructure.Schema;
using Workslip.Infrastructure.Storage;
using Workslip.Infrastructure.Transactions;

namespace Workslip.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddWorkslipInfrastructure(
        this IServiceCollection services,
        bool includeHostedServices = true)
    {
        services.AddSingleton<IDatabaseRetryPolicy, PollyDatabaseRetryPolicy>();
        services.AddSingleton<ISqlConnectionFactory, SqlConnectionFactory>();
        services.AddScoped<IApplicationTransactionFactory, EfApplicationTransactionFactory>();

        services.AddScoped<JobReopenReasonContext>();
        services.AddScoped<TenantIntegrityInterceptor>();
        services.AddScoped<JobStatusTransitionInterceptor>();
        services.AddScoped<ApprovedJobImmutabilityGuard>();
        services.AddScoped<AuditInterceptor>();
        services.AddScoped<WorksheetDailyHoursInterceptor>();
        services.AddScoped<WorksheetFinalizationGuard>();

        services.AddDbContext<SqlDbContext>((sp, options) =>
        {
            var configuration = sp.GetRequiredService<IConfiguration>();
            var connectionString = SqlConnectionFactory.ResolveConnectionString(configuration);
            options.UseSqlServer(connectionString);

            var tenantIntegrityInterceptor = sp.GetRequiredService<TenantIntegrityInterceptor>();
            var transitionInterceptor = sp.GetRequiredService<JobStatusTransitionInterceptor>();
            var approvedJobImmutabilityGuard = sp.GetRequiredService<ApprovedJobImmutabilityGuard>();
            var auditInterceptor = sp.GetRequiredService<AuditInterceptor>();
            var worksheetDailyHoursInterceptor = sp.GetRequiredService<WorksheetDailyHoursInterceptor>();
            var worksheetFinalizationGuard = sp.GetRequiredService<WorksheetFinalizationGuard>();
            options.AddInterceptors(
                tenantIntegrityInterceptor,
                transitionInterceptor,
                approvedJobImmutabilityGuard,
                auditInterceptor,
                worksheetDailyHoursInterceptor,
                worksheetFinalizationGuard);

            options.ConfigureWarnings(warnings =>
                warnings.Throw(RelationalEventId.MultipleCollectionIncludeWarning));
        });

        services.AddScoped<IAuthyUserStore, EfAuthyUserStore>();
        services.AddScoped<IAssignmentRepository, EfAssignmentRepository>();
        services.AddScoped<IJobAssignmentScopeRepository, EfJobAssignmentScopeRepository>();
        services.AddScoped<IJobAuditorScopeRepository, EfJobAuditorScopeRepository>();
        services.AddScoped<IAuditorRepository, SqlAuditorRepository>();
        services.AddScoped<IJobConversationRepository, SqlJobConversationRepository>();
        services.AddScoped<ICustomerRepository, EfCustomerRepository>();
        services.AddScoped<IDocumentRepository, SqlDocumentRepository>();
        services.AddScoped<IDocumentAttachmentRepository, SqlDocumentAttachmentRepository>();
        services.AddScoped<IInventoryRepository, SqlInventoryRepository>();
        services.AddScoped<IInviteRepository, EfInviteRepository>();
        services.AddScoped<IInvitationStatusRepository, EfInviteRepository>();
        services.AddScoped<IJobLinkRepository, EfJobLinkRepository>();
        services.AddScoped<EfJobRepository>();
        services.AddScoped<IJobRepository>(serviceProvider =>
            new BillingAwareJobRepository(
                serviceProvider.GetRequiredService<EfJobRepository>(),
                serviceProvider.GetRequiredService<SqlDbContext>(),
                serviceProvider.GetRequiredService<JobReopenReasonContext>()));
        services.AddScoped<IOrganizationRepository, EfOrganizationRepository>();
        services.AddScoped<IOrganizationAdministrationRepository, EfOrganizationRepository>();
        services.AddScoped<IShopAccountRepository, EfOrganizationRepository>();
        services.AddScoped<IOrganizationModuleEntitlementReader, EfOrganizationModuleEntitlementReader>();
        services.AddScoped<IWorkslipModuleAccess, EntitlementModuleAccess>();
        services.AddScoped<IUserRepository, EfUserRepository>();
        services.AddScoped<IRefreshSessionRepository, EfRefreshSessionRepository>();
        services.AddScoped<ISuperAdminUserRepository, EfSuperAdminUserRepository>();
        services.AddScoped<SqlUserBillingRepository>();
        services.AddScoped<IUserBillingRepository, HistorySafeUserBillingRepository>();
        services.AddScoped<IAccountingSyncRepository, SqlAccountingSyncRepository>();
        services.AddScoped<IEconomicConnectionStore, SqlEconomicConnectionStore>();
        services.AddScoped<IEconomicConnectionService, EconomicConnectionService>();
        services.AddScoped<IAccountingOperationsService, AccountingOperationsService>();
        services.AddScoped<IWorksheetRepository, EfWorksheetRepository>();
        services.AddSingleton<IMonthlyHoursPdfGenerator, MonthlyCostingPdfGenerator>();
        services.AddScoped<IReferenceDataRepository, EfReferenceDataRepository>();
        services.AddScoped<INotificationRepository, EfNotificationRepository>();
        services.AddScoped<IJobViewRepository, EfJobViewRepository>();
        services.AddScoped<InstallationBaselineProvisioner>();
        services.AddScoped<PlatformIdentityBootstrapper>();
        services.AddScoped<DevelopmentDatabaseSeeder>();

        services.AddSingleton<IJobImageThumbnailer, BoundedJobImageThumbnailer>();
        services.AddSingleton<IImageStorage>(serviceProvider =>
        {
            var environment = serviceProvider.GetRequiredService<IHostEnvironment>();
            return environment.IsDevelopment()
                ? ActivatorUtilities.CreateInstance<LocalImageStorage>(serviceProvider)
                : ActivatorUtilities.CreateInstance<AzureBlobImageStorage>(serviceProvider);
        });
        services.AddSingleton<IDocumentAttachmentStorage>(serviceProvider =>
        {
            var environment = serviceProvider.GetRequiredService<IHostEnvironment>();
            return environment.IsDevelopment()
                ? ActivatorUtilities.CreateInstance<LocalDocumentAttachmentStorage>(serviceProvider)
                : ActivatorUtilities.CreateInstance<AzureBlobDocumentAttachmentStorage>(serviceProvider);
        });

        services.AddOptions<PowerBiExportOptions>()
            .Configure<IConfiguration>((options, config) =>
                config.GetSection(PowerBiExportOptions.SectionName).Bind(options));
        services.AddSingleton<IPowerBiWorksheetExportStorage, AzureBlobPowerBiWorksheetExportStorage>();
        services.AddScoped<PowerBiWorksheetExportScopeResolver>();
        services.AddSingleton<Workslip.Application.ModuleAccess.IWorkslipCustomerFeatures>(provider =>
            new Workslip.Infrastructure.ModuleAccess.AuthyCustomerFeatures(provider.GetRequiredService<IConfiguration>()));

        services.AddHttpClient<IErrorDiagnosticsService, ApplicationInsightsErrorDiagnosticsService>(client =>
        {
            client.BaseAddress = new Uri("https://api.loganalytics.azure.com/");
            client.Timeout = TimeSpan.FromSeconds(15);
        });

        services.AddOptions<GitHubActionsControlCenterOptions>()
            .Configure<IConfiguration>((options, config) =>
                config.GetSection(GitHubActionsControlCenterOptions.SectionName).Bind(options));
        services.AddHttpClient<IAutomationRunProvider, GitHubActionsAutomationRunProvider>(client =>
        {
            client.BaseAddress = new Uri("https://api.github.com/");
            client.Timeout = TimeSpan.FromSeconds(10);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Workslip-ControlCenter/1.0");
        });

        services.AddScoped<IEmailService, AcsEmailService>();
        services.AddSingleton<VapidKeyMaterial>();
        services.AddSingleton<IVapidPublicKeyProvider>(serviceProvider =>
            serviceProvider.GetRequiredService<VapidKeyMaterial>());
        services.AddScoped<IPushSender, WebPushSender>();
        services.AddScoped<PushNotificationProcessor>();

        services.AddScoped<IIntegrationEngine, IntegrationEngine>();
        services.AddScoped<IIntegrationProvider, MockAccountingProvider>();
        services.AddScoped<IAccountingProvider, MockAccountingProvider>();
        services.AddScoped<EconomicsProvider>();
        services.AddScoped<IIntegrationProvider>(serviceProvider => serviceProvider.GetRequiredService<EconomicsProvider>());
        services.AddScoped<IAccountingProvider>(serviceProvider => serviceProvider.GetRequiredService<EconomicsProvider>());
        services.AddScoped<IEconomicConnectionVerifier>(serviceProvider => serviceProvider.GetRequiredService<EconomicsProvider>());
        services.AddScoped<IDocumentSyncService, DocumentSyncService>();
        services.AddScoped<ILeaderEconomicsService, LeaderEconomicsService>();

        if (includeHostedServices)
        {
            services.AddHostedService<JobDeletionCleanupService>();
            services.AddHostedService<InviteEntraCleanupService>();
            services.AddHostedService<PushNotificationWorker>();
            services.AddHostedService<PowerBiWorksheetExportWorker>();
            services.AddHostedService<RefreshSessionCleanupService>();
        }

        services.AddOptions<VapidOptions>()
            .Configure<IConfiguration>((options, config) =>
                config.GetSection(VapidOptions.SectionName).Bind(options));

        return services;
    }
}
