"use client";

import { textDirection, type Locale } from "../lib/workspace";
import type { OfficeCopy } from "./copy";

export function OfficeValue({ value }: { value: unknown }) {
  const text = value === null || value === undefined ? "—" : typeof value === "object" ? JSON.stringify(value) : String(value);
  return <bdi dir={textDirection(text)}>{text}</bdi>;
}

export function dateLabel(date: string, locale: Locale, includeTime = false) {
  return new Intl.DateTimeFormat(locale, {
    dateStyle: "medium", timeStyle: includeTime ? "short" : undefined, timeZone: "Africa/Cairo",
  }).format(new Date(date));
}

export function OfficePager({ page, canNext, labels, change }: {
  page: number; canNext: boolean; labels: OfficeCopy; change: (page: number) => void;
}) {
  if (!canNext && page === 1) return null;
  return <div className="office-pagination">
    <button type="button" className="ui-button secondary" disabled={page <= 1} onClick={() => change(page - 1)}>{labels.previous}</button>
    <bdi dir="ltr">{page}</bdi>
    <button type="button" className="ui-button secondary" disabled={!canNext} onClick={() => change(page + 1)}>{labels.next}</button>
  </div>;
}

export function ReadNotice({ pending, error, retry, labels }: {
  pending: boolean; error: boolean | undefined; retry: () => void; labels: OfficeCopy;
}) {
  if (pending) return <p role="status" className="office-note">{labels.loading}</p>;
  return error ? <div role="alert" className="office-note">{labels.loadError}
    <button type="button" className="ui-button secondary" onClick={retry}>{labels.retry}</button></div> : null;
}
