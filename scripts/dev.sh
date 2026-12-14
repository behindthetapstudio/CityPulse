#!/bin/bash
# Run CityPulse on your laptop. Needs only the .NET 10 SDK: no Docker, no Azure account.
#   ./scripts/dev.sh            web app + 10 simulated sensors (one reading every 2 minutes each)
#   SIM_SPEEDUP=20 ./scripts/dev.sh   same, but 20x faster, for demos
set -euo pipefail
cd "$(dirname "$0")/.."
trap 'kill 0' EXIT
mkdir -p .data
dotnet run --project src/CityPulse.Web --launch-profile http &
sleep 10
dotnet run --project src/CityPulse.Simulator &
echo "CityPulse: http://localhost:5400"
wait
