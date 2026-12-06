namespace Workslip.Api.Helpers;

internal static class CustomerFeatureUxBridge
{
    internal static HttpMessageHandler Handler(IConfiguration configuration, IHostEnvironment environment)
    {
        var endpoint = configuration["WORKSLIP_CUSTOMER_METADATA_UX"];
        if (!environment.IsDevelopment() || configuration["Workslip:SeedDevelopmentData"] != "true" || endpoint is null)
            return new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false };
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || !uri.IsLoopback || uri.Scheme != "http" ||
            uri.AbsolutePath != "/" || uri.Query != "" || uri.Fragment != "" || uri.UserInfo != "" ||
            configuration["CustomerFeatures:ClientId"] != "a5400000-0000-4000-8000-000000000001" ||
            configuration.GetSection("CustomerFeatures:Organizations").GetChildren().Count() != 1 ||
            !Guid.TryParse(configuration["CustomerFeatures:Organizations:0:Organization"], out var nativeOrganization) || nativeOrganization == Guid.Empty ||
            configuration["CustomerFeatures:Organizations:0:AuthyOrganization"] != "a5400000-0000-4000-8000-000000000004" ||
            configuration["CustomerFeatures:Organizations:0:MachineClientId"] != "mc_workslip_synthetic_metadata" ||
            configuration["CustomerFeatures:Organizations:0:Audience"] != "a5400000-0000-4000-8000-000000000002" ||
            configuration["CustomerFeatures:Organizations:0:ConnectionId"] != "a5400000-0000-4000-8000-000000000003")
            throw new InvalidOperationException("Customer UX metadata requires the explicit synthetic-only profile and loopback transport.");
        return new Bridge(uri);
    }

    private sealed class Bridge(Uri endpoint) : HttpMessageHandler
    {
        private readonly HttpClient http = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false });
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            if (uri.GetLeftPart(UriPartial.Authority) != "https://authy.mrsoftware.dk" || uri.Query != "" ||
                !(request.Method == HttpMethod.Post && uri.AbsolutePath == "/token" || request.Method == HttpMethod.Get &&
                  uri.AbsolutePath == "/api/v1/apps/a5400000-0000-4000-8000-000000000001/organizations/a5400000-0000-4000-8000-000000000004/features"))
                throw new InvalidOperationException("Unexpected synthetic customer SDK request.");
            using var forwarded = new HttpRequestMessage(request.Method, new Uri(endpoint, uri.AbsolutePath));
            forwarded.Headers.Authorization = request.Headers.Authorization;
            if (request.Content is not null)
            {
                forwarded.Content = new ByteArrayContent(await request.Content.ReadAsByteArrayAsync(cancellationToken));
                forwarded.Content.Headers.ContentType = request.Content.Headers.ContentType;
            }
            return await http.SendAsync(forwarded, cancellationToken);
        }
        protected override void Dispose(bool disposing) { if (disposing) http.Dispose(); base.Dispose(disposing); }
    }
}
