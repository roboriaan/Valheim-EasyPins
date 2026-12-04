#!/usr/bin/env bash
#
# EasyPins - Linux/macOS build helper.
#
# The project file targets .NET Framework 4.8 (what BepInEx plugins for Valheim use), which a
# plain `dotnet build` on Linux cannot do on its own: it needs the .NET Framework reference
# assemblies, and the game/BepInEx assemblies it references. This script takes care of all of
# that, downloads what is missing once into .tools/, and builds the plugin.
#
#   ./build.sh                      # Debug build
#   ./build.sh -c Release           # Release build
#   ./build.sh --install            # build and copy the DLL into BepInEx/plugins
#   ./build.sh --install-bepinex    # unpack a Linux BepInEx into the game folder
#
# Run `./build.sh --help` for all options.

set -euo pipefail

ROOT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
PROJECT="$ROOT_DIR/EasyPins.csproj"
TOOLS_DIR="${EASYPINS_TOOLS_DIR:-$ROOT_DIR/.tools}"

# Versions downloaded on demand (override with the environment if you want something else).
BEPINEX_VERSION="${BEPINEX_VERSION:-5.4.23.6}"
NET48_REFS_VERSION="${NET48_REFS_VERSION:-1.0.3}"

CONFIGURATION="Debug"
VALHEIM_DIR="${VALHEIM_DIR:-}"
BEPINEX_CORE_DIR="${BEPINEX_CORE_DIR:-}"
NET48_REFS_DIR="${NET48_REFS_DIR:-}"
DO_INSTALL=0
DO_INSTALL_BEPINEX=0

say() { printf '\033[1;34m==>\033[0m %s\n' "$*"; }
warn() { printf '\033[1;33m!!\033[0m %s\n' "$*" >&2; }
die() { printf '\033[1;31merror:\033[0m %s\n' "$*" >&2; exit 1; }

usage() {
    cat <<EOF
Usage: ./build.sh [options]

Options:
  -c, --configuration <Debug|Release>  Build configuration (default: Debug)
      --valheim-dir <dir>              Valheim install directory (auto-detected by default)
      --bepinex-core <dir>             Directory containing BepInEx.dll and 0Harmony.dll
                                       (default: <valheim-dir>/BepInEx/core, else downloaded)
      --net48-refs <dir>               .NET Framework 4.8 reference assemblies
                                       (default: system mono if present, else downloaded)
      --install                        Copy the built EasyPins.dll into <valheim-dir>/BepInEx/plugins
      --install-bepinex                Unpack BepInEx $BEPINEX_VERSION (linux x64) into <valheim-dir>
  -h, --help                           Show this help

Environment overrides: VALHEIM_DIR, BEPINEX_CORE_DIR, NET48_REFS_DIR, EASYPINS_TOOLS_DIR,
BEPINEX_VERSION, NET48_REFS_VERSION
EOF
}

while [[ $# -gt 0 ]]; do
    case "$1" in
        -c|--configuration) CONFIGURATION="${2:-}"; shift 2 ;;
        --valheim-dir)      VALHEIM_DIR="${2:-}"; shift 2 ;;
        --bepinex-core)     BEPINEX_CORE_DIR="${2:-}"; shift 2 ;;
        --net48-refs)       NET48_REFS_DIR="${2:-}"; shift 2 ;;
        --install)          DO_INSTALL=1; shift ;;
        --install-bepinex)  DO_INSTALL_BEPINEX=1; shift ;;
        -h|--help)          usage; exit 0 ;;
        *)                  usage; die "unknown argument: $1" ;;
    esac
done

case "$CONFIGURATION" in
    Debug|Release) ;;
    *) die "configuration must be Debug or Release (got '$CONFIGURATION')" ;;
esac

# ---------------------------------------------------------------------------------------------
# Prerequisites
# ---------------------------------------------------------------------------------------------
command -v dotnet >/dev/null 2>&1 || die "dotnet SDK not found. Install one, e.g. 'sudo dnf install dotnet-sdk-8.0'."
command -v curl   >/dev/null 2>&1 || die "curl not found."
command -v unzip  >/dev/null 2>&1 || die "unzip not found. Install it, e.g. 'sudo dnf install unzip'."

mkdir -p "$TOOLS_DIR"

# Keep the SDK's caches inside the repo so nothing depends on a writable \$HOME.
export DOTNET_CLI_HOME="${DOTNET_CLI_HOME:-$TOOLS_DIR/dotnet-home}"
export NUGET_PACKAGES="${NUGET_PACKAGES:-$TOOLS_DIR/nuget}"
export DOTNET_NOLOGO=1
export DOTNET_CLI_TELEMETRY_OPTOUT=1
mkdir -p "$DOTNET_CLI_HOME" "$NUGET_PACKAGES"

download() { # url dest
    local url="$1" dest="$2"
    [[ -f "$dest" ]] && return 0
    say "Downloading $(basename "$dest")"
    curl -fsSL --retry 3 -o "$dest.part" "$url" || die "download failed: $url"
    mv "$dest.part" "$dest"
}

is_valheim_dir() { # dir
    [[ -n "$1" && -f "$1/valheim_Data/Managed/assembly_valheim.dll" ]]
}

# ---------------------------------------------------------------------------------------------
# Locate the game
# ---------------------------------------------------------------------------------------------
if [[ -n "$VALHEIM_DIR" ]]; then
    is_valheim_dir "$VALHEIM_DIR" || die "'$VALHEIM_DIR' does not look like a Valheim install (missing valheim_Data/Managed/assembly_valheim.dll)"
else
    steam_roots=(
        "$HOME/.steam/steam"
        "$HOME/.steam/root"
        "$HOME/.local/share/Steam"
        "$HOME/.var/app/com.valvesoftware.Steam/.local/share/Steam"
    )
    candidates=()
    for root in "${steam_roots[@]}"; do
        vdf="$root/steamapps/libraryfolders.vdf"
        [[ -f "$vdf" ]] || continue
        while IFS= read -r lib; do
            [[ -n "$lib" ]] && candidates+=("$lib")
        done < <(sed -n 's/^[[:space:]]*"path"[[:space:]]*"\(.*\)"[[:space:]]*$/\1/p' "$vdf")
        candidates+=("$root")
    done
    for lib in "${candidates[@]}"; do
        dir="$lib/steamapps/common/Valheim"
        if is_valheim_dir "$dir"; then
            VALHEIM_DIR="$dir"
            break
        fi
    done
    [[ -n "$VALHEIM_DIR" ]] || die "could not find Valheim. Pass it explicitly: ./build.sh --valheim-dir /path/to/Valheim"
fi
say "Valheim: $VALHEIM_DIR"

# ---------------------------------------------------------------------------------------------
# BepInEx core assemblies (BepInEx.dll, 0Harmony.dll)
# ---------------------------------------------------------------------------------------------
if [[ -z "$BEPINEX_CORE_DIR" ]]; then
    if [[ -f "$VALHEIM_DIR/BepInEx/core/BepInEx.dll" ]]; then
        BEPINEX_CORE_DIR="$VALHEIM_DIR/BepInEx/core"
    else
        zip="$TOOLS_DIR/BepInEx_linux_x64_$BEPINEX_VERSION.zip"
        download "https://github.com/BepInEx/BepInEx/releases/download/v$BEPINEX_VERSION/BepInEx_linux_x64_$BEPINEX_VERSION.zip" "$zip"
        BEPINEX_CORE_DIR="$TOOLS_DIR/bepinex-$BEPINEX_VERSION/BepInEx/core"
        if [[ ! -f "$BEPINEX_CORE_DIR/BepInEx.dll" ]]; then
            say "Unpacking BepInEx $BEPINEX_VERSION into $TOOLS_DIR/bepinex-$BEPINEX_VERSION"
            rm -rf "$TOOLS_DIR/bepinex-$BEPINEX_VERSION"
            mkdir -p "$TOOLS_DIR/bepinex-$BEPINEX_VERSION"
            unzip -q -o "$zip" -d "$TOOLS_DIR/bepinex-$BEPINEX_VERSION"
        fi
        warn "BepInEx is not installed in the game folder; using the assemblies from $BEPINEX_CORE_DIR for building."
    fi
fi
[[ -f "$BEPINEX_CORE_DIR/BepInEx.dll" && -f "$BEPINEX_CORE_DIR/0Harmony.dll" ]] \
    || die "BepInEx.dll / 0Harmony.dll not found in '$BEPINEX_CORE_DIR'"

# ---------------------------------------------------------------------------------------------
# .NET Framework 4.8 reference assemblies
# ---------------------------------------------------------------------------------------------
if [[ -z "$NET48_REFS_DIR" ]]; then
    # Mono ships the same reference assemblies and is enough for compiling.
    for mono_refs in /usr/lib/mono/4.8-api /usr/lib64/mono/4.8-api /usr/local/lib/mono/4.8-api \
                     /Library/Frameworks/Mono.framework/Versions/Current/lib/mono/4.8-api; do
        if [[ -f "$mono_refs/mscorlib.dll" ]]; then
            NET48_REFS_DIR="$mono_refs"
            break
        fi
    done
fi
if [[ -z "$NET48_REFS_DIR" ]]; then
    pkg="$TOOLS_DIR/Microsoft.NETFramework.ReferenceAssemblies.net48.$NET48_REFS_VERSION.nupkg"
    download "https://api.nuget.org/v3-flatcontainer/microsoft.netframework.referenceassemblies.net48/$NET48_REFS_VERSION/microsoft.netframework.referenceassemblies.net48.$NET48_REFS_VERSION.nupkg" "$pkg"
    NET48_REFS_DIR="$TOOLS_DIR/net48-refs/build/.NETFramework/v4.8"
    if [[ ! -f "$NET48_REFS_DIR/mscorlib.dll" ]]; then
        say "Unpacking .NET Framework 4.8 reference assemblies"
        rm -rf "$TOOLS_DIR/net48-refs"
        mkdir -p "$TOOLS_DIR/net48-refs"
        unzip -q -o "$pkg" -d "$TOOLS_DIR/net48-refs"
    fi
fi
[[ -f "$NET48_REFS_DIR/mscorlib.dll" ]] || die "no .NET Framework 4.8 reference assemblies in '$NET48_REFS_DIR'"

# ---------------------------------------------------------------------------------------------
# Optional: install BepInEx itself into the game folder
# ---------------------------------------------------------------------------------------------
if [[ $DO_INSTALL_BEPINEX -eq 1 ]]; then
    zip="$TOOLS_DIR/BepInEx_linux_x64_$BEPINEX_VERSION.zip"
    download "https://github.com/BepInEx/BepInEx/releases/download/v$BEPINEX_VERSION/BepInEx_linux_x64_$BEPINEX_VERSION.zip" "$zip"
    say "Installing BepInEx $BEPINEX_VERSION into $VALHEIM_DIR"
    unzip -q -o "$zip" -d "$VALHEIM_DIR"
    chmod +x "$VALHEIM_DIR/run_bepinex.sh" 2>/dev/null || true

    # run_bepinex.sh needs the game executable; the executable is the same every time, so bake it
    # in and `./run_bepinex.sh` works without arguments. A command line argument still wins.
    game_exe=""
    for candidate in "$VALHEIM_DIR"/*.x86_64 "$VALHEIM_DIR"/*.exe; do
        [[ -f "$candidate" ]] && [[ -z "$game_exe" ]] && game_exe="$(basename "$candidate")"
    done
    if [[ -n "$game_exe" ]] && file -b "$VALHEIM_DIR/$game_exe" | grep -q 'PE32'; then
        warn "'$game_exe' is a Windows executable: you are running the Proton/Windows build of the game."
        warn "Use the Windows BepInEx (BepInEx_win_x64) with a WINEDLLOVERRIDES launch option instead of this script."
        game_exe=""
    fi
    if [[ -n "$game_exe" && -f "$VALHEIM_DIR/run_bepinex.sh" ]]; then
        tmp_script="$(mktemp)"
        sed "s|^executable_name=\"\"|executable_name=\"./$game_exe\"|" \
            "$VALHEIM_DIR/run_bepinex.sh" > "$tmp_script"
        cat "$tmp_script" > "$VALHEIM_DIR/run_bepinex.sh"   # keeps owner/permissions
        rm -f "$tmp_script"
        say "Set executable_name=\"./$game_exe\" in run_bepinex.sh"
    fi

    cat <<EOF

BepInEx is unpacked into $VALHEIM_DIR.

Start the game in one of these two ways:

  - manual:          cd "$VALHEIM_DIR" && ./run_bepinex.sh
  - via Steam:       set the Launch Options of Valheim to
                         ./run_bepinex.sh %command%

Then put the plugin in place with: ./build.sh --install
BepInEx's log is at $VALHEIM_DIR/BepInEx/LogOutput.log

EOF
fi

# ---------------------------------------------------------------------------------------------
# Build
# ---------------------------------------------------------------------------------------------
say "Building $CONFIGURATION"
dotnet build "$PROJECT" \
    --nologo \
    -v minimal \
    -c "$CONFIGURATION" \
    -p:ValheimDir="$VALHEIM_DIR" \
    -p:ValheimCoreDir="$BEPINEX_CORE_DIR" \
    -p:FrameworkPathOverride="$NET48_REFS_DIR"

built="$ROOT_DIR/bin/$CONFIGURATION/EasyPins.dll"
[[ -f "$built" ]] || die "build reported success but $built is missing"
say "Built $built"

# ---------------------------------------------------------------------------------------------
# Optional: install the plugin
# ---------------------------------------------------------------------------------------------
if [[ $DO_INSTALL -eq 1 ]]; then
    plugins="$VALHEIM_DIR/BepInEx/plugins"
    mkdir -p "$plugins"
    cp -f "$built" "$plugins/EasyPins.dll"
    say "Installed $plugins/EasyPins.dll"
    if [[ ! -f "$VALHEIM_DIR/BepInEx/core/BepInEx.dll" ]]; then
        warn "BepInEx is not installed in the game folder yet - run ./build.sh --install-bepinex"
    fi
fi
