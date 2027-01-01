#!/bin/sh
# Stops when a built file asks for a newer glibc than we promise.
#   .github/scripts/glibc.sh FILE
# This is the promise, and the only place for it. Debian 11 and Ubuntu 20.04 have 2.31.
promised=2.29
set -eu

# "objdump -p" and not "-T": it also names what a file asks for without a function, such as GLIBC_ABI_DT_RELR.
said=$(objdump -p "$1") || { echo "We could not read $1."; exit 1; }
asks=$(echo "$said" | sed -n '/^Version References:/,$p' | grep -o 'GLIBC_[^ ]*' | sort -Vu)
[ -n "$asks" ] || { echo "We could not read which glibc $1 asks for."; exit 1; }
odd=$(echo "$asks" | grep -vE '^GLIBC_[0-9]+(\.[0-9]+)+$' || true)
[ -z "$odd" ] || { echo "$1 asks for $odd, which an old glibc does not have."; exit 1; }
newest=$(echo "$asks" | tail -n 1 | cut -d _ -f 2)
if [ "$(printf '%s\n' "$newest" "$promised" | sort -V | tail -n 1)" != "$promised" ]; then
    echo "$1 asks for glibc $newest. That is more than the $promised we promise."
    exit 1
fi
echo "$1 asks for glibc $newest. We promise $promised."
