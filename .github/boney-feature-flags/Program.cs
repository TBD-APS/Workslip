using Boney.FeatureFlags;

var root = Path.Combine(Path.GetTempPath(), "boney-release-smoke-" + Guid.NewGuid().ToString("N"));
var catalogue = new ProductFeatureCatalogue("release-smoke",
[
    new("parent", "Parent", "Synthetic parent.", "Release smoke", []),
    new("child", "Child", "Synthetic dependent.", "Release smoke", ["parent"]),
    new ProductFeatureDefinition("hold", "Hold", "Synthetic opt-out.", "Release smoke", []) { DefaultEnabled = false },
]);
var scope = new ProductFeatureScope("release-smoke", "tenant-a");
var other = new ProductFeatureScope("release-smoke", "tenant-b");
var admin = new ProductFeatureAdministrator("synthetic-admin", true);
try
{
    var manager = new ProductFeatureManager(catalogue, new FileProductFeatureConfigurationStore(root));
    var initial = await manager.AdministrationAsync(scope, admin);
    Check(initial.Availability.Version == 0 && initial.History.Count == 0, "defaults create no saved choices");
    Check(Enabled(initial.Availability, "parent") && Enabled(initial.Availability, "child") && !Enabled(initial.Availability, "hold"),
        "registered defaults and explicit opt-out");
    await manager.ChangeAsync(scope, admin, "parent", false, 0, "Synthetic override");
    var after = await new ProductFeatureManager(catalogue, new FileProductFeatureConfigurationStore(root)).AvailabilityAsync(scope);
    Check(!Enabled(after, "parent") && !Enabled(after, "child"), "stored off and dependency survive reopening");
    Check(Enabled(await manager.AvailabilityAsync(other), "parent"), "other tenant retains its own default");
    try
    {
        await manager.RequireEnabledAsync(scope, "unregistered");
        throw new InvalidOperationException("Unknown feature was permitted.");
    }
    catch (ProductFeatureConfigurationException error) when (error.Code == "feature_disabled") { }

    var operations = new InMemoryFeatureFlagEvaluator([]);
    var operational = await operations.EvaluateAsync(new("unconfigured", "release-smoke"));
    Check(operational.State == FeatureFlagState.Off, "unconfigured operational flag remains off");
    Console.WriteLine("Boney.FeatureFlags 0.3.0 package smoke passed.");
}
finally
{
    if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
}

static bool Enabled(ProductFeatureAvailability state, string key) => state.Features.Single(feature => feature.Key == key).Enabled;
static void Check(bool success, string invariant)
{
    if (!success) throw new InvalidOperationException(invariant);
}
