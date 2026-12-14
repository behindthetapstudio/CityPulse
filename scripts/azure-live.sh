#!/bin/bash
# CityPulse end to end on Azure (run in Azure Cloud Shell):  ./scripts/azure-live.sh <step>
#   deploy     everything in infra/main.bicep (about 8 minutes)
#              KUSTO=<your free cluster URI> to send history to Azure Data Explorer (Episode 9)
#   kusto      print the KQL to paste into your free cluster, with the identity filled in
#   functions  build + deploy the Functions pipeline
#   events     Event Grid: our alerts topic → the OnCityAlert function (Episode 13)
#   status     URLs, today's IoT Hub message count, recent function runs
#   delete     remove EVERYTHING (the resource group) so nothing is billed
set -euo pipefail
cd "$(dirname "$0")/.."
[ -f .live.env ] || echo "SUF=$(tr -dc a-z0-9 </dev/urandom | head -c 5)" > .live.env
source .live.env
LOC=${LOC:-centralindia}; RG=${RG:-rg-citypulse-live}; OWNER=${OWNER:-behindthetapstudio}
FN=func-citypulse-$SUF
say() { printf '\n\e[1;36m▶ %s\e[0m\n' "$*"; }
ok()  { printf '\e[32m✔ %s\e[0m\n' "$*"; }
out() { az deployment group show -g $RG -n citypulse --query "properties.outputs.$1.value" -o tsv; }
az config set extension.use_dynamic_install=yes_without_prompt core.only_show_errors=true -o none 2>/dev/null

case "${1:-}" in
deploy)
  say "Resource group $RG in $LOC (suffix $SUF)"
  az group create -n $RG -l $LOC --tags project=citypulse -o none && ok "$RG"
  for p in Microsoft.App Microsoft.OperationalInsights Microsoft.Devices Microsoft.SignalRService Microsoft.Maps \
           Microsoft.DocumentDB Microsoft.EventGrid Microsoft.KeyVault Microsoft.Web; do
    az provider register -n $p -o none; done
  say "Bicep: IoT Hub, Functions, Cosmos DB, SignalR, Maps, Event Grid, Container Apps… all free tiers"
  az deployment group create -g $RG -n citypulse -f infra/main.bicep \
     -p suffix=$SUF imageOwner=$OWNER cosmosFreeTier=${COSMOS_FREE:-true} kustoClusterUri=${KUSTO:-} -o none && ok "deployed"
  az resource list -g $RG --query "[].{name:name, type:type}" -o table ;;
kusto)
  sed -e "s/<identityClientId>/$(out identityClientId)/g" -e "s/<tenantId>/$(out tenantId)/g" scripts/kusto-setup.kql ;;
functions)
  say "Functions: publish + zip deploy"
  rm -rf /tmp/cp-fn && dotnet publish src/CityPulse.Processing -c Release -o /tmp/cp-fn --nologo -v q
  (cd /tmp/cp-fn && rm -f ../cp-fn.zip && zip -qr ../cp-fn.zip .)
  az functionapp deployment source config-zip -g $RG -n $FN --src /tmp/cp-fn.zip -o none && ok "deployed to $FN"
  az functionapp function list -g $RG -n $FN --query "[].name" -o tsv | sed 's#.*/#  • #' ;;
events)
  say "Event Grid: alerts topic → OnCityAlert"
  az eventgrid event-subscription create -n to-alert-function \
     --source-resource-id $(az eventgrid topic show -g $RG -n $(out topicName) --query id -o tsv) \
     --endpoint-type azurefunction --endpoint $(az functionapp show -g $RG -n $FN --query id -o tsv)/functions/OnCityAlert \
     -o none && ok "subscription to-alert-function" ;;
status)
  say "CityPulse"
  echo "  Dashboard: $(out webUrl)"
  say "IoT Hub messages today (free tier: 8,000)"
  az iot hub show-quota-metrics -n $(out iotHub) --query "[?name=='TotalMessages'].{used:currentValue, limit:maxValue}" -o table || true
  say "Devices"
  az iot hub device-identity list -n $(out iotHub) --query "[].{device:deviceId, state:connectionState}" -o table || true ;;
delete)
  say "Deleting $RG and everything in it"
  az group delete -n $RG --yes && ok "gone"
  KV=$(az keyvault list-deleted --query "[?contains(name,'kv-cp-$SUF')].name" -o tsv)
  [ -n "$KV" ] && az keyvault purge -n $KV -o none && ok "purged soft-deleted vault $KV"
  echo "  Your free Data Explorer cluster is separate: delete it at https://dataexplorer.azure.com if you like."
  rm -f .live.env ;;
*) sed -n '2,10p' "$0" ;;
esac
