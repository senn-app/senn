# The old system the files are built in, so that they start on Debian 11 and Ubuntu 20.04 too.
# Pinned by its digest, for x64 and arm64 alike. A newer one makes files that ask for a newer glibc: see ../scripts/glibc.sh.
FROM ubuntu:20.04@sha256:8feb4d8ca5354def3d8fce243717141ce31e2c428701f6682bd2fafe15388214 AS plain

FROM plain
# python3 is for tests/built/without-libssl.sh.
RUN apt-get update -qq && DEBIAN_FRONTEND=noninteractive apt-get install -y -qq --no-install-recommends \
    binutils ca-certificates clang gcc libc6-dev libssl1.1 python3 zlib1g-dev > /dev/null
# The test without libssl needs a home folder, and no root. The files in /src stay the caller's.
ARG UID=1000
RUN useradd --create-home --uid "$UID" builder
USER builder
WORKDIR /src
# The .NET SDK is not in the image. Who builds brings it along, as /dotnet.
ENV DOTNET_ROOT=/dotnet PATH=/dotnet:/usr/local/bin:/usr/bin:/bin:/usr/sbin:/sbin \
    DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1 DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
CMD ["sleep", "infinity"]
