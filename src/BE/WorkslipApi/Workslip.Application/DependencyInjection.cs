using System.Reflection;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using Workslip.Application.Auth;
using Workslip.Application.Auth.Authy;
using Workslip.Application.Auditing;
using Workslip.Application.Conversations;
using Workslip.Application.Worksheets;
using Workslip.Application.Invitations;
using Workslip.Application.Inventory;
using Workslip.Application.Jobs;
using Workslip.Application.Organizations;
using Workslip.Application.Users;
using Workslip.Application.Customers;
using Workslip.Application.Documents;
using Workslip.Application.Images;
using Workslip.Application.ModuleAccess;
using Workslip.Application.Notifications;

namespace Workslip.Application;

public static class DependencyInjection
{
public static IServiceCollection AddWorkslipApplication(this IServiceCollection services)
{
    services.AddScoped<JobService>();
    services.AddScoped<JobLifecycleService>();
    services.AddScoped<AuthorizedJobService>();
    services.AddScoped<IJobService, QualityIntegrityJobService>();
    services.AddScoped<IJobOverviewService, JobOverviewService>();
    services.AddScoped<IJobAuditorScopeService, JobAuditorScopeService>();
    services.AddScoped<IJobAssignmentValidator, JobAssignmentValidator>();
    services.AddScoped<IJobAssignmentService, JobAssignmentService>();
    services.AddScoped<IJobConversationService, JobConversationService>();
    services.AddScoped<JobValidationService>();
    services.AddScoped<JobDeletionNotificationService>();
    services.AddScoped<IAuditorService, AuditorService>();
    services.AddScoped<IInventoryService, InventoryService>();
    services.AddScoped<IOrganizationService, OrganizationService>();
    services.AddScoped<IOrganizationSessionService, OrganizationSessionService>();
    services.AddScoped<IUserService, UserService>();
    services.AddScoped<IUserBillingService, UserBillingService>();
    services.AddScoped<ISuperAdminUserService, SuperAdminUserService>();
    services.AddScoped<UserEntraService>();
    services.AddScoped<IUserEntraService>(serviceProvider =>
        serviceProvider.GetRequiredService<UserEntraService>());
    services.AddScoped<ISuperadminEntraService>(serviceProvider =>
        serviceProvider.GetRequiredService<UserEntraService>());
    services.AddScoped<IAuthService, AuthService>();
    services.AddScoped<IAuthyLoginService, AuthyLoginService>();
    services.AddScoped<IEntraProfileReader, EntraProfileReader>();
    services.AddSingleton(new RefreshSessionPolicy(
        AbsoluteLifetime: TimeSpan.FromDays(90),
        IdleLifetime: TimeSpan.FromDays(14),
        ConcurrentRefreshGrace: TimeSpan.FromSeconds(30),
        CleanupRetention: TimeSpan.FromDays(7)));
    services.AddScoped<IRefreshSessionService, RefreshSessionService>();
    services.AddScoped<IInvitationService, InvitationService>();
    services.AddScoped<IInvitationStatusService, InvitationStatusService>();
    services.AddScoped<IWorksheetService, WorksheetService>();
    services.AddScoped<IReferenceDataService, ReferenceDataService>();
    services.AddScoped<ICustomerService, CustomerService>();
    services.AddScoped<IDocumentService, DocumentService>();
    services.AddScoped<IDocumentAttachmentService, DocumentAttachmentService>();
    services.AddScoped<IImageService, ImageService>();
    services.AddScoped<INotificationService, NotificationService>();
    services.AddScoped<IPushSubscriptionService, PushSubscriptionService>();

    // Hosts that do not register the database keep every module on. The infrastructure
    // registration replaces this with the stored allowlist when the API starts.
    services.AddScoped<IWorkslipModuleAccess, AllModulesEnabledAccess>();
    services.AddScoped<IShopAccountService, ShopAccountService>();

    // Add FluentValidation validators (scans the entire assembly)
    services.AddValidatorsFromAssembly(Assembly.GetExecutingAssembly());
    return services;
}
}
