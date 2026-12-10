extension microsoftGraphV1

param companyName string = ''
param environment string = ''
param globalAdminId string = ''
@description('Directory object type for globalAdminId. CI/OIDC resolves to ServicePrincipal; interactive bootstrap normally resolves to User.')
@allowed([
  'User'
  'ServicePrincipal'
])
param globalAdminPrincipalType string = 'User'
@description('Default verified Entra domain of the tenant this environment is deployed into, for example contoso.onmicrosoft.com. Tenant-bound: it must be supplied per tenant and cannot be derived from the resource group. deploy-infrastructure.ps1 resolves it from Microsoft Graph when not passed explicitly.')
@minLength(3)
param entraDefaultDomain string
@description('Microsoft Entra object ID for the Power BI report reader. Leave empty until the processor/privacy gate is approved.')
param powerBiReaderPrincipalId string = ''
@description('Workslip login email whose organization owns the exported worksheet data.')
param powerBiReaderEmail string = ''
@description('Explicit production activation switch for the worksheet export.')
param powerBiExportEnabled bool = false
@description('Monthly cost budget in the billing currency of the subscription. Notifications reuse the API alert action group.')
@minValue(1)
param budgetMonthlyAmount int = 800
@description('Set false only if the deploying identity cannot write Microsoft.Consumption budgets. Cost alerting is then absent, so record why.')
param budgetEnabled bool = true
param location string = resourceGroup().location
param storageAccountName string       = take('st${companyName}${toLower(environment)}', 24)
param appInsightsName string          = 'ai-${companyName}-${toLower(environment)}'
param logAnalyticsName string          = 'logAnal-${companyName}-${toLower(environment)}'
param appConfigurationName string     = take('appcs-${companyName}-${toLower(environment)}', 50)
@allowed([
  'Default'
  'Recover'
])
param appConfigurationCreateMode string = 'Default'
@description('Optional existing App Configuration Data Owner role-assignment resource name. Use this only to adopt an equivalent assignment provisioned before this baseline, avoiding a duplicate RBAC assignment during reconcile.')
param appConfigurationDataOwnerRoleAssignmentName string = ''
param identityName string             = 'id-${companyName}-${toLower(environment)}'
param githubDeploymentIdentityName string = take('id-${companyName}-${toLower(environment)}-github', 128)
param keyVaultName string             = take('kv-${companyName}-${toLower(environment)}', 24)
@description('Optional existing Key Vault Administrator role-assignment resource name. Use this only to adopt an equivalent assignment provisioned before this baseline, avoiding a duplicate RBAC assignment during reconcile.')
param keyVaultAdministratorRoleAssignmentName string = ''

var platformOwnsKeyVault = toLower(keyVaultName) == 'kv-mrsoftwarev2-live'
var keyVaultSecretBaseUri = 'https://${keyVaultName}${az.environment().suffixes.keyvaultDns}/secrets'
param communicationServiceName string = take('acs-${companyName}-${toLower(environment)}', 64)
param emailServiceName string         = take('email-${companyName}-${toLower(environment)}', 64)
@description('Verified customer-managed ACS email domain used by production deployments.')
param customEmailDomainName string = 'mrsoftware.dk'
@description('Sender username used on the verified customer-managed email domain.')
param customEmailSenderUsername string = 'noreply'
@description('Link and use the customer-managed ACS email domain only after every required DNS verification state is complete.')
param customEmailDomainEnabled bool = false
param githubOwner string            = 'rasm105k'
param githubOwnerId string          = '31623093'
param githubRepository string       = 'Workslip-v2.0'
param githubRepositoryId string     = '1245555609'
param githubEnvironment string        = environment
param sqlAdminGroupName string        = 'sql${companyName}${toLower(environment)}group'

// ── Entra handoff ─────────────────────────────────────────────────────────────
// Resolved by deploy-entra.ps1 and passed through by deploy-infrastructure.ps1.
// Parameters rather than a compile-time file load, so this template describes a
// Workslip environment rather than one specific instance of it.
@description('Application (client) ID of the OAuth server registration.')
param oauthClientId string
@description('Directory object ID of the OAuth server registration.')
param oauthAppObjectId string
@description('Application (client) ID of the browser client registration.')
param clientAppId string
@description('Directory object ID of the browser client registration.')
param clientAppObjectId string

@description('Mailboxes that receive operational alerts. Supplied from monitoring.config.json by the deployment script.')
@minLength(1)
param alertEmailAddressList array

// ── SQL admin password ────────────────────────────────────────────────────────
// SECURITY: was previously hardcoded as 'Num64bqe!' in this file. Moved to
// a @secure() parameter so it does not get baked into compiled main.json or
// show up in deployment history. The legacy password is still in git history
// from prior commits — rotate it manually in the Azure portal before reusing
// this template on a real environment.
@secure()
param sqlAdminPassword string

// ── Role definition IDs ───────────────────────────────────────────────────────
// Centralised here so they're easy to audit and update.
var roles = {
  storageBlobContributor:  'ba92f5b4-2d11-453d-a403-e96b0029c9fe'
  storageBlobReader: '2a2b9908-6ea1-4ae2-8e65-a410df84e7d1'
  appConfigurationDataReader: '516239f1-63e1-4d78-a4de-a74fb236a071'
  logAnalyticsDataReader: '3b03c2da-16b3-4a49-8834-0f8130efdd3b'
  keyVaultAdministrator: '00482a5a-887f-4fb3-b363-3b7fe8e74483'
  keyVaultSecretsUserRole: '4633458b-17de-408a-b874-0445c86b69e6'
  appConfigurationDataOwnerRole: '5ae67dd6-50cb-40e7-96ff-dc2bfa4b606b'
  
  UserReadWriteAll: '741f803b-c850-494e-b5df-cde7c675a1ca'
  UserInviteAll: '09850681-111b-4a89-9bed-3f2cae46d706'
  ApplicationReadAll: '9a5d68dd-52b0-4cc2-bd40-abcf44ac3a30'
  AppRoleAssignmentReadWriteAll: '06b708a9-e830-4db3-a914-8e69da51d44f'
}

var tags = {
  environment: environment
  project: companyName
}

var sqlAdminGroupMailNickname = take(replace(sqlAdminGroupName, '-', ''), 64)
var isProduction = toLower(environment) == 'live'
var useCustomEmailDomain = isProduction && customEmailDomainEnabled
var acsSenderAddress = useCustomEmailDomain
  ? '${customEmailSenderUsername}@${customEmailDomainName}'
  : 'DoNotReply@${azureManagedEmailDomain.properties.mailFromSenderDomain}'
var powerBiContainerName = empty(powerBiReaderPrincipalId)
  ? 'powerbi-disabled'
  : 'powerbi-${take(replace(toLower(powerBiReaderPrincipalId), '-', ''), 12)}'

// ──────────────────────────────────────────────────────────────────────────────
// Runtime identity
// Used only by the API and Azure-side deployment scripts.
// ──────────────────────────────────────────────────────────────────────────────

resource identity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: identityName
  location: location
  tags: tags
}

// GitHub deployment identity
// GitHub may exchange an OIDC token only for the configured repository
// environment. This identity has no runtime, data-plane or Graph permissions.
resource githubDeploymentIdentity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: githubDeploymentIdentityName
  location: location
  tags: tags
}

resource githubFederatedCredential 'Microsoft.ManagedIdentity/userAssignedIdentities/federatedIdentityCredentials@2024-11-30' = {
  parent: githubDeploymentIdentity
  name: 'github-${toLower(environment)}'
  properties: {
    audiences: [
      'api://AzureADTokenExchange'
    ]
    issuer: 'https://token.actions.githubusercontent.com'
    subject: 'repo:${githubOwner}@${githubOwnerId}/${githubRepository}@${githubRepositoryId}:environment:${githubEnvironment}'
  }
}

resource microsoftGraphServicePrincipal 'Microsoft.Graph/servicePrincipals@v1.0' existing = {
  appId: '00000003-0000-0000-c000-000000000000'
}

resource graphUserReadWriteAllForApiIdentity 'Microsoft.Graph/appRoleAssignedTo@v1.0' = {
  appRoleId: roles.UserReadWriteAll
  principalId: identity.properties.principalId
  resourceId: microsoftGraphServicePrincipal.id
}

resource graphUserInviteAllForApiIdentity 'Microsoft.Graph/appRoleAssignedTo@v1.0' = {
  appRoleId: roles.UserInviteAll
  principalId: identity.properties.principalId
  resourceId: microsoftGraphServicePrincipal.id
}

resource graphApplicationReadAllForApiIdentity 'Microsoft.Graph/appRoleAssignedTo@v1.0' = {
  appRoleId: roles.ApplicationReadAll
  principalId: identity.properties.principalId
  resourceId: microsoftGraphServicePrincipal.id
}

resource graphAppRoleAssignmentReadWriteAllForApiIdentity 'Microsoft.Graph/appRoleAssignedTo@v1.0' = {
  appRoleId: roles.AppRoleAssignmentReadWriteAll
  principalId: identity.properties.principalId
  resourceId: microsoftGraphServicePrincipal.id
}

// ──────────────────────────────────────────────────────────────────────────────
// Monitoring
// ──────────────────────────────────────────────────────────────────────────────

resource logAnalyticsWorkspace 'Microsoft.OperationalInsights/workspaces@2023-09-01' = {
  name: logAnalyticsName
  location: location
  tags: tags
  properties: {
    sku: {
      name: 'PerGB2018'
    }
    // This workspace is the telemetry boundary (ADR 0020): the platform reads
    // Workslip's telemetry here rather than receiving a delivery. A reached
    // daily cap stops ingestion until the next day and the gap cannot be
    // backfilled, so the cap has to leave room for the full signal — but not
    // more room than the cost budget has.
    //
    // 2 GB/day is derived rather than picked. It doubles the previous 1 GB cap,
    // which was tight enough that it may have been discarding signal unnoticed,
    // while landing near half of the roughly 266 of headroom the budget in
    // budgets.bicep leaves above its ~534 baseline: about 60 GB/month billable
    // against about 30 before. The rest of that headroom is not free either —
    // the always-warm replica in aca/app.bicep draws on the same budget.
    //
    // The per-GB rate was not verified for this region, so treat the currency
    // side as an estimate and the GB side as the real control. Measure actual
    // daily ingestion before moving this again; a cap is a ceiling, not a
    // forecast, and raising it blind is how the budget starts alarming on
    // normal operation.
    workspaceCapping: {
      dailyQuotaGb: 2
    }
    // Stated rather than inherited. This is the hard limit on how far back any
    // consumer can query, so it belongs in the template where it can be seen.
    retentionInDays: 30
    publicNetworkAccessForIngestion: 'Enabled'
    publicNetworkAccessForQuery: 'Enabled'
  }
}

resource logAnalyticsDataReaderForApiIdentity 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(logAnalyticsWorkspace.id, identity.id, roles.logAnalyticsDataReader)
  scope: logAnalyticsWorkspace
  properties: {
    principalId: identity.properties.principalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.logAnalyticsDataReader)
  }
}

resource appInsights 'Microsoft.Insights/components@2020-02-02' = {
  name: appInsightsName
  location: location
  kind: 'web'
  tags: tags
  properties: {
    Application_Type: 'web'
    WorkspaceResourceId: logAnalyticsWorkspace.id
  }
}

module apiMonitoring './monitoring.bicep' = {
  name: 'api-monitoring-alerts'
  params: {
    companyName: companyName
    environment: environment
    alertEmailAddressList: alertEmailAddressList
    tags: tags
  }
}

// ──────────────────────────────────────────────────────────────────────────────
// Azure App Configuration
// Workloads read non-secret configuration here with managed identity. Secret values
// should be Key Vault references, resolved through the same identity.
// ──────────────────────────────────────────────────────────────────────────────

resource appConfiguration 'Microsoft.AppConfiguration/configurationStores@2023-03-01' = {
  name: appConfigurationName
  location: location
  sku: {
    name: 'free'
  }
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: { '${identity.id}': {} }
  }
  tags: tags
  properties: {
    createMode: appConfigurationCreateMode
    publicNetworkAccess: 'Enabled'
    disableLocalAuth: false
  }
}

module staticConfig './staticConfig.bicep' = {
  name: 'static-config-values'
  params: {
    appConfigurationName: appConfiguration.name
    entraDefaultDomain: entraDefaultDomain
  }
}

module platformObservability './observability.bicep' = {
  name: 'platform-observability'
  params: {
    companyName: companyName
    environment: environment
    logAnalyticsWorkspaceId: logAnalyticsWorkspace.id
    actionGroupId: apiMonitoring.outputs.ACTION_GROUP_ID
    sqlServerName: sqlServer.name
    sqlDatabaseName: sqlDatabase.name
    storageAccountName: storageAccount.name
    communicationServiceName: communicationService.name
    tags: tags
  }
}

module costBudget './budgets.bicep' = if (budgetEnabled) {
  name: 'cost-budget'
  params: {
    companyName: companyName
    environment: environment
    actionGroupId: apiMonitoring.outputs.ACTION_GROUP_ID
    monthlyAmount: budgetMonthlyAmount
  }
}

module dynamicAppConfigValues './dynamicConfig.bicep' = {
  name: 'app-config-values'
  params: {
    appConfigurationName: appConfiguration.name

    jwtSigninKey: '${keyVaultSecretBaseUri}/Jwt--SigningKey'
    managedIdentityClientId: identity.properties.clientId
    appConfigurationEndpoint: 'https://${appConfiguration.name}.azconfig.io'

    azureAdOAuthClientId: EntraAppRegistrations.outputs.OAuthClientId
    clientAppId: EntraAppRegistrations.outputs.ClientAppId
    oauthServerAppId: EntraAppRegistrations.outputs.OAuthAppId

    acsConnectionString: '${keyVaultSecretBaseUri}/Azure--Acs--ConnectionString'
    acsSenderAddress: acsSenderAddress

    storageAccountName: storageAccount.name
    powerBiReaderEmail: powerBiReaderEmail
    powerBiReaderPrincipalId: powerBiReaderPrincipalId
    powerBiContainerName: powerBiContainerName
    powerBiExportEnabled: powerBiExportEnabled
    applicationInsightsConnectionString: appInsights.properties.ConnectionString

    sqlConnectionString: '${keyVaultSecretBaseUri}/Azure--Sql--ConnectionString'
  }
  dependsOn: [keyVaultConfigs]
}

//Added so other apps can read directly from app config (azure functions, web api osv..)
resource appConfigurationRoleIdentity 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid('${appConfiguration.id}${identity.id}${roles.appConfigurationDataReader}')
  scope: appConfiguration
  properties: {
    principalId: identity.properties.principalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.appConfigurationDataReader)
  }
}

//App configuration can read key vault refs from the keyvault directly
resource keyVaultSecretsUserForApp 'Microsoft.Authorization/roleAssignments@2022-04-01' = if (!platformOwnsKeyVault) {
  name: guid(keyVault.id, identity.id, roles.keyVaultSecretsUserRole)
  scope: keyVault
  properties: {
    principalId: identity.properties.principalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: subscriptionResourceId(
      'Microsoft.Authorization/roleDefinitions',
      roles.keyVaultSecretsUserRole
    )
  }
  dependsOn: [managedKeyVault]
}

//I as admin have full control over app config
resource appConfigurationDataOwnerForAdmin 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: empty(appConfigurationDataOwnerRoleAssignmentName)
    ? guid(appConfiguration.id, globalAdminId, roles.appConfigurationDataOwnerRole)
    : appConfigurationDataOwnerRoleAssignmentName
  scope: appConfiguration
  properties: {
    principalId: globalAdminId
    principalType: globalAdminPrincipalType
    roleDefinitionId: subscriptionResourceId(
      'Microsoft.Authorization/roleDefinitions',
      roles.appConfigurationDataOwnerRole
    )
  }
}

// ──────────────────────────────────────────────────────────────────────────────
// Key Vault
// RBAC-mode only (no access policies). Identity gets Secrets User.
// ──────────────────────────────────────────────────────────────────────────────

resource keyVault 'Microsoft.KeyVault/vaults@2023-02-01' existing = {
  name: keyVaultName
}

// The deployed live vault is an existing Platform dependency. Keep legacy
// isolated bootstrap behavior for other vault names only.
resource managedKeyVault 'Microsoft.KeyVault/vaults@2023-02-01' = if (!platformOwnsKeyVault) {
  name: keyVaultName
  location: location
  tags: tags
  properties: {
    sku: { name: 'standard', family: 'A' }
    tenantId: subscription().tenantId
    enableRbacAuthorization: true
    enableSoftDelete: true
    softDeleteRetentionInDays: 7
    enablePurgeProtection: true
  }
}

module keyVaultConfigs './keyvaultConfig.bicep' = if (!platformOwnsKeyVault) {
  name: 'key-vault-secrets'
  params: {
    keyVaultName: keyVault.name
    communicationServiceName: communicationService.name
  }
  dependsOn: [managedKeyVault]
}

//I as admin have full control over keyvault
resource keyVaultSecretsOfficerForAdmin 'Microsoft.Authorization/roleAssignments@2022-04-01' = if (!platformOwnsKeyVault) {
  name: empty(keyVaultAdministratorRoleAssignmentName)
    ? guid(keyVault.id, globalAdminId, roles.keyVaultAdministrator)
    : keyVaultAdministratorRoleAssignmentName
  scope: keyVault
  properties: {
    principalId: globalAdminId
    principalType: globalAdminPrincipalType
    roleDefinitionId: subscriptionResourceId(
      'Microsoft.Authorization/roleDefinitions',
      roles.keyVaultAdministrator
    )
  }
  dependsOn: [managedKeyVault]
}

// ──────────────────────────────────────────────────────────────────────────────
// Entra App Registrations
// OAuth setup and passkey validation.
// ──────────────────────────────────────────────────────────────────────────────

module EntraAppRegistrations './entraRegistrations.bicep' = {
  name: 'entraApps'
  params: {
    environment: environment
    oauthClientId: oauthClientId
    oauthAppObjectId: oauthAppObjectId
    clientAppId: clientAppId
    clientAppObjectId: clientAppObjectId
  }
}

// ──────────────────────────────────────────────────────────────────────────────
// SQL Server + database
// Data and stuff
// ──────────────────────────────────────────────────────────────────────────────

resource sqlAdminGroup 'Microsoft.Graph/groups@v1.0' = {
  uniqueName: sqlAdminGroupName
  displayName: sqlAdminGroupName
  description: 'Azure SQL administrators for ${environment}, and deployment automation.'
  mailEnabled: false
  mailNickname: sqlAdminGroupMailNickname
  securityEnabled: true
  owners: {
    relationships: [
      globalAdminId
    ]
  }
}

resource sqlServer 'Microsoft.Sql/servers@2021-11-01' = {
  name: 'db-${companyName}-${environment}-server'
  location: location
  properties: {
    version: '12.0'
    administratorLogin: 'rbj'
    administratorLoginPassword: sqlAdminPassword
    // Lower environments use F1 and cannot use VNet integration. Keep one
    // firewall model across tiers and restrict the public endpoint to the App
    // Service outbound IP allowlist managed below.
    publicNetworkAccess: 'Enabled'
    administrators:{
      administratorType: 'ActiveDirectory'
      login: sqlAdminGroupName
      sid: sqlAdminGroup.id
      tenantId: subscription().tenantId
      azureADOnlyAuthentication: false
    }
  }
}

resource sqlDatabase 'Microsoft.Sql/servers/databases@2023-08-01-preview' = {
  parent: sqlServer
  name: 'db-${companyName}-${environment}'
  location: location
  sku: {
    name: 'Basic'
    tier: 'Basic'
  }
  properties: {
    requestedBackupStorageRedundancy: 'Local'
  }
}

// ──────────────────────────────────────────────────────────
// Storage Account
// Used for document storage and workflow assets.
// Identity needs Blob contributor access for managed identity uploads.
// ──────────────────────────────────────────────────────────────────────────────

resource storageAccount 'Microsoft.Storage/storageAccounts@2023-01-01' = {
  name: storageAccountName
  location: location
  kind: 'StorageV2'
  sku: { name: 'Standard_LRS' }
  tags: tags
  properties: {
    minimumTlsVersion: 'TLS1_2'
    supportsHttpsTrafficOnly: true
    allowBlobPublicAccess: false
  }
}

resource blobService 'Microsoft.Storage/storageAccounts/blobServices@2023-01-01' = {
  parent: storageAccount
  name: 'default'
  properties: {
    deleteRetentionPolicy: { enabled: true, days: 7 }
  }
}

resource uploadsContainer 'Microsoft.Storage/storageAccounts/blobServices/containers@2023-01-01' = {
  parent: blobService
  name: 'uploads'
}

resource documentsContainer 'Microsoft.Storage/storageAccounts/blobServices/containers@2023-01-01' = {
  parent: blobService
  name: 'documents'
}

resource powerBiWorksheetsContainer 'Microsoft.Storage/storageAccounts/blobServices/containers@2023-01-01' = {
  parent: blobService
  name: powerBiContainerName
  properties: {
    publicAccess: 'None'
  }
}

resource powerBiReaderRole 'Microsoft.Authorization/roleAssignments@2022-04-01' = if (!empty(powerBiReaderPrincipalId)) {
  name: guid(powerBiWorksheetsContainer.id, powerBiReaderPrincipalId, roles.storageBlobReader)
  scope: powerBiWorksheetsContainer
  properties: {
    principalId: powerBiReaderPrincipalId
    principalType: 'User'
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.storageBlobReader)
  }
}

resource storageRoleBlob 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid('${storageAccount.id}${identity.id}${roles.storageBlobContributor}')
  scope: storageAccount
  properties: {
    principalId: identity.properties.principalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.storageBlobContributor)
  }
}

// ──────────────────────────────────────────────────────────────────────────────
// Azure Communication Services
// Used for sending invite emails to new users via the ACS Email SDK.
// Authenticated through the shared user-assigned managed identity.
// ──────────────────────────────────────────────────────────────────────────────

resource communicationService 'Microsoft.Communication/communicationServices@2023-04-01' = {
  name: communicationServiceName
  location: 'global'
  tags: tags
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: { '${identity.id}': {} }
  }
  properties: {
    dataLocation: 'europe'
    linkedDomains: useCustomEmailDomain
      ? [
          azureManagedEmailDomain.id
          customEmailDomain.id
        ]
      : [
          azureManagedEmailDomain.id
        ]
  }
}

resource emailService 'Microsoft.Communication/emailServices@2023-04-01' = {
  name: emailServiceName
  location: 'global'
  tags: tags
  properties: {
    dataLocation: 'europe'
  }
}

// Keep the Azure-managed domain linked as an emergency rollback sender.
resource azureManagedEmailDomain 'Microsoft.Communication/emailServices/domains@2023-04-01' = {
  name: 'AzureManagedDomain'
  parent: emailService
  location: 'global'
  tags: tags
  properties: {
    domainManagement: 'AzureManaged'
  }
}

resource azureManagedSenderUsername 'Microsoft.Communication/emailServices/domains/senderUsernames@2023-03-31' = {
  parent: azureManagedEmailDomain
  name: 'DoNotReply'
  properties: {
    displayName: 'Workslip'
    username: 'DoNotReply'
  }
}

// Create the customer-managed domain in live so Azure exposes its DNS records.
// Linking and sender activation remain disabled until the operator has verified
// Domain, SPF, DKIM and DKIM2 and explicitly enables the deployment parameter.
resource customEmailDomain 'Microsoft.Communication/emailServices/domains@2023-04-01' = if (isProduction) {
  name: customEmailDomainName
  parent: emailService
  location: 'global'
  tags: tags
  properties: {
    domainManagement: 'CustomerManaged'
    userEngagementTracking: 'Disabled'
  }
}

resource customEmailSender 'Microsoft.Communication/emailServices/domains/senderUsernames@2023-04-01' = if (useCustomEmailDomain) {
  parent: customEmailDomain
  name: customEmailSenderUsername
  properties: {
    displayName: 'Workslip'
    username: customEmailSenderUsername
  }
}

// ──────────────────────────────────────────────────────────────────────────────
// Outputs
// ──────────────────────────────────────────────────────────────────────────────

output STORAGE_ACCOUNT_NAME string             = storageAccount.name
output POWER_BI_WORKSHEETS_BLOB_URL string     = 'https://${storageAccount.name}.blob.core.windows.net/${powerBiWorksheetsContainer.name}/worksheets.csv'
output MANAGED_IDENTITY_CLIENT_ID string       = identity.properties.clientId
output MANAGED_IDENTITY_PRINCIPAL_ID string    = identity.properties.principalId
output GITHUB_DEPLOYMENT_CLIENT_ID string      = githubDeploymentIdentity.properties.clientId
output GITHUB_DEPLOYMENT_PRINCIPAL_ID string   = githubDeploymentIdentity.properties.principalId
output SQL_ADMIN_GROUP_ID string               = sqlAdminGroup.id
output GITHUB_FEDERATED_CREDENTIAL_SUBJECT string = githubFederatedCredential.properties.subject
output APP_INSIGHTS_CONNECTION_STRING string   = appInsights.properties.ConnectionString
output KEY_VAULT_URI string                    = keyVault.properties.vaultUri
output AZURE_APP_CONFIG_ENDPOINT string        = appConfiguration.properties.endpoint
output AZURE_AD_OAUTH_APP_OBJECT_ID string      = EntraAppRegistrations.outputs.OAuthAppObjectId
output AZURE_AD_OAUTH_APP_CLIENT_ID string      = EntraAppRegistrations.outputs.OAuthAppId
output ACS_ENDPOINT string                     = 'https://${communicationService.properties.hostName}'
output ACS_CUSTOM_EMAIL_DOMAIN_ID string        = isProduction ? customEmailDomain.id : ''
output ACS_CUSTOM_EMAIL_DOMAIN_ACTIVE bool      = isProduction
output ACS_SENDER_ADDRESS string                = acsSenderAddress
