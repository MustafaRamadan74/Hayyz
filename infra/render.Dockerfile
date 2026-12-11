FROM mcr.microsoft.com/dotnet/sdk:11.0.100 AS api-build
WORKDIR /source
COPY global.json Directory.Build.props ./
COPY src ./src
RUN dotnet restore src/ACUD.Api/ACUD.Api.csproj --locked-mode \
    && dotnet publish src/ACUD.Api/ACUD.Api.csproj -c Release --no-restore -m:1 /p:UseSharedCompilation=false -o /out

FROM node:26.13.1-bookworm-slim AS web-build
WORKDIR /source
ENV NEXT_TELEMETRY_DISABLED=1
COPY web/package.json web/package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY web/ ./
RUN npm run build
RUN node -p 'require("node:tls").rootCertificates.join("\n")' > /build-trust.pem

FROM debian:trixie-slim@sha256:8aa5a7bf5a1955bddbe7d74fcdd0b91ab30e74362a8b73af672b0481b35b44a0 AS libredwg-build
COPY --from=web-build /build-trust.pem /etc/ssl/certs/build-trust.pem
RUN sed -i 's|http://deb.debian.org|https://deb.debian.org|g' /etc/apt/sources.list.d/debian.sources \
    && apt-get -o Acquire::https::CaInfo=/etc/ssl/certs/build-trust.pem -o Acquire::Retries=3 update \
    && apt-get -o Acquire::https::CaInfo=/etc/ssl/certs/build-trust.pem -o Acquire::Retries=3 install -y --no-install-recommends \
        ca-certificates curl xz-utils gcc make libc6-dev pkg-config \
    && curl -fsSL --retry 3 https://github.com/LibreDWG/libredwg/releases/download/0.15/libredwg-0.15.tar.xz -o /tmp/libredwg.tar.xz \
    && echo "fa24ad4798fcb68ac3432bc6658f037a58d094bde764fa2ca32d86a25266b48d  /tmp/libredwg.tar.xz" | sha256sum -c - \
    && mkdir -p /src/libredwg && tar -xf /tmp/libredwg.tar.xz -C /src/libredwg --strip-components=1
RUN cd /src/libredwg && ./configure --disable-bindings --disable-python --disable-docs --disable-shared --disable-write --disable-json --disable-werror --disable-Werror --prefix=/usr/local \
        CFLAGS="-O1 -Wno-error=incompatible-pointer-types -Wno-error=calloc-transposed-args" \
    && make -C src -j1 && make -C programs dwg2dxf \
    && ./libtool --mode=install install -m 755 programs/dwg2dxf /usr/local/bin/ \
    && strip /usr/local/bin/dwg2dxf && /usr/local/bin/dwg2dxf --version

FROM debian:trixie-slim@sha256:8aa5a7bf5a1955bddbe7d74fcdd0b91ab30e74362a8b73af672b0481b35b44a0 AS or-build
COPY --from=web-build /build-trust.pem /etc/ssl/certs/build-trust.pem
COPY infra/or-engine/requirements.txt /tmp/requirements.txt
RUN sed -i 's|http://deb.debian.org|https://deb.debian.org|g' /etc/apt/sources.list.d/debian.sources \
    && apt-get -o Acquire::https::CaInfo=/etc/ssl/certs/build-trust.pem -o Acquire::Retries=3 update \
    && apt-get -o Acquire::https::CaInfo=/etc/ssl/certs/build-trust.pem -o Acquire::Retries=3 install -y --no-install-recommends \
        ca-certificates python3 python3-venv python3-pip \
    && rm -rf /var/lib/apt/lists/* \
    && python3 -m venv /opt/or-venv \
    && /opt/or-venv/bin/pip install --no-cache-dir --cert /etc/ssl/certs/ca-certificates.crt -r /tmp/requirements.txt \
    && /opt/or-venv/bin/python -c "from ortools.linear_solver import pywraplp; assert pywraplp.Solver.CreateSolver('HIGHS') is not None"

FROM mcr.microsoft.com/dotnet/aspnet:11.0.1 AS dotnet-runtime

FROM debian:trixie-slim@sha256:8aa5a7bf5a1955bddbe7d74fcdd0b91ab30e74362a8b73af672b0481b35b44a0
COPY --from=web-build /build-trust.pem /etc/ssl/certs/build-trust.pem
RUN sed -i 's|http://deb.debian.org|https://deb.debian.org|g' /etc/apt/sources.list.d/debian.sources \
    && apt-get -o Acquire::https::CaInfo=/etc/ssl/certs/build-trust.pem -o Acquire::Retries=3 update \
    && apt-get -o Acquire::https::CaInfo=/etc/ssl/certs/build-trust.pem -o Acquire::Retries=3 install -y --no-install-recommends ca-certificates chromium-headless-shell fonts-noto-core libarchive-tools libgomp1 libicu76 libssl3t64 python3 python3-gdal python3-pypdf tini tzdata unar \
    && rm -rf /var/lib/apt/lists/* \
    && for account in api web pdf shapes or; do useradd --system --user-group --no-create-home "acud-$account"; done \
    && install -d -o acud-api -g acud-api -m 700 /app/keys

COPY --from=dotnet-runtime /usr/share/dotnet /usr/share/dotnet
COPY --from=web-build /usr/local/bin/node /usr/local/bin/node
COPY --from=libredwg-build /usr/local/bin/dwg2dxf /usr/local/bin/dwg2dxf
COPY --from=or-build /opt/or-venv /opt/or-venv
COPY --from=api-build /out /app/api
COPY --from=web-build /source/.next/standalone /app/web
COPY --from=web-build /source/.next/static /app/web/.next/static
COPY --from=web-build /source/public /app/web/public
COPY infra/pdf/render.py /app/pdf/render.py
COPY infra/shapefile/reader.py infra/shapefile/cad.py /app/shapes/
COPY infra/or-engine /app/or-engine
COPY infra/run-render.py /app/run-render.py

ENV PORT=10000 DOTNET_ROOT=/usr/share/dotnet NODE_ENV=production NEXT_TELEMETRY_DISABLED=1
EXPOSE 10000
ENTRYPOINT ["/usr/bin/tini", "--", "/usr/bin/python3", "/app/run-render.py"]
