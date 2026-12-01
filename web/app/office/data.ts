"use client";

import { useEffect, useState } from "react";

export async function readOffice<T>(path: string, signal?: AbortSignal): Promise<T> {
  const response = await fetch("/api/v1/" + path, { signal, cache: "no-store" });
  if (!response.ok) throw new Error("Request failed");
  return response.json() as Promise<T>;
}

type ReadState<T> = { path: string; revision: number; epoch: string; data?: T; error?: true };

export function useOfficeRead<T>(path: string | null, epoch = "") {
  const [revision, setRevision] = useState(0);
  const [result, setResult] = useState<ReadState<T> | null>(null);
  useEffect(() => {
    if (!path) return;
    const controller = new AbortController();
    readOffice<T>(path, controller.signal)
      .then(data => { if (!controller.signal.aborted) setResult({ path, revision, epoch, data }); })
      .catch(() => { if (!controller.signal.aborted) setResult({ path, revision, epoch, error: true }); });
    return () => controller.abort();
  }, [path, revision, epoch]);
  const current = result?.path === path && result.revision === revision && result.epoch === epoch ? result : null;
  return { data: current?.data, error: current?.error, pending: path !== null && !current,
    retry: () => setRevision(value => value + 1) };
}
