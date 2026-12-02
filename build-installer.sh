#!/usr/bin/env bash
# Builds TimeTracker-Setup.exe (the installer wizard AND the app, in one file). Works on Linux, macOS and Windows (Git Bash).
# Needs the .NET 8 SDK.   ./build-installer.sh          -> talks to http://127.0.0.1:5080 (npm run dev on this PC)
#                         ./build-installer.sh prod     -> uses TimeTracker/Config/appsettings.json (fill in your server first)
set -euo pipefail
cd "$(dirname "$0")"
extra=(); [ "${1:-local}" = "prod" ] || extra=(-p:AgentConfig=local)
dotnet publish TimeTracker/TimeTracker.csproj -c Release "${extra[@]}" -o TimeTracker/bin/publish
cp TimeTracker/bin/publish/TimeTracker.exe TimeTracker-Setup.exe
echo "Done: $(pwd)/TimeTracker-Setup.exe"
