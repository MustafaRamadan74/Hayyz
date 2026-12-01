ARG GDAL_RUNTIME=gdal_packages
FROM debian:trixie-slim@sha256:8aa5a7bf5a1955bddbe7d74fcdd0b91ab30e74362a8b73af672b0481b35b44a0 AS gdal_packages
RUN apt-get update && apt-get install -y --no-install-recommends python3-gdal && rm -rf /var/lib/apt/lists/*
FROM ${GDAL_RUNTIME}
WORKDIR /app
COPY reader.py cad.py ./
ENV HOME=/tmp PYTHONDONTWRITEBYTECODE=1 PROJ_NETWORK=OFF
USER 65534:65534
EXPOSE 8091
ENTRYPOINT ["python3", "/app/reader.py"]
