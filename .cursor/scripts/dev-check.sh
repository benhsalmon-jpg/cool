#!/usr/bin/env bash
#
# Editor-independent compile/type-check for the gameplay scripts under Assets/.
# Compiles them with Roslyn against the staged Unity reference assemblies and
# reports any compiler diagnostics. Use this as the fast inner-loop check when
# editing C# without opening the Unity Editor.
#
set -euo pipefail

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
REFS_DIR="/opt/unity-refs/engine"

if [ ! -f "$REFS_DIR/UnityEngine.dll" ]; then
  echo "[dev-check] Unity reference assemblies missing; running setup..."
  bash "$REPO_ROOT/.cursor/scripts/setup-unity-refs.sh"
fi

echo "[dev-check] Compiling Assets/**/*.cs against Unity reference assemblies in $REFS_DIR"
exec dotnet build -nologo -clp:NoSummary "$REPO_ROOT/.cursor/unitycheck/Assembly-CSharp.csproj" "$@"
