ARG GDAL_RUNTIME=gdal_packages
FROM debian:trixie-slim@sha256:8aa5a7bf5a1955bddbe7d74fcdd0b91ab30e74362a8b73af672b0481b35b44a0 AS libredwg_build
RUN apt-get update && apt-get install -y --no-install-recommends \
        ca-certificates curl xz-utils gcc make libc6-dev pkg-config \
    && curl -fsSL --retry 3 https://github.com/LibreDWG/libredwg/releases/download/0.15/libredwg-0.15.tar.xz -o /tmp/libredwg.tar.xz \
    && echo "fa24ad4798fcb68ac3432bc6658f037a58d094bde764fa2ca32d86a25266b48d  /tmp/libredwg.tar.xz" | sha256sum -c - \
    && mkdir -p /src/libredwg && tar -xf /tmp/libredwg.tar.xz -C /src/libredwg --strip-components=1 \
    && cd /src/libredwg && ./configure --disable-bindings --disable-python --disable-docs --disable-shared --disable-write --disable-json --disable-werror --disable-Werror --prefix=/usr/local \
        CFLAGS="-O1 -Wno-error=incompatible-pointer-types -Wno-error=calloc-transposed-args" \
    && make -C src -j1 && make -C programs dwg2dxf \
    && ./libtool --mode=install install -m 755 programs/dwg2dxf /usr/local/bin/ \
    && strip /usr/local/bin/dwg2dxf && /usr/local/bin/dwg2dxf --version

FROM debian:trixie-slim@sha256:8aa5a7bf5a1955bddbe7d74fcdd0b91ab30e74362a8b73af672b0481b35b44a0 AS gdal_packages
RUN apt-get update && apt-get install -y --no-install-recommends python3-gdal python3-pypdf python3-docx python3-openpyxl python3-xlrd libarchive-tools unar && rm -rf /var/lib/apt/lists/*
COPY --from=libredwg_build /usr/local/bin/dwg2dxf /usr/local/bin/dwg2dxf

FROM ${GDAL_RUNTIME}
WORKDIR /app
COPY reader.py cad.py document_reader.py ./
ENV HOME=/tmp PYTHONDONTWRITEBYTECODE=1 PROJ_NETWORK=OFF
USER 65534:65534
EXPOSE 8091
ENTRYPOINT ["python3", "/app/reader.py"]
