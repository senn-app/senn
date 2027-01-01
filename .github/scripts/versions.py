"""Reads versions.json as strictly as getsenn.dev does, which refuses the whole file for one wrong entry.

python3 -I .github/scripts/versions.py versions.json [VERSION [PUBLISHED...]]

With VERSION, that one has to be in the list, and be the newest in it: whoever asks is told the newest.
With PUBLISHED, every version that is out already has to be in the list too.
"""
import json
import re
import sys


def stop(why):
    sys.exit("versions.json: " + why)


def no_number(name):
    raise ValueError(name + " is no JSON")


def no_twins(pairs):
    names = [name for name, _ in pairs]
    for name in names:
        if names.count(name) > 1:
            stop(f'"{name}" stands twice in one entry.')
    return dict(pairs)


def three(version):
    fits = isinstance(version, str) and re.fullmatch(r"(0|[1-9][0-9]*)(\.(0|[1-9][0-9]*)){2}", version)
    return [int(n) for n in version.split(".")] if fits else None


path, *wanted = sys.argv[1:]
try:
    with open(path, encoding="utf-8") as file:
        entries = json.loads(file.read(), parse_constant=no_number, object_pairs_hook=no_twins)
except ValueError as error:
    stop(f"this is not JSON: {error}")
if not isinstance(entries, list):
    stop("this is not a list.")
if not entries:
    stop("the list is empty.")

versions = []
for number, entry in enumerate(entries, 1):
    if not isinstance(entry, dict) or not three(entry.get("version")) or not isinstance(entry.get("security"), bool):
        stop(f'entry {number} is not like {{"version":"0.1.0","security":false}}: {json.dumps(entry)}')
    if entry["version"] in versions:
        stop(f'{entry["version"]} stands in the list twice.')
    versions.append(entry["version"])

if wanted:
    version, *published = wanted
    if not three(version):
        stop(f'"{version}" is not three numbers without a "v".')
    if version not in versions:
        stop(f"{version} is not in the list. Add it in a pull request, with a yes or no for security.")
    newest = max(versions, key=three)
    if newest != version:
        stop(f"this would release {version}, but the list already names {newest}.")
    for old in published:
        if old not in versions:
            stop(f"{old} is published, but not in the list.")
print(f"versions.json is in order: {', '.join(versions)}")
