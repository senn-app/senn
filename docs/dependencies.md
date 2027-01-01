# Dependencies

**What it runs on.** Linux with glibc 2.29 or newer, on x64 or 64-bit ARM. That is Ubuntu from 20.04 on and Debian from 11 on. A file that you build yourself needs the glibc of the machine you built it on. Whole check-ups ran on servers with Ubuntu 22.04 and 24.04, Debian 12 and 13, and Ubuntu 24.04 on 64-bit ARM. It does not run on Alpine, which has another C library.

**At run time: none.** The program uses the .NET base class library and nothing else. The parts of .NET that it needs are in the file, and [their licences](LICENSES.txt) come with every release as `LICENSES.txt`. [The page](#the-page) that `senn view --html` prints is in the file too.

One plugin works with a program that you put there yourself: [`known-holes`](known-holes.md) with [Trivy](https://github.com/aquasecurity/trivy) (Apache-2.0). Without it, only that plugin does nothing.

**OpenSSL (`libssl`) is used when it is there and works.** .NET speaks TLS through it. Without it Senn cannot read when certificates end, and cannot ask a second opinion at an `https` address, or getsenn.dev for a newer version. When there was something to ask, the full note says that it is missing. Everything else works, apart from a second opinion [with Claude Code](second-opinion.md#turn-it-on).

We ask `libssl` for two of the functions that .NET needs. When it lacks one of them, it counts as not there, and Senn runs on. When it has both and lacks another one, or when its file is cut off, Senn still ends in the middle.

For tests only, pinned in `Directory.Packages.props`:

| Package | Why | Licence |
|---|---|---|
| `xunit.v3.mtp-off` | The test framework | Apache-2.0 |
| `xunit.runner.visualstudio` | Lets `dotnet test` run it | Apache-2.0 |
| `Microsoft.NET.Test.Sdk` | The test host | MIT |
| `JsonSchema.Net` 8.0.5 | Checks records against `schema/record.v0.schema.json` | MIT |

`JsonSchema.Net` stays on 8.0.5. From 9.0 on the package comes with a maintenance fee agreement.

To lay out the C# code, pinned in `.config/dotnet-tools.json`: `CSharpier` 1.4.2 (MIT). It is no part of the program.

## The page

The page for your own server, `portal/built/own-server.html`, is part of the program: `senn view --html` prints it. It is one file that loads nothing. One package is in it, `svelte`. The licences of Svelte and of the fonts are in it too.

For the page only, pinned in `portal/package-lock.json`:

| Package | Why | In the page | Licence |
|---|---|---|---|
| `svelte` | Draws the page, and draws it anew after a tap | yes | MIT |
| `esbuild` | Puts the scripts, the style and the fonts into one file | no | MIT |
| `typescript` | Checks the types | no | Apache-2.0 |
| `svelte-check` | Checks the types in the Svelte files | no | MIT |
| `@types/node` | The types of Node, for the build and the tests | no | MIT |
| `playwright` | Opens the page in Chromium, Firefox and WebKit, for the tests | no | Apache-2.0 |
| `axe-core` | Checks the page for accessibility, for the tests | no | MPL-2.0 |

None of them may run a script when it is installed: `ignore-scripts=true` stands in `portal/.npmrc`, and the workflow calls `npm ci --ignore-scripts`. The browsers for the tests come from Playwright, in the test job only.

Two typefaces are in the page: Atkinson Hyperlegible Next and Atkinson Hyperlegible Mono. Both are under the SIL Open Font License 1.1, and its text is beside them in `portal/fonts/`. A third one, Excalifont, is only in the sketch `portal/sketches/map.svg`. It is under the same licence, in `portal/sketches/excalifont-LICENSE.txt`.

Any other package needs a line here that says why.
