"use client";

import { useState, type FormEvent } from "react";
import { sessionPost } from "./lib/session-client";
import { useOfficeRead } from "./office/data";
import { usePreferences } from "./preferences";

type Assignment = {
  ticketId: string; ticketNumber: number; layerId: string; revision: number; assignedTo: string | null;
  eligibleEditors: { id: string; name: string }[];
};

export default function TaskAssignment() {
  const { locale } = usePreferences();
  const ar = locale === "ar";
  const queue = useOfficeRead<Assignment[]>("tickets/assignment-queue");
  const [busy, setBusy] = useState<string>();
  const [notice, setNotice] = useState("");

  async function assign(event: FormEvent<HTMLFormElement>, ticket: Assignment) {
    event.preventDefault();
    const values = new FormData(event.currentTarget);
    setBusy(ticket.ticketId);
    try {
      const response = await sessionPost("tickets/" + ticket.ticketId + "/assignment", {
        revision: ticket.revision,
        editorId: values.get("editorId") || null,
        reason: values.get("reason"),
      });
      setNotice(response.ok ? (ar ? "تم حفظ الإسناد." : "Assignment saved.")
        : (ar ? "الإسناد اتغيّر أو المحرر غير مخوّل." : "The assignment changed or the editor is no longer eligible."));
      queue.retry();
    } catch {
      setNotice(ar ? "تعذّر حفظ الإسناد." : "Could not save the assignment.");
    } finally {
      setBusy(undefined);
    }
  }

  return <section className="office-panel">
    <h2>{ar ? "إسناد مهام التحرير" : "Editing task assignment"}</h2>
    <p role="status">{notice}</p>
    {queue.data?.length === 0 && <p>{ar ? "لا توجد مهام مفتوحة في نطاقك." : "There are no open tasks in your scope."}</p>}
    <ul className="office-versions">{queue.data?.map(ticket => <li key={ticket.ticketId}>
      <strong><bdi>T{ticket.ticketNumber} · {ticket.layerId}</bdi></strong>
      <p>{ticket.assignedTo ? <bdi>{ticket.assignedTo}</bdi> : (ar ? "بدون مُكلّف" : "Unassigned")}
        {!ticket.eligibleEditors.length && (ar ? " · مفيش محرر مخوّل للمهمة" : " · No eligible editor")}</p>
      {(ticket.assignedTo || ticket.eligibleEditors.length>0) && <form key={ticket.revision} className="ui-form"
        onSubmit={event => void assign(event,ticket)}>
        <label>{ar ? "المحرر" : "Editor"} <select name="editorId"
          defaultValue={ticket.eligibleEditors.find(editor => editor.name===ticket.assignedTo)?.id ?? ""}>
          <option value="">{ar ? "إعادة للطابور" : "Return to queue"}</option>
          {ticket.eligibleEditors.map(editor => <option key={editor.id} value={editor.id}>{editor.name}</option>)}
        </select></label>
        <label>{ar ? "سبب الإسناد" : "Assignment reason"} <input name="reason" maxLength={4000} required /></label>
        <button className="ui-button secondary" disabled={Boolean(busy)}>{ar ? "حفظ الإسناد" : "Save assignment"}</button>
      </form>}
    </li>)}</ul>
  </section>;
}
