// CityPulse on Azure: everything in one file, so you can read it top to bottom.
// Deploy:  az deployment group create -g rg-citypulse -f infra/main.bicep -p suffix=<5 letters>
//
// Cost: every service here has a free tier. Azure Data Explorer's free cluster lives outside
// your subscription: create it at https://dataexplorer.azure.com/freecluster and pass its URI.
// Delete the resource group when you're done:  az group delete -n rg-citypulse --yes

@description('Short unique suffix, e.g. "k3x9q". Keeps global names unique.')
param suffix string
param location string = resourceGroup().location

@description('Azure Maps accounts live in a few regions only; the map itself works everywhere.')
param mapsLocation string = 'eastus'

@description('GitHub user/org whose public GHCR images we run (ghcr.io/<owner>/citypulse-*).')
param imageOwner string = 'behindthetapstudio'
param imageTag string = 'latest'

@description('Free tiers allow one per subscription. Set false if you already use them elsewhere.')
param cosmosFreeTier bool = true

@description('Your free Azure Data Explorer cluster, e.g. https://kvc-abc123.southcentralus.kusto.windows.net (Episode 9).')
param kustoClusterUri string = ''
param kustoDatabase string = 'CityPulse'

@description('Optional Teams/Slack/Discord incoming-webhook URL for critical alerts (Episode 13).')
@secure()
param alertWebhookUrl string = ''

var name = 'citypulse'
var tags = { project: 'CityPulse', course: 'Behind the Tap' }

// ───────────────────────────── identity + monitoring (Episodes 15, 16) ─────────────────────────────

resource id 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: 'id-${name}-${suffix}'
  location: location
  tags: tags
}

resource logs 'Microsoft.OperationalInsights/workspaces@2023-09-01' = {
  name: 'log-${name}-${suffix}'
  location: location
  tags: tags
  properties: { sku: { name: 'PerGB2018' }, retentionInDays: 30, workspaceCapping: { dailyQuotaGb: 1 } }
}

resource appInsights 'Microsoft.Insights/components@2020-02-02' = {
  name: 'appi-${name}-${suffix}'
  location: location
  kind: 'web'
  tags: tags
  properties: { Application_Type: 'web', WorkspaceResourceId: logs.id }
}

// ───────────────────────────── IoT Hub (Episode 3) ─────────────────────────────

resource iot 'Microsoft.Devices/IotHubs@2023-06-30' = {
  name: 'iot-${name}-${suffix}'
  location: location
  tags: tags
  sku: { name: 'F1', capacity: 1 }       // free: 8,000 messages a day, 500 devices, one per subscription
  properties: {
    eventHubEndpoints: { events: { retentionTimeInDays: 1, partitionCount: 2 } }
  }
}

// The built-in endpoint is read with an Event Hubs connection string. That's the one secret
// in CityPulse we can't avoid, so it goes straight into Key Vault and nowhere else.
var iotServiceKey = filter(iot.listkeys().value, k => k.keyName == 'service')[0].primaryKey
var iotEventsConnection = 'Endpoint=${iot.properties.eventHubEndpoints.events.endpoint};SharedAccessKeyName=service;SharedAccessKey=${iotServiceKey};EntityPath=${iot.properties.eventHubEndpoints.events.path}'

// ───────────────────────────── Key Vault (Episode 15) ─────────────────────────────

resource vault 'Microsoft.KeyVault/vaults@2023-07-01' = {
  name: 'kv-cp-${suffix}'
  location: location
  tags: tags
  properties: {
    tenantId: subscription().tenantId
    sku: { family: 'A', name: 'standard' }
    enableRbacAuthorization: true
    enableSoftDelete: true
    softDeleteRetentionInDays: 7
  }
}

resource iotSecret 'Microsoft.KeyVault/vaults/secrets@2023-07-01' = {
  parent: vault
  name: 'iothub-events'
  properties: { value: iotEventsConnection }
}

resource webhookSecret 'Microsoft.KeyVault/vaults/secrets@2023-07-01' = if (!empty(alertWebhookUrl)) {
  parent: vault
  name: 'alert-webhook'
  properties: { value: alertWebhookUrl }
}

// ───────────────────────────── Cosmos DB (Episode 6) ─────────────────────────────

resource cosmos 'Microsoft.DocumentDB/databaseAccounts@2024-11-15' = {
  name: 'cosmos-${name}-${suffix}'
  location: location
  tags: tags
  kind: 'GlobalDocumentDB'
  properties: {
    databaseAccountOfferType: 'Standard'
    enableFreeTier: cosmosFreeTier       // 1000 RU/s + 25 GB free, forever
    disableLocalAuth: true               // Entra ID only
    locations: [ { locationName: location, failoverPriority: 0 } ]
    consistencyPolicy: { defaultConsistencyLevel: 'Session' }
  }
}

resource cosmosDb 'Microsoft.DocumentDB/databaseAccounts/sqlDatabases@2024-11-15' = {
  parent: cosmos
  name: 'citypulse'
  properties: {
    resource: { id: 'citypulse' }
    options: { throughput: 1000 }        // shared by both containers = exactly the free allowance
  }
}

resource devicesContainer 'Microsoft.DocumentDB/databaseAccounts/sqlDatabases/containers@2024-11-15' = {
  parent: cosmosDb
  name: 'devices'
  properties: { resource: { id: 'devices', partitionKey: { paths: [ '/id' ], kind: 'Hash' } } }
}

resource alertsContainer 'Microsoft.DocumentDB/databaseAccounts/sqlDatabases/containers@2024-11-15' = {
  parent: cosmosDb
  name: 'alerts'
  properties: { resource: { id: 'alerts', partitionKey: { paths: [ '/DeviceId' ], kind: 'Hash' }, defaultTtl: 86400 } }
}

// ───────────────────────────── SignalR Service (Episode 7) ─────────────────────────────

resource signalr 'Microsoft.SignalRService/signalR@2024-03-01' = {
  name: 'sigr-${name}-${suffix}'
  location: location
  tags: tags
  kind: 'SignalR'
  sku: { name: 'Free_F1', capacity: 1 }  // 20 connections, 20,000 messages a day
  properties: {
    features: [ { flag: 'ServiceMode', value: 'Default' } ]   // our web app hosts the hub
    disableLocalAuth: true
  }
}

// ───────────────────────────── Azure Maps (Episode 8) ─────────────────────────────

resource maps 'Microsoft.Maps/accounts@2023-06-01' = {
  name: 'map-${name}-${suffix}'
  location: mapsLocation
  tags: tags
  kind: 'Gen2'
  sku: { name: 'G2' }                    // Gen2: thousands of free map-tile requests every month
  properties: { disableLocalAuth: true } // no keys: browsers get Entra tokens from our web app
}

// ───────────────────────────── Event Grid (Episode 13) ─────────────────────────────

resource topic 'Microsoft.EventGrid/topics@2025-02-15' = {
  name: 'egt-${name}-${suffix}'
  location: location
  tags: tags
  properties: { inputSchema: 'EventGridSchema', disableLocalAuth: true }   // first 100,000 operations a month are free
}

// ───────────────────────────── Storage for Functions (Episode 4) ─────────────────────────────

resource storage 'Microsoft.Storage/storageAccounts@2023-05-01' = {
  name: 'st${name}${suffix}'
  location: location
  tags: tags
  sku: { name: 'Standard_LRS' }
  kind: 'StorageV2'
  properties: { allowBlobPublicAccess: false, allowSharedKeyAccess: false, minimumTlsVersion: 'TLS1_2' }
}

resource blobService 'Microsoft.Storage/storageAccounts/blobServices@2023-05-01' = {
  parent: storage
  name: 'default'
}

resource deployments 'Microsoft.Storage/storageAccounts/blobServices/containers@2023-05-01' = {
  parent: blobService
  name: 'function-deployments'
}

// ───────────────────────────── Functions: the pipeline (Episodes 4, 5, 13) ─────────────────────────────

resource plan 'Microsoft.Web/serverfarms@2024-04-01' = {
  name: 'plan-${name}-${suffix}'
  location: location
  tags: tags
  kind: 'functionapp'
  sku: { name: 'FC1', tier: 'FlexConsumption' }
  properties: { reserved: true }
}

resource functions 'Microsoft.Web/sites@2024-04-01' = {
  name: 'func-${name}-${suffix}'
  location: location
  tags: tags
  kind: 'functionapp,linux'
  identity: { type: 'UserAssigned', userAssignedIdentities: { '${id.id}': {} } }
  properties: {
    serverFarmId: plan.id
    httpsOnly: true
    keyVaultReferenceIdentity: id.id     // read Key Vault references as our managed identity
    functionAppConfig: {
      deployment: { storage: {
        type: 'blobContainer'
        value: '${storage.properties.primaryEndpoints.blob}function-deployments'
        authentication: { type: 'UserAssignedIdentity', userAssignedIdentityResourceId: id.id }
      } }
      scaleAndConcurrency: { maximumInstanceCount: 40, instanceMemoryMB: 2048 }
      runtime: { name: 'dotnet-isolated', version: '10.0' }
    }
    siteConfig: {
      appSettings: [
        { name: 'AzureWebJobsStorage__accountName', value: storage.name }
        { name: 'AzureWebJobsStorage__credential', value: 'managedidentity' }
        { name: 'AzureWebJobsStorage__clientId', value: id.properties.clientId }
        { name: 'IoTHubEvents', value: '@Microsoft.KeyVault(SecretUri=${vault.properties.vaultUri}secrets/iothub-events)' }
        { name: 'IoTHubEventHubName', value: iot.properties.eventHubEndpoints.events.path }
        { name: 'AZURE_CLIENT_ID', value: id.properties.clientId }
        { name: 'APPLICATIONINSIGHTS_CONNECTION_STRING', value: appInsights.properties.ConnectionString }
        { name: 'Cosmos__Endpoint', value: cosmos.properties.documentEndpoint }
        { name: 'Kusto__ClusterUri', value: kustoClusterUri }
        { name: 'Kusto__Database', value: kustoDatabase }
        { name: 'SignalR__Endpoint', value: 'https://${signalr.properties.hostName}' }
        { name: 'Alerts__TopicEndpoint', value: topic.properties.endpoint }
        { name: 'Alerts__WebhookUrl', value: empty(alertWebhookUrl) ? '' : '@Microsoft.KeyVault(SecretUri=${vault.properties.vaultUri}secrets/alert-webhook)' }
      ]
    }
  }
  dependsOn: [ storageRole, vaultRole, cosmosRole, signalrRole, signalrRestRole, topicRole, deployments, iotSecret ]
}

// ───────────────────────────── Container Apps: dashboard + simulator (Episodes 2, 14) ─────────────────────────────

resource env 'Microsoft.App/managedEnvironments@2024-03-01' = {
  name: 'cae-${name}-${suffix}'
  location: location
  tags: tags
  properties: {
    workloadProfiles: [ { name: 'Consumption', workloadProfileType: 'Consumption' } ]
    appLogsConfiguration: {
      destination: 'log-analytics'
      logAnalyticsConfiguration: { customerId: logs.properties.customerId, sharedKey: logs.listKeys().primarySharedKey }
    }
  }
}

var image = 'ghcr.io/${imageOwner}/citypulse'

resource web 'Microsoft.App/containerApps@2024-03-01' = {
  name: 'ca-cp-web'
  location: location
  tags: tags
  identity: { type: 'UserAssigned', userAssignedIdentities: { '${id.id}': {} } }
  properties: {
    environmentId: env.id
    workloadProfileName: 'Consumption'
    configuration: {
      ingress: { external: true, targetPort: 8080, transport: 'auto' }
    }
    template: {
      containers: [ {
        name: 'web'
        image: '${image}-web:${imageTag}'
        resources: { cpu: json('0.5'), memory: '1Gi' }
        env: [
          { name: 'AZURE_CLIENT_ID', value: id.properties.clientId }
          { name: 'APPLICATIONINSIGHTS_CONNECTION_STRING', value: appInsights.properties.ConnectionString }
          { name: 'Cosmos__Endpoint', value: cosmos.properties.documentEndpoint }
          { name: 'Kusto__ClusterUri', value: kustoClusterUri }
          { name: 'Kusto__Database', value: kustoDatabase }
          { name: 'SignalR__Endpoint', value: 'https://${signalr.properties.hostName}' }
          { name: 'IoTHub__HostName', value: iot.properties.hostName }
          { name: 'Maps__ClientId', value: maps.properties.uniqueId }
        ]
      } ]
      scale: { minReplicas: 0, maxReplicas: 2 }
    }
  }
  dependsOn: [ cosmosRole, signalrRole, mapsRole, iotRole ]
}

// The "devices". A real deployment wouldn't have this: the sensors would be out in the city.
resource simulator 'Microsoft.App/containerApps@2024-03-01' = {
  name: 'ca-cp-sim'
  location: location
  tags: tags
  identity: { type: 'UserAssigned', userAssignedIdentities: { '${id.id}': {} } }
  properties: {
    environmentId: env.id
    workloadProfileName: 'Consumption'
    template: {
      containers: [ {
        name: 'simulator'
        image: '${image}-simulator:${imageTag}'
        resources: { cpu: json('0.25'), memory: '0.5Gi' }
        env: [
          { name: 'AZURE_CLIENT_ID', value: id.properties.clientId }
          { name: 'IoTHub__HostName', value: iot.properties.hostName }
        ]
      } ]
      scale: { minReplicas: 1, maxReplicas: 1 }   // always on, exactly one
    }
  }
  dependsOn: [ iotRole ]
}

// ───────────────────────────── who may do what (Episode 15) ─────────────────────────────

var principal = id.properties.principalId
func roleId(guidValue string) string => subscriptionResourceId('Microsoft.Authorization/roleDefinitions', guidValue)

resource storageRole 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: storage
  name: guid(storage.id, id.id, 'blob-owner')
  properties: { principalId: principal, principalType: 'ServicePrincipal', roleDefinitionId: roleId('b7e6dc6d-f1e8-4753-8033-0f276bb0955b') }   // Storage Blob Data Owner
}

resource vaultRole 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: vault
  name: guid(vault.id, id.id, 'kv-secrets-user')
  properties: { principalId: principal, principalType: 'ServicePrincipal', roleDefinitionId: roleId('4633458b-17de-408a-b874-0445c86b69e6') }   // Key Vault Secrets User
}

resource iotRole 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: iot
  name: guid(iot.id, id.id, 'iot-data')
  properties: { principalId: principal, principalType: 'ServicePrincipal', roleDefinitionId: roleId('4fc6c259-987e-4a07-842e-c321cc9d413f') }   // IoT Hub Data Contributor
}

resource signalrRole 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: signalr
  name: guid(signalr.id, id.id, 'app-server')
  properties: { principalId: principal, principalType: 'ServicePrincipal', roleDefinitionId: roleId('420fcaa2-552c-430f-98ca-3264be4806c7') }   // SignalR App Server
}

// App Server covers the web app's server connection. The Functions push through the REST API,
// which needs its own role (found on the real Azure run: 403 on send/action without it).
resource signalrRestRole 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: signalr
  name: guid(signalr.id, id.id, 'rest-api-owner')
  properties: { principalId: principal, principalType: 'ServicePrincipal', roleDefinitionId: roleId('fd53cd77-2268-407a-8f46-7e7863d0f521') }   // SignalR REST API Owner
}

resource mapsRole 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: maps
  name: guid(maps.id, id.id, 'maps-reader')
  properties: { principalId: principal, principalType: 'ServicePrincipal', roleDefinitionId: roleId('423170ca-a8f6-4b0f-8487-9e4eb8f49bfa') }   // Azure Maps Data Reader
}

resource topicRole 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: topic
  name: guid(topic.id, id.id, 'eg-sender')
  properties: { principalId: principal, principalType: 'ServicePrincipal', roleDefinitionId: roleId('d5a91429-5739-47e2-a06b-3470a27159e7') }   // EventGrid Data Sender
}

// Cosmos DB data access uses its own role system (built-in "Data Contributor").
resource cosmosRole 'Microsoft.DocumentDB/databaseAccounts/sqlRoleAssignments@2024-11-15' = {
  parent: cosmos
  name: guid(cosmos.id, id.id, 'data-contributor')
  properties: {
    principalId: principal
    roleDefinitionId: '${cosmos.id}/sqlRoleDefinitions/00000000-0000-0000-0000-000000000002'
    scope: cosmos.id
  }
}

output webUrl string = 'https://${web.properties.configuration.ingress.fqdn}'
output functionApp string = functions.name
output iotHub string = iot.name
output topicName string = topic.name
output identityClientId string = id.properties.clientId
output tenantId string = subscription().tenantId
