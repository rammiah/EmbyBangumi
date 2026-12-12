#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"
mkdir -p dist
root="$PWD"
dotnet build src/EmbyBangumi -c Release -m:1 "$@"
cd src/EmbyBangumi/bin/Release/net8.0
"${ILREPACK:-ilrepack}" /internalize /lib:"${EmbyDir:-.}" /out:"$root/dist/EmbyBangumi.dll" EmbyBangumi.dll Newtonsoft.Json.dll Microsoft.Data.Sqlite.dll SQLitePCLRaw.core.dll SQLitePCLRaw.provider.sqlite3.dll
