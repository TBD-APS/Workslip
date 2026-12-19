@description('Azure region for the Workslip live-app serverless runway.')
param location string = resourceGroup().location

@description('Container App name, by ADR 0006 of TBD-APS/platformy.')
param appName string = 'ca-workslip-prod'

@description('Resource group of the shared Container Apps environment and registry (rg-mrsoftware-prod).')
param sharedResourceGroupName string = 'rg-mrsoftware-prod'

param containerAppsEnvironmentName string = 'cae-mrsoftware-prod'
param containerRegistryName string = 'crmrsoftwareprod'
param runtimeIdentityName string = 'id-workslip-prod'

@description('Immutable frontend image by digest, e.g. <registry>/workslip/frontend@sha256:<digest>.')
param frontendImage string

@description('Immutable api image by digest, e.g. <registry>/workslip/api@sha256:<digest>.')
param apiImage string

@description('Existing production App Configuration endpoint.')
param appConfigEndpoint string

@description('Existing production Application Insights connection string.')
param applicationInsightsConnectionString string

@description('Existing production SQL server that carries the live database.')
param sqlServerName string
param sqlServerFqdn string
param sqlDatabaseName string

@description('Existing production document-file storage account.')
param storageAccountName string

param apiEnvironment string = 'Production'

@description('Custom domain bindings that already exist on the Container App ingress, as returned by `az containerapp hostname list` (name, certificateId, bindingType). The deploy workflow resolves them from the live app before every release; an ARM deployment that omits customDomains removes the production hostname binding, which is exactly the outage that motivates this parameter. Empty until aca-live-cutover.yml bind has run.')
param customDomains array = []

@description('Versionless Key Vault secret URL of the EC P-256 private key Workslip uses to read Authy customer features (docs: Docs/operations/authy-customer-features.md). Empty mounts nothing. The runtime identity resolves it; the API reads it as the file /run/secrets/workslip-customer-reader.pem. A URL only, never key material.')
param customerFeaturesKeySecretUrl string = ''

var tags = {
  product: 'workslip'
  environment: 'production'
  managedBy: 'bicep'
}

// The environment and the registry are shared by every product and owned by TBD-APS/platformy
// (infra/shared-foundation and infra/shared-container-registry). Workslip only references them.
resource environment 'Microsoft.App/managedEnvironments@2024-03-01' existing = {
  name: containerAppsEnvironmentName
  scope: resourceGroup(sharedResourceGroupName)
}

resource registry 'Microsoft.ContainerRegistry/registries@2023-07-01' existing = {
  name: containerRegistryName
  scope: resourceGroup(sharedResourceGroupName)
}

resource runtimeIdentity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' existing = {
  name: runtimeIdentityName
}

resource sqlServer 'Microsoft.Sql/servers@2023-08-01-preview' existing = {
  name: sqlServerName
}

// Consumption Container Apps do not have a stable outbound IP unless a VNet/NAT
// boundary is added. Network reachability therefore uses Azure SQL's Azure-services
// firewall rule while authentication remains fail-closed to the dedicated managed
// identity contained database user. The boundary tradeoff is tracked in WOR-806.
resource allowAzureRuntime 'Microsoft.Sql/servers/firewallRules@2023-08-01-preview' = {
  parent: sqlServer
  name: 'AllowAllAzureServicesAndResourcesWithinAzureIps'
  properties: {
    startIpAddress: '0.0.0.0'
    endIpAddress: '0.0.0.0'
  }
}

// Container Apps resolves the key with the runtime identity and mounts it read-only
// into the API container. The key never appears in the template, an env var or logs.
var customerFeaturesKey = !empty(customerFeaturesKeySecretUrl)

var sqlConnectionString = 'Server=tcp:${sqlServerFqdn},1433;Initial Catalog=${sqlDatabaseName};Authentication=Active Directory Managed Identity;User Id=${runtimeIdentity.properties.clientId};Encrypt=True;TrustServerCertificate=False;Connection Timeout=30;'

resource liveApp 'Microsoft.App/containerApps@2024-03-01' = {
  name: appName
  location: location
  tags: tags
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: {
      '${runtimeIdentity.id}': {}
    }
  }
  properties: {
    managedEnvironmentId: environment.id
    configuration: {
      activeRevisionsMode: 'Single'
      ingress: {
        external: true
        targetPort: 8080
        transport: 'Auto'
        allowInsecure: false
        // Preserve the app.mrsoftware.dk binding across releases. Container Apps
        // treats a missing customDomains array as "no custom domains" on PUT.
        customDomains: customDomains
      }
      registries: [
        {
          server: registry.properties.loginServer
          identity: runtimeIdentity.id
        }
      ]
      secrets: customerFeaturesKey ? [
        {
          name: 'customer-features-key'
          keyVaultUrl: customerFeaturesKeySecretUrl
          identity: runtimeIdentity.id
        }
      ] : []
    }
    template: {
      containers: [
        {
          name: 'frontend'
          image: frontendImage
          // Consumption only requires the app total to be a listed combination: frontend and api
          // together ask for 0.5 vCPU / 1 GiB (WOR-827). The static frontend peaks near 10 MiB.
          resources: {
            cpu: json('0.25')
            memory: '0.25Gi'
          }
          probes: [
            {
              type: 'Liveness'
              httpGet: {
                path: '/login'
                port: 8080
                scheme: 'HTTP'
              }
              initialDelaySeconds: 10
              periodSeconds: 30
            }
          ]
        }
        {
          name: 'api'
          image: apiImage
          env: [
            {
              name: 'ASPNETCORE_ENVIRONMENT'
              value: apiEnvironment
            }
            {
              name: 'ASPNETCORE_HTTP_PORTS'
              value: '5262'
            }
            {
              name: 'Azure__AppConfiguration__Endpoint'
              value: appConfigEndpoint
            }
            {
              name: 'Azure__ApplicationInsights__ConnectionString'
              value: applicationInsightsConnectionString
            }
            {
              name: 'APPLICATIONINSIGHTS_ROLE_NAME'
              value: appName
            }
            {
              name: 'OTEL_SERVICE_NAME'
              value: appName
            }
            {
              name: 'Workslip__DataProtection__KeysPath'
              value: '/tmp/workslip-data-protection-keys'
            }
            {
              name: 'Azure__ManagedIdentity__ClientId'
              value: runtimeIdentity.properties.clientId
            }
            {
              name: 'AZURE_CLIENT_ID'
              value: runtimeIdentity.properties.clientId
            }
            {
              name: 'Azure__Sql__ConnectionString'
              value: sqlConnectionString
            }
            {
              name: 'Azure__DocumentFileStorage__StorageAccountName'
              value: storageAccountName
            }
          ]
          volumeMounts: customerFeaturesKey ? [
            {
              volumeName: 'customer-features'
              mountPath: '/run/secrets'
            }
          ] : []
          // The api has run at about 250 MiB and peaked near 280 MiB (WOR-827).
          resources: {
            cpu: json('0.25')
            memory: '0.75Gi'
          }
          probes: [
            {
              type: 'Startup'
              httpGet: {
                path: '/health'
                port: 5262
                scheme: 'HTTP'
              }
              initialDelaySeconds: 0
              periodSeconds: 5
              timeoutSeconds: 5
              failureThreshold: 30
            }
            {
              type: 'Liveness'
              httpGet: {
                path: '/health'
                port: 5262
                scheme: 'HTTP'
              }
              initialDelaySeconds: 10
              periodSeconds: 30
              timeoutSeconds: 5
              failureThreshold: 3
            }
          ]
        }
      ]
      volumes: customerFeaturesKey ? [
        {
          name: 'customer-features'
          storageType: 'Secret'
          secrets: [
            {
              secretRef: 'customer-features-key'
              path: 'workslip-customer-reader.pem'
            }
          ]
        }
      ] : []
      scale: {
        // The owner's standing rule for every MR Software container app: scale to zero
        // when idle and to at most one replica. The first request after an idle period
        // waits for the API to start; that cost is accepted for the lower bill.
        minReplicas: 0
        maxReplicas: 1
        rules: [
          {
            name: 'http'
            http: {
              metadata: {
                concurrentRequests: '50'
              }
            }
          }
        ]
      }
    }
  }
}

output containerAppName string = liveApp.name
output containerAppFqdn string = liveApp.properties.configuration.ingress.fqdn
output liveUrl string = 'https://${liveApp.properties.configuration.ingress.fqdn}'