#!/usr/bin/env python3
"""Tries release.sh with a stand-in for GitHub. Needs bash and jq. test.sh starts it.

What a release holds stands here a second time, on purpose: a file that release.sh forgets has to be missed here.
"""
import hashlib
import json
import os
import shutil
import subprocess
import sys
import tempfile
from concurrent.futures import ThreadPoolExecutor

HERE = os.path.dirname(os.path.realpath(__file__))
TAG, COMMIT = "v0.2.0", "c0ffee" + "0" * 34
LIST = b'[{"version":"0.2.0","security":false},{"version":"0.1.0","security":false}]\n'
X64, ARM64, LICENCES = b"the x64 file", b"the arm64 file", b"the licences\n"


def sha(data):
    return hashlib.sha256(data).hexdigest()


SUMS = f"{sha(X64)}  senn-linux-x64\n{sha(ARM64)}  senn-linux-arm64\n"
WHOLE = {name: "sha256:" + sha(data) for name, data in {
    "senn-linux-x64": X64, "senn-linux-arm64": ARM64, "LICENSES.txt": LICENCES,
    "SHA256SUMS": f"{SUMS}{sha(LICENCES)}  LICENSES.txt\n".encode(), "versions.json": LIST}.items()}


class Place:
    """A checkout of the tag, the two built files, and a GitHub with 0.1.0 published."""

    def __init__(self, work):
        self.work = work
        self.sums = SUMS
        self.state = {
            "name": TAG, "tag": COMMIT, "next": 10, "latest": "v0.1.0", "other_latest": False, "on": {}, "published": [], "touched": [],
            "releases": [{"id": 1, "tag_name": "v0.1.0", "draft": False, "assets": [{"id": 2, "name": "senn-linux-x64", "digest": "old", "state": "uploaded"}]}]}
        os.mkdir(work + "/bin")
        shutil.copy(HERE + "/stand-in-gh.py", work + "/bin/gh")
        for name, text in {"git": f"echo {COMMIT}", "sleep": ":"}.items():
            with open(f"{work}/bin/{name}", "w") as file:
                file.write(f"#!/bin/sh\n{text}\n")
        for name in "gh", "git", "sleep":
            os.chmod(f"{work}/bin/{name}", 0o755)
        self.write("versions.json", LIST)
        os.mkdir(work + "/docs")
        self.write("docs/LICENSES.txt", LICENCES)

    def write(self, name, data):
        with open(f"{self.work}/{name}", "wb") as file:
            file.write(data)

    def run(self, what="make", x64=X64, arm64=ARM64):
        """Runs release.sh as a new job does, with a new folder. True when it ended with 0."""
        shutil.rmtree(self.work + "/files", ignore_errors=True)
        os.mkdir(self.work + "/files")
        self.write("files/senn-linux-x64", x64)
        self.write("files/senn-linux-arm64", arm64)
        self.write("state.json", json.dumps(self.state).encode())
        env = {"PATH": f"{self.work}/bin:{os.environ['PATH']}", "STATE": self.work + "/state.json", "GITHUB_REPOSITORY": "o/r", "SUMS": self.sums}
        ran = subprocess.run([HERE + "/release.sh", what, TAG] + (["files"] if what == "make" else []), cwd=self.work, env=env,
                             stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)
        self.said = ran.stdout
        with open(self.work + "/state.json") as file:
            self.state = json.load(file)
        for held in self.state["published"]:
            assert held == WHOLE, f"published with {sorted(held)}, or with other bytes"
        assert not self.state["touched"], f"a published release was touched: {self.state['touched']}"
        return ran.returncode == 0

    def ours(self):
        return [r for r in self.state["releases"] if r["tag_name"] == TAG]

    def is_out(self):
        """Published once, whole, and the latest."""
        assert len(self.state["published"]) == 1, "not published"
        assert [r["draft"] for r in self.ours()] == [False]
        assert self.state["latest"] == TAG, "not the latest"

    def stops(self, text, **files):
        """Ends red with this text, and nothing of ours is out."""
        assert not self.run(**files), "it did not stop"
        assert text in self.said, f"it did not say: {text}"
        assert not self.state["published"], "it published"


def a_normal_run_publishes_the_five_files(p):
    assert p.run()
    p.is_out()


def the_check_alone_changes_nothing(p):
    before = json.dumps(p.state)
    assert p.run("check")
    assert json.dumps(p.state) == before


def broken_off(call, how):
    def case(p):
        p.state["on"] = {call: how}
        assert not p.run(), "it did not stop"
        assert call not in p.state["on"], "this call was never made"
        out = bool(p.state["published"])
        assert out == (call == "PATCH publish" and how == "lost")
        # The next run finishes the draft, or says that it is out already.
        assert p.run() != out
        assert not out or "is published already" in p.said
        p.is_out()
    case.__name__ = f"broken_off_at_{call}_{how}_and_the_next_run_ends_it"
    return case


def a_draft_with_other_files_is_emptied_first(p):
    p.state["releases"].append({"id": 5, "tag_name": TAG, "draft": True, "assets": [
        {"id": 6, "name": "stray.txt", "digest": "x", "state": "uploaded"}, {"id": 7, "name": "senn-linux-x64", "digest": "x", "state": "starter"}]})
    assert p.run()
    p.is_out()


def two_drafts_stop_it(p):
    p.state["releases"] += [{"id": n, "tag_name": TAG, "draft": True, "assets": []} for n in (5, 6)]
    p.stops("There are 2 drafts")


def a_published_release_is_not_touched(p):
    p.state["releases"].append({"id": 5, "tag_name": TAG, "draft": False, "assets": []})
    for what in "check", "make":
        before = json.dumps(p.state["releases"])
        assert not p.run(what), "it did not stop"
        assert "is published already" in p.said
        assert json.dumps(p.state["releases"]) == before


def a_moved_tag_stops_it(p):
    p.state["tag"] = "f" * 40
    p.stops("points to")
    assert not p.ours()


def a_tag_that_is_gone_stops_it(p):
    p.state["tag"] = None
    p.stops("not there any more")


def a_tag_that_moves_while_we_upload_stops_it(p):
    p.state["on"] = {"POST versions.json": "move"}
    p.stops("points to")


def a_tag_that_moves_while_we_publish_ends_red_and_says_so(p):
    p.state["on"] = {"PATCH publish": "move"}
    assert not p.run(), "it ended green"
    assert "points to" in p.said and "is published" in p.said


def a_file_that_arrives_a_byte_short_stops_it(p):
    p.state["on"] = {"POST senn-linux-arm64": "short"}
    p.stops("not whole")


def a_file_that_changes_on_our_side_before_the_upload_stops_it(p):
    p.state["on"] = {"POST releases": "swap"}
    p.stops("not whole")


def a_published_version_that_is_not_in_the_list_stops_it(p):
    p.state["releases"][0]["tag_name"] = "v0.1.1"
    p.stops("0.1.1 is published, but not in the list")


def a_look_that_goes_wrong_stops_it(p):
    p.state["on"] = {"GET releases": "fail"}
    p.stops("made-up failure")
    # Also when only our own reading of the answer fails.
    p.write("bin/awk", b"#!/bin/sh\nexit 3\n")
    os.chmod(p.work + "/bin/awk", 0o755)
    p.stops("")
    assert not p.ours()


def an_empty_file_stops_it(p):
    p.stops("not the files that were built", arm64=b"")


def a_release_without_the_licences_stops_it(p):
    os.remove(p.work + "/docs/LICENSES.txt")
    p.stops("LICENSES.txt")
    assert not p.ours()


def the_same_file_under_both_names_stops_it(p):
    p.stops("not the files that were built", arm64=X64)


def sums_that_are_not_two_stop_it(p):
    one, two = SUMS.splitlines(keepends=True)
    for sums in "", one, two, two + one, SUMS + two, "  senn-linux-x64\n  senn-linux-arm64\n", SUMS.replace("arm64", "x64"):
        p.sums = sums
        p.stops("The sums of the build")
        assert not p.ours()


def another_latest_ends_red(p):
    p.state["other_latest"] = True
    assert not p.run(), "it ended green"
    assert "as the latest" in p.said


CASES = [a_normal_run_publishes_the_five_files, the_check_alone_changes_nothing, a_draft_with_other_files_is_emptied_first, two_drafts_stop_it,
         a_published_release_is_not_touched, a_moved_tag_stops_it, a_tag_that_is_gone_stops_it, a_tag_that_moves_while_we_upload_stops_it,
         a_tag_that_moves_while_we_publish_ends_red_and_says_so, a_file_that_arrives_a_byte_short_stops_it,
         a_file_that_changes_on_our_side_before_the_upload_stops_it, a_published_version_that_is_not_in_the_list_stops_it,
         a_look_that_goes_wrong_stops_it, an_empty_file_stops_it, a_release_without_the_licences_stops_it,
         the_same_file_under_both_names_stops_it, sums_that_are_not_two_stop_it, another_latest_ends_red]
CASES += [broken_off(call, how) for how in ("fail", "lost") for call in ["POST releases", *("POST " + name for name in WHOLE), "PATCH publish"]]


def tried(case):
    name = case.__name__.replace("_", " ")
    with tempfile.TemporaryDirectory() as work:
        place = Place(work)
        try:
            case(place)
        except AssertionError as error:
            said = getattr(place, "said", "").strip().replace("\n", "\n        ")
            return f"FAILED  {name}: {error}\n        {said}"
    return f"ok      {name}"


with ThreadPoolExecutor(4) as pool:
    results = list(pool.map(tried, CASES))
print("\n".join(results))
sys.exit(any(r.startswith("FAILED") for r in results))
