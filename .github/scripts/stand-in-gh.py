#!/usr/bin/env python3
"""Stands in for "gh api" in test-release.py. GitHub is a file here, $STATE, and nothing goes over a network.

It writes down what may never happen: what a release held in the moment it was published, and every change to a published one.
"on" in the state names a call, such as "POST versions.json", and what happens then:
  fail   nothing is done, and it says so
  lost   it is done, but the answer gets lost
  short  the file arrives without its last byte
  move   somebody moves the tag just before
  swap   the arm64 file on our side becomes another one
"""
import hashlib
import json
import os
import subprocess
import sys

with open(os.environ["STATE"]) as file:
    state = json.load(file)
method = query = source = url = None
fields = {}
args = iter(sys.argv[1:])
assert next(args) == "api"
for arg in args:
    if arg in ("--paginate", "--silent"):
        pass
    elif arg == "--method":
        method = next(args)
    elif arg == "--jq":
        query = next(args)
    elif arg == "-H":
        next(args)
    elif arg == "--input":
        source = next(args)
    elif arg in ("-f", "-F"):
        name, value = next(args).split("=", 1)
        fields[name] = {"true": True, "false": False}.get(value, value) if arg == "-F" else value
    elif url is None and not arg.startswith("-"):
        url = arg
    else:
        sys.exit("The stand-in for gh does not know " + arg)
method = method or ("POST" if fields or source else "GET")
path = url.split("?")[0].split("repos/o/r/")[1].split("/")
call = " ".join([method, url.split("name=")[1] if "name=" in url else "publish" if method == "PATCH" and fields.get("draft") is False else path[-1]])
happens = state["on"].pop(call, None)


def end(why=None):
    with open(os.environ["STATE"], "w") as file:
        json.dump(state, file)
    if why:
        sys.exit("gh: " + why)


def release(number):
    return next((r for r in state["releases"] if r["id"] == int(number)), None) or end("Not Found (HTTP 404)")


def new_id():
    state["next"] += 1
    return state["next"]


def published(found):
    state["published"].append({a["name"]: a["digest"] for a in found["assets"]})
    if fields.get("make_latest") == "true" and not state["other_latest"]:
        state["latest"] = found["tag_name"]


if happens == "fail":
    end("made-up failure (HTTP 502)")
if happens == "move":
    state["tag"] = "f" * 40
if happens == "swap":
    with open("senn-linux-arm64", "w") as file:
        file.write("another file")

answer = {}
if path[0] == "commits":
    if path[1:] != ["tags", state["name"]] or not state["tag"]:
        end("No commit found (HTTP 422)")
    answer = {"sha": state["tag"]}
elif method == "GET" and path == ["releases"]:
    answer = state["releases"]
elif method == "GET" and path == ["releases", "latest"]:
    answer = {"tag_name": state["latest"]} if state["latest"] else end("Not Found (HTTP 404)")
elif method == "POST" and path == ["releases"]:
    # As at GitHub, it is published at once unless somebody says draft.
    answer = {"draft": False, **fields, "id": new_id(), "assets": []}
    state["releases"].append(answer)
    if not answer["draft"]:
        published(answer)
elif method == "GET" and path[-1] == "assets":
    answer = release(path[1])["assets"]
elif method == "POST" and path[-1] == "assets" and url.startswith("https://uploads.github.com/"):
    found = release(path[1])
    name = url.split("name=")[1]
    if not found["draft"]:
        state["touched"].append("upload of " + name)
    if any(a["name"] == name for a in found["assets"]):
        end("already_exists (HTTP 422)")
    with open(source, "rb") as file:
        data = file.read()
    data = data[:-1] if happens == "short" else data
    answer = {"id": new_id(), "name": name, "state": "uploaded", "digest": "sha256:" + hashlib.sha256(data).hexdigest()}
    found["assets"].append(answer)
elif method == "DELETE" and path[1] == "assets":
    found = next((r for r in state["releases"] if any(a["id"] == int(path[2]) for a in r["assets"])), None) or end("Not Found (HTTP 404)")
    if not found["draft"]:
        state["touched"].append("delete of a file")
    found["assets"] = [a for a in found["assets"] if a["id"] != int(path[2])]
elif method == "PATCH" and len(path) == 2:
    answer = release(path[1])
    was = answer["draft"]
    if not was:
        state["touched"].append("change of the release")
    answer.update(fields)
    if was and not answer["draft"]:
        published(answer)
else:
    end(f"The stand-in for gh does not know {method} {url}")

end("made-up failure, after it was done (HTTP 504)" if happens == "lost" else None)
if query:
    sys.exit(subprocess.run(["jq", "-r", query], input=json.dumps(answer), text=True).returncode)
