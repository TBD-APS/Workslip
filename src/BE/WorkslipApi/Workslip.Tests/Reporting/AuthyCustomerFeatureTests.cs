using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Workslip.Application.ModuleAccess;
using Workslip.Application.Worksheets;
using Workslip.Application.Jobs;
using Workslip.Infrastructure.Reporting;
using Workslip.Infrastructure.Schema;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Workslip.Application.Auth;
using Workslip.Application.Users;
using Workslip.Domain.Models;
using Ardalis.Result;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Workslip.Api.Helpers;
using Workslip.Infrastructure.ModuleAccess;
using Xunit;

namespace Workslip.Tests.Reporting;

// Real original SDK + signed P256 assertions + exact machine/customer transport.
// SQL/HTTP/browser authorization evidence is owned by the existing disposable runners.
public sealed class AuthyCustomerFeatureTests : IAsyncLifetime
{
    private static readonly Guid NativeOrganization = Guid.Parse("a5400000-0000-4000-8000-000000000010");
    private readonly string directory = Directory.CreateTempSubdirectory("workslip-sdk-contract-").FullName;
    private readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private Process? process;
    private Dictionary<string, string?> settings = [];
    private IConfiguration configuration = null!;

    public async Task InitializeAsync()
    {
        var root = RepositoryRoot();
        var file = Path.Combine(directory, "synthetic.env");
        var start = new ProcessStartInfo("node") { WorkingDirectory = root, UseShellExecute = false,
            RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add(Path.Combine(root, "tools/boney/authy-runtime-fixture.mjs"));
        start.ArgumentList.Add(NativeOrganization.ToString("D")); start.ArgumentList.Add(file);
        process = Process.Start(start) ?? throw new InvalidOperationException("Synthetic protocol did not start.");
        _ = process.StandardOutput.ReadToEndAsync(); _ = process.StandardError.ReadToEndAsync();
        for (var n = 0; n < 200 && !File.Exists(file + ".json"); n++)
        {
            Assert.False(process.HasExited, "Synthetic protocol exited before publishing its configuration.");
            await Task.Delay(25);
        }
        var environment = JsonSerializer.Deserialize<Dictionary<string, string>>(await File.ReadAllTextAsync(file + ".json"))!;
        settings = environment.ToDictionary(pair => pair.Key.Replace("__", ":"), pair => (string?)pair.Value);
        settings["Workslip:SeedDevelopmentData"] = "true";
        configuration = Config(settings);
    }

    [Fact]
    public async Task Explicit_native_mapping_uses_original_signed_exchange_and_accepts_revision_zero()
    {
        using var reader = Reader(configuration);
        var actual = await reader.ReadAsync(NativeOrganization, CancellationToken.None);
        Assert.True(actual.IsSuccess);
        Assert.Equal(NativeOrganization, actual.Value.OrganizationId);
        Assert.Equal(0, actual.Value.Revision);
        Assert.True(actual.Value.PowerBiReporting);
        Assert.EndsWith("/organizations/a5400000-0000-4000-8000-000000000004/features", actual.Value.ManagementUrl);
        var state = await State(); Assert.Equal(1, state.GetProperty("exchanges").GetInt32()); Assert.Equal(1, state.GetProperty("reads").GetInt32());
        var foreign = await reader.ReadAsync(Guid.NewGuid(), CancellationToken.None);
        Assert.False(foreign.IsSuccess);
        state = await State(); Assert.Equal(1, state.GetProperty("exchanges").GetInt32()); Assert.Equal(1, state.GetProperty("reads").GetInt32());
    }

    [Fact]
    public async Task Customer_pause_and_outage_never_reuse_the_previously_enabled_result()
    {
        using var reader = Reader(configuration);
        Assert.True((await reader.ReadAsync(NativeOrganization, CancellationToken.None)).Value.PowerBiReporting);
        await SetState(new { enabled = false });
        var paused = await reader.ReadAsync(NativeOrganization, CancellationToken.None);
        Assert.True(paused.IsSuccess); Assert.False(paused.Value.PowerBiReporting); Assert.Equal(0, paused.Value.Revision);
        await SetState(new { unavailable = true });
        var unavailable = await reader.ReadAsync(NativeOrganization, CancellationToken.None);
        Assert.False(unavailable.IsSuccess);
        Assert.Equal(["customer_features_unavailable"], unavailable.Errors);
    }

    [Fact]
    public async Task Foreign_customer_payload_is_refused_by_the_original_SDK()
    {
        await SetState(new { foreignScope = true });
        using var reader = Reader(configuration);
        var actual = await reader.ReadAsync(NativeOrganization, CancellationToken.None);
        Assert.False(actual.IsSuccess); Assert.Equal(["customer_features_unavailable"], actual.Errors);
    }

    [Theory]
    [InlineData("CustomerFeatures:ClientId", "user@example.invalid")]
    [InlineData("CustomerFeatures:Organizations:0:Audience", "")]
    [InlineData("CustomerFeatures:Organizations:0:PrivateKeyFile", "relative.pem")]
    [InlineData("CustomerFeatures:Organizations:0:InferredTenant", "true")]
    public async Task Partial_optional_registration_closes_only_the_capability_without_an_outbound_call(string key, string value)
    {
        var input = new Dictionary<string, string?>(settings) { [key] = value };
        using var reader = new AuthyCustomerFeatures(Config(input));
        Assert.False((await reader.ReadAsync(NativeOrganization, CancellationToken.None)).IsSuccess);
        Assert.Equal(0, (await State()).GetProperty("exchanges").GetInt32());
    }

    [Fact]
    public void Production_never_selects_the_loopback_fixture_even_when_test_settings_are_present()
    {
        using var handler = CustomerFeatureUxBridge.Handler(configuration, new Environment("Production"));
        Assert.IsType<SocketsHttpHandler>(handler);
        var input = new Dictionary<string, string?>(settings) { ["Workslip:SeedDevelopmentData"] = "false" };
        using var notSeeded = CustomerFeatureUxBridge.Handler(Config(input), new Environment("Development"));
        Assert.IsType<SocketsHttpHandler>(notSeeded);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public async Task Native_role_revocation_wins_before_and_after_the_real_SDK_wait(bool revokeDuringWait, int expectedExchanges)
    {
        var actor = new UserDataRow { Id = Guid.NewGuid(), OrganizationId = NativeOrganization,
            Role = revokeDuringWait ? "Admin" : "User" };
        using var reader = new AuthyCustomerFeatures(configuration,
            CustomerFeatureUxBridge.Handler(configuration, new Environment("Development")),
            new AfterMetadataHandler(CustomerFeatureUxBridge.Handler(configuration, new Environment("Development")), () => actor.Role = "User"));
        var services = new ServiceCollection();
        var nativePolicies = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(RepositoryRoot(), "src/BE/WorkslipApi/appsettings.Development.json")).Build();
        services.AddSingleton<IConfiguration>(nativePolicies); services.AddLogging(); services.AddAuthorization();
        services.AddSingleton<IAuthorizationPolicyProvider, DynamicPolicyProvider>();
        services.AddSingleton<IAuthorizationHandler, DynamicRoleHandler>();
        using var provider = services.BuildServiceProvider();
        // This policy test needs no SQL query: actor and effective organization
        // match. The disposable API runner owns relational/HTTP evidence.
        var admission = new PowerBiFeatureAdmission(new NativeUser(actor.Id), new NativeActorRepository(actor), null!,
            provider.GetRequiredService<IAuthorizationService>(), reader);
        var result = await admission.ReadAsync(new DefaultHttpContext());
        Assert.Equal(ResultStatus.Forbidden, result.Status);
        Assert.Equal(expectedExchanges, (await State()).GetProperty("exchanges").GetInt32());
    }

    private sealed class NativeUser(Guid id) : ICurrentUserContext
    {
        public Guid? UserId => id;
        public Guid? OrganizationId => NativeOrganization;
        public string? Role => "Admin"; // Existing signed claims are intentionally stale.
    }
    private sealed class AfterMetadataHandler(HttpMessageHandler inner, Action after) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = await base.SendAsync(request, cancellationToken);
            if (request.RequestUri!.AbsolutePath.EndsWith("/features", StringComparison.Ordinal)) after();
            return response;
        }
    }

    [Theory]
    [InlineData("enabled", 1, 1)]
    [InlineData("paused", 0, 0)]
    [InlineData("paused-during-read", 1, 0)]
    public async Task Scheduled_export_requires_current_native_scope_and_the_original_customer_reader(string mode, int expectedReads, int expectedUploads)
    {
        if (mode == "paused") await SetState(new { enabled = false });
        using var reader = Reader(configuration);
        var services = new ServiceCollection();
        var options = new DbContextOptionsBuilder<SqlDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        services.AddScoped(_ => new SqlDbContext(options));
        services.AddScoped<PowerBiWorksheetExportScopeResolver>();
        services.AddSingleton<IWorkslipCustomerFeatures>(reader);
        var worksheetReads = 0; var storageResolutions = 0;
        services.AddSingleton<IWorksheetRepository>(new WorksheetExportRepository(async () => {
            worksheetReads++;
            if (mode == "paused-during-read") await SetState(new { enabled = false });
        }));
        var storage = new ExportStorage();
        services.AddSingleton<IPowerBiWorksheetExportStorage>(_ => { storageResolutions++; return storage; });
        using var provider = services.BuildServiceProvider();
        var entra = Guid.Parse("a5400000-0000-4000-8000-000000000020");
        using (var scope = provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SqlDbContext>();
            db.Users.Add(new UserDataRow { Id = Guid.NewGuid(), OrganizationId = NativeOrganization,
                Email = "synthetic-power-bi@example.invalid", EntraId = entra.ToString("D"), Role = "Admin" });
            await db.SaveChangesAsync();
        }
        var worker = new PowerBiWorksheetExportWorker(provider.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new PowerBiExportOptions { Enabled = true, ReaderEmail = "synthetic-power-bi@example.invalid",
                ReaderEntraObjectId = entra.ToString("D"), HistoryMonths = 1 }), NullLogger<PowerBiWorksheetExportWorker>.Instance);
        await worker.ExportAsync(CancellationToken.None);
        Assert.Equal(expectedReads, worksheetReads);
        Assert.Equal(expectedUploads, storage.Uploads);
        Assert.Equal(expectedUploads, storageResolutions);
        worker.Dispose();
    }

    private sealed class ExportStorage : IPowerBiWorksheetExportStorage
    {
        public int Uploads { get; private set; }
        public Task UploadAsync(byte[] content, DateTimeOffset exportedAtUtc, CancellationToken cancellationToken)
        {
            Assert.NotEmpty(content); Uploads++; return Task.CompletedTask;
        }
    }

    private static IConfiguration Config(Dictionary<string, string?> values) => new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    private static AuthyCustomerFeatures Reader(IConfiguration config) => new(config,
        CustomerFeatureUxBridge.Handler(config, new Environment("Development")),
        CustomerFeatureUxBridge.Handler(config, new Environment("Development")));
    private Uri StateUri => new(new Uri(settings["WORKSLIP_CUSTOMER_METADATA_UX"]!), "__state");
    private async Task<JsonElement> State() => (await http.GetFromJsonAsync<JsonElement>(StateUri));
    private async Task SetState(object input) { using var response = await http.PostAsJsonAsync(StateUri, input); response.EnsureSuccessStatusCode(); }

    public async Task DisposeAsync()
    {
        if (process is not null)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(); process.Dispose();
        }
        http.Dispose();
        var key = settings.GetValueOrDefault("CustomerFeatures:Organizations:0:PrivateKeyFile");
        if (key is not null && Path.GetFileName(Path.GetDirectoryName(key))!.StartsWith("workslip-customer-ux-", StringComparison.Ordinal))
            Directory.Delete(Path.GetDirectoryName(key)!, true);
        Directory.Delete(directory, true);
    }

    private static string RepositoryRoot()
    {
        foreach (var start in new[] { System.Environment.CurrentDirectory, AppContext.BaseDirectory })
            for (var current = new DirectoryInfo(start); current is not null; current = current.Parent)
                if (File.Exists(Path.Combine(current.FullName, "tools/boney/authy-runtime-fixture.mjs"))) return current.FullName;
        throw new InvalidOperationException("Build and run from the Workslip checkout.");
    }
    private sealed class NativeActorRepository(UserDataRow actor) : IUserRepository
    {
        public Task<UserDataRow?> GetAuthenticatedActorAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult<UserDataRow?>(actor);
        public Task<UserDataRow?> GetByIdAsync(Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<UserDataRow?> GetByEmailAsync(string email, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<UserDataRow?> GetByExternalIdentityAsync(string? entraId, IReadOnlyCollection<string> emailCandidates, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<UserDataRow>> GetByOrganizationIdAsync(Guid organizationId, int limit, int offset, string? search, string? sortBy, string? sortDirection, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<int> GetCountByOrganizationIdAsync(Guid organizationId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<Guid> CreateAsync(UserDataRow user, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task UpdateAsync(UserDataRow user, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task DeleteAsync(Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<AssignedJobResponse>> GetAssignedJobsAsync(Guid organizationId, Guid userId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<decimal?> GetTotalHoursAsync(Guid organizationId, Guid userId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyDictionary<Guid, UserPeriodHours>> GetPeriodHoursAsync(Guid organizationId, DateOnly biweeklyStart, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
    private sealed class WorksheetExportRepository(Func<Task> duringRead) : IWorksheetRepository
    {
        public Task<WorksheetResponse> UpsertAsync(UpsertWorksheetRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task DeleteAsync(Guid worksheetId, Guid jobId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<WorksheetResponse>> ListByJobAsync(Guid jobId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<WorksheetUserGroupResponse>> GetGroupedByJobAsync(Guid jobId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyDictionary<Guid, decimal?>> GetTotalHoursByJobAsync(IEnumerable<Guid> jobIds, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<decimal> GetHoursForUserDayAsync(Guid organizationId, Guid userId, DateOnly workDate, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<MyWorksheetEntryResponse>> GetWorksheetsForUserAsync(Guid userId, Guid organizationId, DateOnly monthStart, DateOnly monthEnd, CancellationToken cancellationToken) => throw new NotSupportedException();
        public async Task<IReadOnlyList<MyWorksheetEntryResponse>> GetAllWorksheetsAsync(Guid organizationId, DateOnly monthStart, DateOnly monthEnd, CancellationToken cancellationToken) { await duringRead(); return Array.Empty<MyWorksheetEntryResponse>(); }
    }
    private sealed class Environment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "Synthetic";
        public string ContentRootPath { get; set; } = System.Environment.CurrentDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
