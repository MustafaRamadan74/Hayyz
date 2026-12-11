"""Start ACUD's loopback services and stop the instance if a child exits."""

import os
import signal
import subprocess
import time


def stop(_signal, _frame):
    raise SystemExit(0)


def run():
    api_settings = {
        name: value
        for name, value in os.environ.items()
        if name in (
            "ConnectionStrings__ACUD",
            "ACUD_MIGRATION_CONNECTION",
            "ACUD_DEMO_MIGRATION_CONNECTION",
            "ACUD_ALLOW_HOSTED_PROVISION",
            "ACUD_MAX_CAD_MB",
            "OPENROUTER_API_KEY",
        )
        or name.startswith(("ACUD__Storage__", "ACUD__Assistant__", "ACUD__OrEngine__"))
    }
    max_cad_mb = os.environ.get("ACUD_MAX_CAD_MB", "35")
    api_settings.update(
        DOTNET_ROOT="/usr/share/dotnet",
        DOTNET_GCConserveMemory="7",
        DOTNET_GCHighMemPercent="0x46",
        ASPNETCORE_ENVIRONMENT="HostedDemo",
        ASPNETCORE_URLS="http://127.0.0.1:8080",
        ACUD__TrustedProxyAddress="127.0.0.1",
        ACUD__KeyDirectory="/app/keys",
        ACUD__PdfOrigin="http://127.0.0.1:8090",
        ACUD__ShapefileOrigin="http://127.0.0.1:8091",
        ACUD__OrEngine__Origin="http://127.0.0.1:8092",
        ACUD__AttachmentMaxBytes=os.environ.get("ACUD__AttachmentMaxBytes", "52428800"),
        ACUD__MaxCadUploadMb=max_cad_mb,
    )
    services = [
        ("pdf", ["python3", "render.py"], {"ACUD_WORKER_HOST": "127.0.0.1", "ACUD_PDF_SLOTS": "1"}),
        ("shapes", ["python3", "reader.py"], {"ACUD_WORKER_HOST": "127.0.0.1", "PROJ_NETWORK": "OFF", "ACUD_MAX_CAD_MB": max_cad_mb}),
        ("or-engine", ["/opt/or-venv/bin/python", "-m", "uvicorn", "app:app", "--host", "127.0.0.1", "--port", "8092", "--workers", "1", "--no-access-log"], {"ACUD_OR_ISOLATE_SOLVES": "1", "PYTHONDONTWRITEBYTECODE": "1", "OMP_NUM_THREADS": "1", "OPENBLAS_NUM_THREADS": "1", "MALLOC_ARENA_MAX": "2"}),
        ("api", ["/usr/share/dotnet/dotnet", "ACUD.Api.dll"], api_settings),
        ("web", ["node", "--max-old-space-size=168", "server.js"], {
            "HOSTNAME": "0.0.0.0",
            "PORT": os.environ["PORT"],
            "ACUD_API_ORIGIN": "http://127.0.0.1:8080",
            "ACUD_PUBLIC_HTTPS": "1",
            "NODE_ENV": "production",
            "NEXT_TELEMETRY_DISABLED": "1",
        }),
    ]
    children = {}
    signal.signal(signal.SIGTERM, stop)
    signal.signal(signal.SIGINT, stop)
    try:
        for name, command, settings in services:
            account = "acud-or" if name == "or-engine" else f"acud-{name}"
            environment = dict(PATH=os.defpath + ":/usr/local/bin", HOME="/tmp", PYTHONDONTWRITEBYTECODE="1")
            environment.update(settings)
            children[name] = subprocess.Popen(
                command,
                cwd=f"/app/{name}",
                env=environment,
                user=account,
                group=account,
                extra_groups=[],
                start_new_session=True,
            )
        while True:
            for name, child in children.items():
                status = child.poll()
                if status is not None:
                    print(f"ACUD {name} stopped with exit status {status}.", flush=True)
                    return 1
            time.sleep(0.25)
    finally:
        # Include descendants such as Chromium when stopping a worker.
        for child in children.values():
            try:
                os.killpg(child.pid, signal.SIGTERM)
            except ProcessLookupError:
                pass
        deadline = time.monotonic() + 5
        for child in children.values():
            try:
                child.wait(timeout=max(0, deadline - time.monotonic()))
            except subprocess.TimeoutExpired:
                os.killpg(child.pid, signal.SIGKILL)
                child.wait()


if __name__ == "__main__":
    raise SystemExit(run())
