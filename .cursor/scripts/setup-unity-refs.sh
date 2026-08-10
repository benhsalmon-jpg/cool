#!/usr/bin/env bash
#
# Idempotent setup for the Unity C# compile-check toolchain.
#
# It guarantees two things are present on the machine:
#   1. The .NET SDK (provides the Roslyn C# compiler used to type-check scripts).
#   2. Unity reference assemblies under /opt/unity-refs/engine so scripts that use
#      UnityEngine / UnityEngine.UI / TMPro can be compiled outside the Editor.
#
# The reference assemblies are baked into the environment snapshot, so on a normal
# boot this script is a fast no-op. The heavy download/build path below only runs
# as a fallback when the assemblies are missing (e.g. a fresh machine).
#
set -euo pipefail

UNITY_VERSION="6000.0.81f1"
UNITY_CHANGESET="6238fec1e98f"
REFS_DIR="/opt/unity-refs/engine"

log() { printf '[setup-unity-refs] %s\n' "$*"; }

# 1) Ensure the .NET SDK (Roslyn/csc) and download tools are available.
NEED_PKGS=()
command -v dotnet >/dev/null 2>&1 || NEED_PKGS+=(dotnet-sdk-8.0)
command -v curl >/dev/null 2>&1 || NEED_PKGS+=(curl)
command -v xz >/dev/null 2>&1 || NEED_PKGS+=(xz-utils)
command -v tar >/dev/null 2>&1 || NEED_PKGS+=(tar)
if [ "${#NEED_PKGS[@]}" -gt 0 ]; then
  log "Installing prerequisites: ${NEED_PKGS[*]}"
  sudo apt-get update -y
  sudo apt-get install -y "${NEED_PKGS[@]}"
fi
log "Using dotnet $(dotnet --version)"

# 2) Fast path: reference assemblies already present.
if [ -f "$REFS_DIR/UnityEngine.dll" ] \
  && [ -f "$REFS_DIR/UnityEngine.UI.dll" ] \
  && [ -f "$REFS_DIR/Unity.TextMeshPro.dll" ]; then
  log "Unity reference assemblies already present in $REFS_DIR ($(ls "$REFS_DIR"/*.dll | wc -l) dlls); nothing to do."
  exit 0
fi

# 3) Fallback: build the reference assemblies from the (unlicensed) Unity Editor.
#    Downloading/extracting the Editor does not require a Unity license; only
#    launching the Editor to open/build a project does.
log "Reference assemblies missing; building from Unity ${UNITY_VERSION} (one-time)."
sudo mkdir -p /opt/unity-refs
sudo chown "$(id -un)" /opt/unity-refs
mkdir -p "$REFS_DIR"

WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT

TARBALL="$WORK/unity.tar.xz"
URL="https://download.unity3d.com/download_unity/${UNITY_CHANGESET}/LinuxEditorInstaller/Unity-${UNITY_VERSION}.tar.xz"
log "Downloading ${URL}"
curl -fSL --retry 4 --retry-delay 5 -o "$TARBALL" "$URL"

log "Extracting managed assemblies + built-in UGUI/TextMeshPro source..."
mkdir -p "$WORK/x"
tar -xJf "$TARBALL" -C "$WORK/x" --wildcards \
  'Editor/Data/Managed/UnityEngine/*' \
  'Editor/Data/Resources/PackageManager/BuiltInPackages/com.unity.ugui/*'

MANAGED="$WORK/x/Editor/Data/Managed/UnityEngine"
UGUI="$WORK/x/Editor/Data/Resources/PackageManager/BuiltInPackages/com.unity.ugui"

log "Staging UnityEngine module assemblies..."
cp "$MANAGED"/UnityEngine*.dll "$REFS_DIR/"

# UGUI and TextMeshPro ship as source in the built-in package, so compile them
# into reference assemblies against the engine modules.
build_dll() {
  local name="$1" src="$2"
  local proj="$WORK/$name"
  mkdir -p "$proj"
  cat >"$proj/$name.csproj" <<EOF
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>netstandard2.1</TargetFramework>
    <LangVersion>latest</LangVersion>
    <AssemblyName>$name</AssemblyName>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
    <GenerateAssemblyInfo>false</GenerateAssemblyInfo>
    <Nullable>disable</Nullable>
    <AllowUnsafeBlocks>true</AllowUnsafeBlocks>
    <DefineConstants>PACKAGE_PHYSICS;PACKAGE_PHYSICS2D;PACKAGE_ANIMATION;PACKAGE_TILEMAP;PACKAGE_UITOOLKIT</DefineConstants>
    <NoWarn>\$(NoWarn);CS0169;CS0649;CS0618;CS0067;CS0414;CS0108;CS1591;CS0672;CS0612;CS0219;CS0164</NoWarn>
    <ProduceReferenceAssembly>false</ProduceReferenceAssembly>
  </PropertyGroup>
  <ItemGroup>
    <Compile Include="$src/**/*.cs" />
  </ItemGroup>
  <ItemGroup>
    <UnityDll Include="$REFS_DIR/UnityEngine*.dll" />
    <Reference Include="@(UnityDll)"><Private>false</Private></Reference>
  </ItemGroup>
</Project>
EOF
  log "Compiling $name..."
  dotnet build -c Release -o "$proj/out" "$proj/$name.csproj" >/dev/null
  cp "$proj/out/$name.dll" "$REFS_DIR/"
}

build_dll "UnityEngine.UI" "$UGUI/Runtime/UGUI"
build_dll "Unity.TextMeshPro" "$UGUI/Runtime/TMP"

log "Done. $(ls "$REFS_DIR"/*.dll | wc -l) reference assemblies in $REFS_DIR."
