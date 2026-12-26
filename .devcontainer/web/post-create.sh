#!/usr/bin/env bash
set -euo pipefail

mkdir -p Artifacts/{Bin,Obj,AutomationBin,testcheck,Automation,Package,Tools,Scratch}
dotnet restore ManaEditor.Web/ManaEditor.Web.csproj --disable-parallel
