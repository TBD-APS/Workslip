using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Ardalis.Result;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using QRCoder;
using SkiaSharp;
using Workslip.Api.Endpoints;
using Workslip.Application.Auth;
using Workslip.Application.Inventory;
using Workslip.Application.ModuleAccess;
using Xunit;

namespace Workslip.Tests.Inventory;

public sealed class InventoryServiceTests
{
    [Fact]
    public void Qr_payload_roundtrips_only_for_workslip_inventory_codes()
    {
        var code = Guid.NewGuid();
        var payload = InventoryService.BuildQrPayload(code);

        Assert.True(InventoryService.TryParseQrCode(payload, out var parsed));
        Assert.Equal(code, parsed);
        Assert.False(InventoryService.TryParseQrCode(code.ToString(), out _));
        Assert.False(InventoryService.TryParseQrCode("https://example.com/qr", out _));
    }

    [Fact]
    public async Task Scan_uses_authenticated_organization_and_never_accepts_foreign_material()
    {
        var organizationId = Guid.NewGuid();
        var foreignOrganizationId = Guid.NewGuid();
        var qr = Guid.NewGuid();
        var repository = new FakeRepository
        {
            MaterialOrganizationId = foreignOrganizationId,
            Material = new InventoryMaterialResponse(Guid.NewGuid(), "Kobberrør", "KR-15", "m", 12.5m, true, qr)
        };
        var service = new InventoryService(repository, new TestUser(Guid.NewGuid(), organizationId));

        var result = await service.ScanAsync(new ScanInventoryRequest(InventoryService.BuildQrPayload(qr)), default);

        Assert.Equal(ResultStatus.NotFound, result.Status);
        Assert.Equal(organizationId, repository.LastOrganizationId);
        Assert.Equal(qr, repository.LastQrCode);
    }

    [Fact]
    public async Task Scan_returns_all_active_location_balances_for_material()
    {
        var organizationId = Guid.NewGuid();
        var materialId = Guid.NewGuid();
        var qr = Guid.NewGuid();
        var repository = new FakeRepository
        {
            MaterialOrganizationId = organizationId,
            Material = new InventoryMaterialResponse(materialId, "Kobberrør", "KR-15", "m", 12.5m, true, qr),
            Balances =
            [
                new InventoryBalanceResponse(materialId, Guid.NewGuid(), "Bil 1", 8m),
                new InventoryBalanceResponse(materialId, Guid.NewGuid(), "Hovedlager", 22m)
            ]
        };
        var service = new InventoryService(repository, new TestUser(Guid.NewGuid(), organizationId));

        var result = await service.ScanAsync(new ScanInventoryRequest(InventoryService.BuildQrPayload(qr)), default);

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.Equal("KR-15", result.Value.Sku);
        Assert.Equal(2, result.Value.Balances.Count);
    }

    [Theory]
    [InlineData(SKEncodedImageFormat.Png, "image/png")]
    [InlineData(SKEncodedImageFormat.Jpeg, "image/jpeg")]
    public async Task Scan_image_decodes_supported_frames_and_returns_the_material(
        SKEncodedImageFormat format, string mediaType)
    {
        var organizationId = Guid.NewGuid();
        var material = new InventoryMaterialResponse(Guid.NewGuid(), "Kobberrør", "KR-15", "m", 12.5m, true, Guid.NewGuid());
        var repository = new FakeRepository { MaterialOrganizationId = organizationId, Material = material };
        var service = new InventoryService(repository, new TestUser(Guid.NewGuid(), organizationId));

        using var qrData = QRCodeGenerator.GenerateQrCode(InventoryService.BuildQrPayload(material.QrCode), QRCodeGenerator.ECCLevel.Q);
        using var qr = new PngByteQRCode(qrData);
        using var bitmap = SKBitmap.Decode(qr.GetGraphic(8));
        using var image = SKImage.FromBitmap(bitmap);
        using var frame = image.Encode(format, 95);
        using var response = await PostScanImageAsync(service, frame.ToArray(), mediaType);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var scan = await response.Content.ReadFromJsonAsync<InventoryScanResponse>();
        Assert.NotNull(scan);
        Assert.Equal(material.Id, scan.MaterialId);
        Assert.Equal(material.QrCode, repository.LastQrCode);
    }

    [Theory]
    [InlineData(2049, HttpStatusCode.BadRequest, "Kamerabilledets dimensioner er ikke tilladt.")]
    [InlineData(64, HttpStatusCode.NotFound, "qr_not_detected")]
    public async Task Scan_image_keeps_dimension_and_no_code_responses(
        int width, HttpStatusCode expectedStatus, string expectedMessage)
    {
        var repository = new FakeRepository();
        var service = new InventoryService(repository, new TestUser(Guid.NewGuid(), Guid.NewGuid()));
        using var bitmap = new SKBitmap(width, 64);
        bitmap.Erase(SKColors.White);
        using var image = SKImage.FromBitmap(bitmap);
        using var frame = image.Encode(SKEncodedImageFormat.Png, 100);
        using var response = await PostScanImageAsync(service, frame.ToArray(), "image/png");

        Assert.Equal(expectedStatus, response.StatusCode);
        Assert.Contains(expectedMessage, await response.Content.ReadAsStringAsync());
        Assert.Null(repository.LastQrCode);
    }

    [Fact]
    public async Task Scan_image_rejects_unreadable_frames()
    {
        var repository = new FakeRepository();
        var service = new InventoryService(repository, new TestUser(Guid.NewGuid(), Guid.NewGuid()));
        using var response = await PostScanImageAsync(service, "invalid image"u8.ToArray(), "image/jpeg");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Null(repository.LastQrCode);
    }

    [Fact]
    public async Task Insufficient_stock_is_a_conflict_with_actionable_message()
    {
        var organizationId = Guid.NewGuid();
        var repository = new FakeRepository { ApplyStatus = InventoryApplyStatus.InsufficientStock };
        var service = new InventoryService(repository, new TestUser(Guid.NewGuid(), organizationId));

        var result = await service.ApplyMovementAsync(new ApplyInventoryMovementRequest(
            Guid.NewGuid(), Guid.NewGuid(), "out", 4, Guid.NewGuid(), null), default);

        Assert.Equal(ResultStatus.Conflict, result.Status);
        Assert.Contains("ikke nok på lager", result.Errors.Single(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Retry_response_is_marked_as_replay_without_changing_command_identity()
    {
        var organizationId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var commandId = Guid.NewGuid();
        var movement = new InventoryMovementResponse(
            Guid.NewGuid(), Guid.NewGuid(), "Kobberrør", Guid.NewGuid(), "Bil 1", "out", -2m, 6m,
            commandId, userId, "Niels", null, DateTimeOffset.UtcNow);
        var repository = new FakeRepository
        {
            ApplyStatus = InventoryApplyStatus.Replay,
            AppliedMovement = movement
        };
        var service = new InventoryService(repository, new TestUser(userId, organizationId));

        var result = await service.ApplyMovementAsync(new ApplyInventoryMovementRequest(
            movement.MaterialId, movement.LocationId, "out", 2m, commandId, null), default);

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.True(result.Value.IsReplay);
        Assert.Equal(commandId, result.Value.CommandId);
    }

    [Fact]
    public async Task Movement_validation_rejects_zero_quantity_and_missing_command_id_before_repository()
    {
        var repository = new FakeRepository();
        var service = new InventoryService(repository, new TestUser(Guid.NewGuid(), Guid.NewGuid()));

        var result = await service.ApplyMovementAsync(new ApplyInventoryMovementRequest(
            Guid.NewGuid(), Guid.NewGuid(), "out", 0m, Guid.Empty, null), default);

        Assert.Equal(ResultStatus.Invalid, result.Status);
        Assert.Contains(result.ValidationErrors, error => error.Identifier == "Quantity");
        Assert.Contains(result.ValidationErrors, error => error.Identifier == "CommandId");
        Assert.Equal(0, repository.ApplyCalls);
    }

    private static async Task<HttpResponseMessage> PostScanImageAsync(IInventoryService service, byte[] image, string mediaType)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthorizationBuilder()
            .AddPolicy(AuthPolicies.RequireUser, policy => policy.RequireAssertion(_ => true));
        builder.Services.AddSingleton(service);
        builder.Services.AddSingleton<IWorkslipModuleAccess, AllModulesEnabled>();
        await using var app = builder.Build();
        app.MapInventoryEndpoints();
        await app.StartAsync();

        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(image);
        file.Headers.ContentType = new MediaTypeHeaderValue(mediaType);
        form.Add(file, "file", "frame");
        return await client.PostAsync("/api/inventory/scan-image", form);
    }

    private sealed class AllModulesEnabled : IWorkslipModuleAccess
    {
        public ValueTask<ModuleAccessDecision> EvaluateAsync(WorkslipModuleKey module, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(ModuleAccessDecision.Enabled(module));

        public ValueTask<IReadOnlyCollection<WorkslipModuleKey>> GetEnabledModulesAsync(CancellationToken cancellationToken = default)
            => ValueTask.FromResult<IReadOnlyCollection<WorkslipModuleKey>>([]);
    }

    private sealed class TestUser(Guid userId, Guid organizationId) : ICurrentUserContext
    {
        public Guid? UserId => userId;
        public Guid? OrganizationId => organizationId;
        public string? Role => "User";
    }

    private sealed class FakeRepository : IInventoryRepository
    {
        public Guid? LastOrganizationId { get; private set; }
        public Guid? LastQrCode { get; private set; }
        public Guid? MaterialOrganizationId { get; init; }
        public InventoryMaterialResponse? Material { get; init; }
        public IReadOnlyList<InventoryBalanceResponse> Balances { get; init; } = [];
        public InventoryApplyStatus ApplyStatus { get; init; } = InventoryApplyStatus.Applied;
        public InventoryMovementResponse? AppliedMovement { get; init; }
        public int ApplyCalls { get; private set; }

        public Task<IReadOnlyList<InventoryMaterialResponse>> ListMaterialsAsync(Guid organizationId, CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<InventoryMaterialResponse>>(Material is null ? [] : [Material]);

        public Task<InventoryMaterialResponse> CreateMaterialAsync(Guid organizationId, CreateInventoryMaterialRequest request, CancellationToken cancellationToken)
            => Task.FromResult(new InventoryMaterialResponse(Guid.NewGuid(), request.Name, request.Sku, request.Unit, request.UnitCost, true, Guid.NewGuid()));

        public Task<IReadOnlyList<InventoryLocationResponse>> ListLocationsAsync(Guid organizationId, CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<InventoryLocationResponse>>([]);

        public Task<InventoryLocationResponse> CreateLocationAsync(Guid organizationId, CreateInventoryLocationRequest request, CancellationToken cancellationToken)
            => Task.FromResult(new InventoryLocationResponse(Guid.NewGuid(), request.Name, true));

        public Task<InventoryMaterialResponse?> GetMaterialByIdAsync(Guid organizationId, Guid materialId, CancellationToken cancellationToken)
            => Task.FromResult(Material is not null && MaterialOrganizationId == organizationId && Material.Id == materialId ? Material : null);

        public Task<InventoryMaterialResponse?> GetMaterialByQrCodeAsync(Guid organizationId, Guid qrCode, CancellationToken cancellationToken)
        {
            LastOrganizationId = organizationId;
            LastQrCode = qrCode;
            return Task.FromResult(Material is not null && MaterialOrganizationId == organizationId && Material.QrCode == qrCode ? Material : null);
        }

        public Task<IReadOnlyList<InventoryBalanceResponse>> GetBalancesAsync(Guid organizationId, Guid materialId, CancellationToken cancellationToken)
            => Task.FromResult(Balances);

        public Task<InventoryApplyResult> ApplyMovementAsync(Guid organizationId, Guid actorUserId, ApplyInventoryMovementRequest request, CancellationToken cancellationToken)
        {
            ApplyCalls++;
            var movement = AppliedMovement ?? new InventoryMovementResponse(
                Guid.NewGuid(), request.MaterialId, "Vare", request.LocationId, "Lager", request.Direction,
                request.Direction == "out" ? -request.Quantity : request.Quantity,
                0m, request.CommandId, actorUserId, "Tester", request.Reason, DateTimeOffset.UtcNow);
            return Task.FromResult(new InventoryApplyResult(ApplyStatus, movement));
        }

        public Task<IReadOnlyList<InventoryMovementResponse>> ListMovementsAsync(Guid organizationId, int limit, CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<InventoryMovementResponse>>([]);
    }
}
