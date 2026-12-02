#!/usr/bin/env bash
# Shared by the package smoke scripts: pack every project under src/ into a folder feed that stands in for nuget.org, and
# write a nuget.config that uses it for RecursiveAI.OneGame.* and the real nuget.org for everything else.
#
# The smoke packs get a version of their own (<engine version>-smoke.<stamp>). The engine version is usually also the
# version on nuget.org (the package validation baseline), and a package that is already in NuGet's cache is never fetched
# again: with the same version, whichever copy got there first wins and the smoke can test the last release instead of the
# commit. A version that exists nowhere else makes that impossible, and check_local_packages proves it at the end.
#
#   . tools/ci/package-feed.sh; smoke_version <repo>                # sets $base_version and $version
#   pack_feed <repo> <work folder>                                  # sets $count; packs into <work>/feed
#   write_nuget_config <work folder> <folder to put nuget.config in>
#   check_local_packages <work folder>                              # the guard: run after the steps that restore

step() { printf '\n== %s\n' "$*"; }

smoke_version() {
  base_version=$(sed -n 's|.*<Version>\([1-9][0-9]*\.[^<]*\)</Version>.*|\1|p' "$1/Directory.Build.props" | head -1)
  [ -n "$base_version" ] || { echo "cannot read the engine version from Directory.Build.props"; return 1; }
  version="$base_version-smoke.$(date +%s)"
}

pack_feed() {
  local repo=$1 work=$2 project
  [ -n "${version:-}" ] || smoke_version "$repo" || return 1
  step "pack every packable project under src/ (version $version)"
  # Their own packages folder: the package validation baseline downloads the last release into the cache of whoever packs.
  mkdir -p "$work/feed" "$work/pack-nuget"
  (cd "$repo" && for project in src/*/*.csproj; do
    NUGET_PACKAGES="$work/pack-nuget" dotnet pack "$project" -c Release -p:Version="$version" -o "$work/feed" -v quiet -clp:NoSummary || exit 1
  done)
  count=$(ls "$work/feed"/*.nupkg | wc -l | tr -d ' ')
  echo "$count packages"
  "$(command -v python3 || command -v python)" "$repo/tools/ci/check-packages.py" "$work/feed" "$version" --smoke || return 1
}

write_nuget_config() {
  cat > "$2/nuget.config" <<CFG
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="local" value="$1/feed" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="local">
      <package pattern="RecursiveAI.OneGame.*" />
    </packageSource>
    <packageSource key="nuget.org">
      <package pattern="*" />
    </packageSource>
  </packageSourceMapping>
</configuration>
CFG
}

# Every RecursiveAI.OneGame.* package the run put in its packages folder, and the installed tool, must be the smoke version
# and must have come from the local feed.
check_local_packages() {
  "$(command -v python3 || command -v python)" "$(dirname "${BASH_SOURCE[0]:-$0}")/check-local-packages.py" "$1/nuget" "$1/feed" "$version" "$1/tools"
}
