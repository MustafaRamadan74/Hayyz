ARG GDAL_RUNTIME=gdal_packages
FROM debian:trixie-slim@sha256:8aa5a7bf5a1955bddbe7d74fcdd0b91ab30e74362a8b73af672b0481b35b44a0 AS libredwg_build
RUN sed -i 's|http://deb.debian.org|https://deb.debian.org|g' /etc/apt/sources.list.d/debian.sources \
    && apt-get update && apt-get install -y --no-install-recommends \
        ca-certificates curl xz-utils gcc make libc6-dev libpcre2-dev \
    && curl -fsSL https://github.com/LibreDWG/libredwg/releases/download/0.13.3/libredwg-0.13.3.tar.xz -o /tmp/libredwg.tar.xz \
    && mkdir -p /src/libredwg && tar -xf /tmp/libredwg.tar.xz -C /src/libredwg --strip-components=1 \
    && cd /src/libredwg && ./configure --disable-bindings --disable-shared --prefix=/usr/local CFLAGS="-O2" \
    && make -C src -j4 && make -C programs dwg2dxf \
    && ./libtool --mode=install install -m 755 programs/dwg2dxf /usr/local/bin/dwg2dxf \
    && strip /usr/local/bin/dwg2dxf && test -x /usr/local/bin/dwg2dxf

FROM debian:trixie-slim@sha256:8aa5a7bf5a1955bddbe7d74fcdd0b91ab30e74362a8b73af672b0481b35b44a0 AS gdal_packages
RUN sed -i 's|http://deb.debian.org|https://deb.debian.org|g' /etc/apt/sources.list.d/debian.sources \
    && apt-get update && apt-get install -y --no-install-recommends python3-gdal libpcre2-8-0 && rm -rf /var/lib/apt/lists/*
COPY --from=libredwg_build /usr/local/bin/dwg2dxf /usr/local/bin/dwg2dxf

FROM ${GDAL_RUNTIME}
WORKDIR /app
COPY reader.py cad.py ./
ENV HOME=/tmp PYTHONDONTWRITEBYTECODE=1 PROJ_NETWORK=OFF
USER 65534:65534
EXPOSE 8091
ENTRYPOINT ["python3", "/app/reader.py"]
