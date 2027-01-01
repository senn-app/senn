#!/usr/bin/env bash
# Makes the release of a tag. Everything goes to a draft first, and the draft is published in one step.
#   .github/scripts/release.sh check v0.1.0          may this version be released? Changes nothing.
#   .github/scripts/release.sh make v0.1.0 FOLDER    makes it, with the two built files in FOLDER
# Run again for the same tag, it finishes a draft that is there. It never changes a release that is published.
# Needs GITHUB_REPOSITORY and GH_TOKEN, and to make a release SUMS: the two lines "sha256  name" from the jobs that built
# the files. Runs where the tag is checked out. test-release.py tries all of this without GitHub.
set -euo pipefail

what=$1 tag=$2 folder=${3:-}
version=${tag#v}
repo=repos/$GITHUB_REPOSITORY
built=(senn-linux-x64 senn-linux-arm64)
stop() { echo "::error::$*"; exit 1; }

# One line for each release: id, "draft" or "published", tag. Drafts only show to a token that may write.
releases=$(gh api --paginate "$repo/releases?per_page=100" --jq '.[] | [.id, if .draft then "draft" else "published" end, .tag_name] | @tsv')
of_tag() { awk -F '\t' -v state="$1" -v tag="$tag" '$2 == state && $3 == tag { print $1 }' <<< "$releases"; }

# Each answer goes into a variable first: only so the script ends when looking itself went wrong.
out=$(of_tag published)
[ -z "$out" ] || stop "$tag is published already, and we never change a published release. Take a new version."
published=$(awk -F '\t' '$2 == "published" && $3 ~ /^v[0-9]+\.[0-9]+\.[0-9]+$/ { print substr($3, 2) }' <<< "$releases")
python3 -I "$(dirname "$0")/versions.py" versions.json "$version" $published || stop "versions.json does not fit $tag. The line above says why."

# A tag can be moved or deleted while we work or between two runs. GitHub would then publish something else under this name.
commit=$(git rev-parse HEAD)
tag_is_ours() {
    local at
    at=$(gh api "$repo/commits/tags/$tag" --jq .sha) || stop "The tag $tag is not there any more. $*"
    [ "$at" = "$commit" ] || stop "The tag $tag points to $at now, but this run is for $commit. $*"
}
tag_is_ours

[ "$what" = make ] || exit 0

cp versions.json docs/LICENSES.txt "$folder/"
cd "$folder"
files=("${built[@]}" LICENSES.txt SHA256SUMS versions.json)
# The sums come from the jobs that built the files, not from what lies here: somebody could have changed it on the way.
echo "${SUMS:-}" | sed '/^$/d' > SHA256SUMS
[ "$(sed -E 's/^[0-9a-f]{64}  //' SHA256SUMS)" = "$(printf '%s\n' "${built[@]}")" ] || stop "The sums of the build are not one for each file: ${SUMS:-none}"
sha256sum --check --strict SHA256SUMS || stop "These are not the files that were built. Nothing is published."
# The text is the one of the tag. The jobs that built the files compared it with the packages they used.
sha256sum LICENSES.txt >> SHA256SUMS

notes='`senn-linux-x64` is for Intel and AMD, `senn-linux-arm64` is for ARM. `SHA256SUMS` tells whether your download is whole. `LICENSES.txt` has the licences of Senn and of the parts of .NET in it. `versions.json` lists all versions so far; you do not need it.'
# No target_commitish: the tag is there, and with one GitHub refuses a token that may not change workflows.
about=(-f "tag_name=$tag" -f "name=Senn $version" -f "body=$notes" -F draft=true -F prerelease=false)
drafts=$(of_tag draft)
drafts=($drafts)
case ${#drafts[@]} in
    0) id=$(gh api "$repo/releases" "${about[@]}" --jq .id)
       echo "Made a draft for $tag." ;;
    1) id=${drafts[0]}
       echo "Found a draft for $tag. We empty it and fill it again."
       gh api --method PATCH "$repo/releases/$id" "${about[@]}" --silent
       for old in $(gh api --paginate "$repo/releases/$id/assets" --jq '.[].id'); do
           gh api --method DELETE "$repo/releases/assets/$old"
       done ;;
    *) stop "There are ${#drafts[@]} drafts for $tag. Delete all but one, and run this again." ;;
esac

for file in "${files[@]}"; do
    gh api --method POST "https://uploads.github.com/$repo/releases/$id/assets?name=$file" \
        -H 'Content-Type: application/octet-stream' --input "$file" --silent
done

# What GitHub has must be what was built, and the three small files: these names, these sums, nothing else.
there=$(gh api --paginate "$repo/releases/$id/assets" --jq '.[] | "\(.digest)  \(.name)  \(.state)"' | sort)
here=$({ cat SHA256SUMS; sha256sum SHA256SUMS versions.json; } | sed 's/.*/sha256:&  uploaded/' | sort)
echo "$there"
[ "$there" = "$here" ] || stop "The draft for $tag is not whole. Nothing is published. Run this again."

tag_is_ours
gh api --method PATCH "$repo/releases/$id" -F draft=false -f make_latest=true --silent
tag_is_ours "$tag is published all the same, with files built from $commit. Look at it by hand."
for _ in 1 2 3 4 5; do
    latest=$(gh api "$repo/releases/latest" --jq .tag_name) || latest=none
    [ "$latest" != "$tag" ] || { echo "$tag is published, and it is the latest."; exit 0; }
    sleep 3
done
stop "$tag is published, but GitHub names $latest as the latest. Look at the releases by hand."
