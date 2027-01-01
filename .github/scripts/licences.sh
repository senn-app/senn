#!/usr/bin/env bash
# Prints the licences of all that is in the built program: our own, and those of each package that parts of it come from.
#   .github/scripts/licences.sh src/Checkup/obj/Release/net11.0/linux-x64/native/senn.ilc.rsp
# That file is written by "dotnet publish" and names what went in. Runs at the top of the repository, where the packages are.
# docs/LICENSES.txt is what this printed. build.yml prints it again and stops when it is not the same.
set -euo pipefail
stop() { echo "$*" >&2; exit 1; }

list=$1
# The folder of a package is the one with its .nuspec. What lies in obj/ is our own.
folders=$(sed -n 's/^-r://p' "$list" | tr -d '"' | sed '/^obj\//d; s|/[^/]*$||' | sort -u)
packages=
while read -r folder; do
    while [ -n "$folder" ] && ! compgen -G "$folder/*.nuspec" > /dev/null; do folder=${folder%/*}; done
    [ -n "$folder" ] || stop "$list names a file that is in no package."
    packages+=$folder$'\n'
done <<< "$folders"

line() { printf '=%.0s' {1..80}; echo; }
part() { echo; line; echo "$1"; line; echo; cat "$2"; }
echo "These are the licences of Senn and of the parts of other projects that are in its program."
echo "What comes from a package whose name begins with microsoft.netcore is a part of .NET."
part "Senn" LICENSE
while read -r package; do
    # The name is the folder above the version. The end says for which processor: the text is the same for all.
    name=$(basename "$(dirname "$package")")
    name=${name%.linux-*}
    licence=$(find "$package" -maxdepth 1 -type f -iname 'license*' | sort)
    [ -n "$licence" ] || stop "The package $name has no file with its licence."
    notices=$(find "$package" -maxdepth 1 -type f -iname 'third-party-notices*' | sort)
    while read -r file; do
        part "$name: $(basename "$file")" "$file"
    done <<< "$licence${notices:+$'\n'$notices}"
done <<< "$(sort -u <<< "${packages%$'\n'}")"
