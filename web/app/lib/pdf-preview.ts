"use client";

import { useEffect, useState } from "react";

export async function readPdfPreview(source: string, signal?: AbortSignal): Promise<Blob> {
  const url = new URL(source, window.location.href);
  if (url.origin !== window.location.origin || !url.pathname.startsWith("/api/v1/")) {
    throw new Error("Expected a local document endpoint");
  }
  const response = await fetch(url, { credentials: "include", signal });
  if (!response.ok) throw new Error(`PDF request failed (${response.status})`);
  const bytes = await response.arrayBuffer();
  const signature = new TextDecoder().decode(bytes.slice(0, 5));
  if (signature !== "%PDF-") throw new Error("Invalid PDF signature");
  return new Blob([bytes], { type: "application/pdf" });
}

export function usePdfPreview(source: string | null) {
  const [state, setState] = useState<{ source: string; url?: string; failed?: boolean }>();
  useEffect(() => {
    if (!source) return;
    const controller = new AbortController();
    let objectUrl: string | undefined;
    void readPdfPreview(source, controller.signal).then(blob => {
      if (!controller.signal.aborted) {
        objectUrl = URL.createObjectURL(blob);
        setState({ source, url: objectUrl });
      }
    }).catch(() => {
      if (!controller.signal.aborted) setState({ source, failed: true });
    });
    return () => {
      controller.abort();
      if (objectUrl) URL.revokeObjectURL(objectUrl);
    };
  }, [source]);
  return state?.source === source ? state : undefined;
}
