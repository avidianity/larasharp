#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
root=$PWD
scratch=$(mktemp -d)
scratch=$(cd "$scratch" && pwd -P)
trap 'rm -rf "$scratch"' EXIT
export DOTNET_CLI_HOME="$scratch/home"
dotnet new install "$root"
for name in Cedar Harbor; do
    dotnet new larasharp -n "$name" -o "$scratch/$name" --no-update-check
    (
        cd "$scratch/$name"
        test -f "$name.slnx"
        test ! -e .git
        test ! -e .template.config
        if grep -ri 'larasharp' .; then
            echo "Template name leaked into $name" >&2
            exit 1
        fi
        dotnet restore --locked-mode
        dotnet build --no-restore
        dotnet run --no-build --project "tests/$name.Tests"
        dotnet run --no-build --project "src/$name.Host" -- list | grep '^serve '
        if dotnet run --no-build --project "src/$name.Host" -- invalid; then
            echo "Accepted unknown command" >&2
            exit 1
        else
            test "$?" -eq 1
        fi
    )
done
