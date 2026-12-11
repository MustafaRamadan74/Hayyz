FROM debian:trixie-slim@sha256:8aa5a7bf5a1955bddbe7d74fcdd0b91ab30e74362a8b73af672b0481b35b44a0
RUN apt-get update && apt-get install -y --no-install-recommends python3 python3-pypdf chromium-headless-shell fonts-noto-core && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY render.py ./
ENV HOME=/tmp PYTHONDONTWRITEBYTECODE=1
USER 65534:65534
EXPOSE 8090
ENTRYPOINT ["python3", "/app/render.py"]
