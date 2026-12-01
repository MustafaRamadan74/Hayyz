
"use client";

import { usePreferences } from "../preferences";
import { dateLabel, OfficeValue } from "../office/presentation";
import { reviewCopy } from "./copy";
import { idLabel, type ReviewRecord } from "./model";

export function RequestHistory({ request, openPrevious }: {
  request: Pick<ReviewRecord, "status" | "createdAt" | "submittedAt" | "decidedAt" | "decisionReason" | "supersedesRequestId">;
  openPrevious: (id: string) => void;
}) {
  const { locale } = usePreferences();
  const labels = reviewCopy(locale);
  const events = [[labels.created, request.createdAt], [labels.sent, request.submittedAt], [labels.decided, request.decidedAt]];
  return <section className="review-history" aria-label={labels.history}>
    <h3>{labels.history}</h3>
    <ol>{events.map(([label, date]) => date && <li key={label}><span>{label}</span>
      <time dateTime={date}>{dateLabel(date, locale, true)}</time></li>)}</ol>
    {request.decisionReason && <p className="review-reason"><strong>{labels.reason}</strong><OfficeValue value={request.decisionReason} /></p>}
    {request.supersedesRequestId && <button type="button" className="ui-button secondary"
      onClick={() => openPrevious(request.supersedesRequestId!)}>{labels.prior} <bdi dir="ltr">{idLabel(request.supersedesRequestId)}</bdi></button>}
  </section>;
}
