#!/bin/bash
set -euo pipefail
unset LS_REPLAY_LOG
export MSBUILDDISABLENODEREUSE=1
export XDG_CONFIG_HOME=$(mktemp -d)
export LS_PROBE_ROOT="$XDG_CONFIG_HOME"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=1
python3 review.py
python3 regression.py
dotnet run --project ReviewProbe -c Release
python3 integration-check.py
dotnet test LsTranslate.Tests -c Release
dotnet run --project Probe -c Release
dotnet run --project SetupProbe -c Release
dotnet run --project VoiceProbe -c Release -p:BuildInParallel=false
dotnet build LsTranslate.App -c Release -m:1 -p:BuildInParallel=false -p:RestoreDisableParallel=true
dotnet publish LsTranslate.App -c Release -m:1 -p:BuildInParallel=false -p:RestoreDisableParallel=true -r win-x64 --self-contained false -p:PublishSingleFile=false -p:DebugType=None -o ../dist
dotnet publish LocalReplay -c Release -m:1 -p:BuildInParallel=false -p:RestoreDisableParallel=true -r win-x64 --self-contained false -p:PublishSingleFile=false -p:DebugType=None -o ../dist
