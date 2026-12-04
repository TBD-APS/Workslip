#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")"
sha512sum --check --strict SHA512SUMS
work=$(mktemp -d)
trap 'rm -rf -- "$work"' EXIT
cp FeatureFlagsSmoke.csproj Program.cs NuGet.Config packages.lock.json "$work/"
cp -R feed "$work/feed"
cd "$work"
export NUGET_PACKAGES="$work/cache"
export DOTNET_CLI_TELEMETRY_OPTOUT=1
dotnet restore FeatureFlagsSmoke.csproj --configfile NuGet.Config --locked-mode
dotnet run --project FeatureFlagsSmoke.csproj --configuration Release --no-restore
