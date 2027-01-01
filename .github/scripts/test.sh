#!/bin/sh
# Tries the other scripts in this folder on made-up input. Needs python3, jq, gcc and objdump.
#   .github/scripts/test.sh
set -u
here=$(dirname "$(realpath "$0")")
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
failed=0

# try EXIT-CODE TEXT COMMAND...   TEXT has to be in what it prints.
try() {
    code=$1 text=$2
    shift 2
    said=$("$@" 2>&1)
    got=$?
    case $said in *"$text"*) found=yes ;; *) found=no ;; esac
    if [ "$got" = "$code" ] && [ $found = yes ]; then echo "ok      $got  $said"
    else echo "FAILED  $got instead of $code, or without \"$text\":  $said"; failed=1
    fi
}

# list EXIT-CODE TEXT LIST [VERSION...]
list() {
    code=$1 text=$2
    printf '%s' "$3" > "$work/list.json"
    shift 3
    try "$code" "$text" python3 -I "$here/versions.py" "$work/list.json" "$@"
}

a='{"version":"0.1.0","security":false}' b='{"version":"0.10.0","security":true}' c='{"version":"0.9.0","security":false}'
list 0 'is in order' "[$a]"
list 0 'is in order' "[$a]" 0.1.0
list 0 'is in order' "[$a,$b,$c]" 0.10.0 0.9.0 0.1.0
list 0 'is in order' '[{"version":"0.1.0","security":false,"note":"more fields do no harm"}]' 0.1.0
list 1 'twice' "[$a,$b,$a]" 0.10.0
list 1 '0.2.0 is not in the list' "[$a]" 0.2.0
list 1 'the list already names 0.10.0' "[$a,$b,$c]" 0.9.0
list 1 '0.0.9 is published, but not in the list' "[$a]" 0.1.0 0.0.9
list 1 'not three numbers' "[$a]" v0.1.0
list 1 'empty' '[]'
list 1 'not a list' "$a"
list 1 'not JSON' "[$a,]"
list 1 'not JSON' '[{"version":"0.1.0","security":false,"n":NaN}]'
list 1 'not JSON' "$(printf '\357\273\277')[$a]"
list 1 'entry 2' "[$a,\"0.2.0\"]"
for version in '"v0.1.0"' '"0.1"' '"0.1.0.0"' '"0.01.0"' '"0.1.0-rc1"' '"0.1.0\n"' '"0.1.٣"' '1' 'null'; do
    list 1 'entry 1' "[{\"version\":$version,\"security\":false}]"
done
list 1 'entry 1' '[{"security":false}]'
list 1 '"version" stands twice' '[{"version":"9.9.9","version":"0.1.0","security":false}]'
list 1 '"security" stands twice' '[{"version":"0.1.0","security":true,"security":false}]'
list 1 'entry 1' '[{"version":"0.1.0"}]'
for security in '"false"' 0 null; do list 1 'entry 1' "[{\"version\":\"0.1.0\",\"security\":$security}]"; done

# A made-up glibc with one function for each version, and files that ask for the versions we name.
asks() {
    : > "$work/libc.c" > "$work/libc.map" > "$work/asks.c"
    for version in "$@"; do
        name=f_$(echo "$version" | tr . _)
        echo "void $name(void) {}" >> "$work/libc.c"
        echo "GLIBC_$version { global: $name; };" >> "$work/libc.map"
        echo "void $name(void); void call_$name(void) { $name(); }" >> "$work/asks.c"
    done
    gcc -shared -fPIC -nostdlib -Wl,-soname,libc.so.6 -Wl,--version-script,"$work/libc.map" -o "$work/libc.so.6" "$work/libc.c"
    gcc -shared -fPIC -nostdlib -o "$work/asks" "$work/asks.c" "$work/libc.so.6"
}
glibc() {
    code=$1 text=$2
    shift 2
    asks "$@"
    try "$code" "$text" "$here/glibc.sh" "$work/asks"
}
glibc 0 'asks for glibc 2.29.' 2.4 2.29
glibc 1 'asks for glibc 2.30.' 2.30
# By number: as text, 2.4 comes after 2.29 and after 2.30.
glibc 0 'asks for glibc 2.4.' 2.4
glibc 1 'asks for glibc 2.30.' 2.4 2.30
glibc 1 'asks for glibc 2.100.' 2.29 2.100
glibc 1 'GLIBC_PRIVATE' 2.4 PRIVATE
glibc 1 'GLIBC_ABI_DT_RELR' 2.4 ABI_DT_RELR
echo 'int main(void) { return 0; }' > "$work/static.c"
gcc -static -o "$work/static" "$work/static.c"
echo 'no program' > "$work/text"
try 1 'could not read' "$here/glibc.sh" "$work/static"
try 1 'could not read' "$here/glibc.sh" "$work/text"
try 1 'could not read' "$here/glibc.sh" "$work/gone"

# A made-up program with parts of two packages, one of them with a file further down.
licences() {
    code=$1 text=$2
    printf -- '-r:%s\n' "$work/p/one.linux-x64/1.0/runtimes/lib/a.dll" "$work/p/one.linux-x64/1.0/b.dll" "$work/p/two/2.0/c.dll" obj/ours.dll > "$work/in.rsp"
    [ $# = 2 ] || printf -- '-r:%s\n' "$3" >> "$work/in.rsp"
    try "$code" "$text" sh -c 'cd "$1" && "$2" in.rsp' sh "$work" "$here/licences.sh"
}
mkdir -p "$work/p/one.linux-x64/1.0/runtimes/lib" "$work/p/two/2.0"
touch "$work/p/one.linux-x64/1.0/one.nuspec" "$work/p/two/2.0/two.nuspec"
echo 'our own text' > "$work/LICENSE"
echo 'the text of one' > "$work/p/one.linux-x64/1.0/LICENSE.TXT"
echo 'what is inside one' > "$work/p/one.linux-x64/1.0/THIRD-PARTY-NOTICES.TXT"
licences 1 'The package two has no file with its licence.'
echo 'the text of two' > "$work/p/two/2.0/license.md"
for text in 'our own text' 'one: LICENSE.TXT' 'the text of one' 'what is inside one' 'two: license.md' 'the text of two'; do licences 0 "$text"; done
licences 1 'names a file that is in no package' /made-up/d.dll

"$here/test-release.py" || failed=1
exit $failed
