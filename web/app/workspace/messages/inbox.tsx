"use client";

import { HttpTransportType, HubConnectionBuilder, HubConnectionState, LogLevel } from "@microsoft/signalr";
import { useEffect, useRef, useState, type FormEvent } from "react";
import { toast } from "sonner";
import { Icon } from "../../icons";
import { usePreferences } from "../../preferences";
import { readOffice } from "../../office/data";
import { FilePreview } from "../../office/dialog";
import { sessionUpload, sessionWrite } from "../../lib/session-client";
import { getTextDirection } from "../../lib/bidi";
import "./inbox.css";

type Person = { userId: string; userName: string };
type Thread = Person & { conversationId: string; unread: number; latest: string | null; active: boolean };
type Message = { messageId: string; position: number; senderId: string; body: string; sentAt: string;
  replyToId: string | null; replyBody: string | null; hasFeatureDocument: boolean; featureId: string | null; parcelCode: string | null;
  attachments: { documentId: string; name: string; size: number }[] };
export type FeatureLink = { featureId: string; documentId: string; versionNo: number };

const en = {
  people: "Find an employee", inbox: "Inbox", search: "Search employees", more: "More employees", none: "No conversations yet.",
  select: "Choose a conversation or find an employee.", empty: "No messages in this conversation.", send: "Send message",
  text: "Message", attachments: "Attachments", rules: "Up to four supported files, 50 MiB combined.",
  reply: "Reply", cancel: "Cancel reply", attached: "Linked parcel document", unlink: "Remove document link",
  history: "Load earlier messages", unnamed: "Attachment", unread: "unread", live: "Connected", polling: "Auto-sync",
  previous: "Previous employees", reconnect: "Offline — reconnecting", error: "Messages are unavailable. Try again.", sendError: "Could not send. Retry to keep the same message ID.",
  inactive: "This employee’s account is inactive.", nobody: "No matching employees.", draft: "New conversation",
  backToInbox: "People & Inbox",
};
const ar: typeof en = {
  people: "ابحث عن موظف", inbox: "صندوق الرسائل", search: "ابحث في الموظفين", more: "موظفون آخرون", none: "لا توجد محادثات بعد.",
  select: "اختر محادثة أو ابحث عن موظف.", empty: "لا توجد رسائل في هذه المحادثة.", send: "إرسال الرسالة",
  text: "الرسالة", attachments: "المرفقات", rules: "حتى أربعة ملفات مدعومة بإجمالي ٥٠ MiB.",
  reply: "رد", cancel: "إلغاء الرد", attached: "مستند قطعة مرتبط", unlink: "إزالة رابط المستند",
  history: "تحميل رسائل أقدم", unnamed: "مرفق", unread: "غير مقروءة", live: "متصل", polling: "مزامنة تلقائية",
  previous: "الموظفون السابقون", reconnect: "غير متصل — جارٍ إعادة الاتصال", error: "تعذّر تحميل الرسائل. حاول مرة أخرى.", sendError: "تعذّر الإرسال. أعد المحاولة بنفس معرّف الرسالة.",
  inactive: "حساب هذا الموظف غير نشط.", nobody: "لا يوجد موظفون مطابقون.", draft: "محادثة جديدة",
  backToInbox: "المحادثات والموظفون",
};

export default function Inbox({ actor, parcelRole, initialLink, initialUser, initialConversation }: { actor: string; parcelRole: string; initialLink?: FeatureLink; initialUser?: string; initialConversation?: string }) {
  const { locale, copy } = usePreferences();
  const labels = locale === "ar" ? ar : en;
  const [threads, setThreads] = useState<Thread[]>([]);
  const [recipient, setRecipient] = useState<Person>();
  const [people, setPeople] = useState<Person[]>([]);
  const [query, setQuery] = useState("");
  const [page, setPage] = useState(1);
  const [messages, setMessages] = useState<Message[]>([]);
  const [older, setOlder] = useState(false);
  const [body, setBody] = useState("");
  const [files, setFiles] = useState<File[]>([]);
  const [linked, setLinked] = useState(initialLink);
  const [reply, setReply] = useState<Message>();
  const [busy, setBusy] = useState(false);
  const [connected, setConnected] = useState(false);
  const [online, setOnline] = useState(true);
  const [error, setError] = useState("");
  const [refresh, setRefresh] = useState(0);
  const [directoryOpen, setDirectoryOpen] = useState(false);
  const [mobileShowThread, setMobileShowThread] = useState(false);
  const [previewDoc, setPreviewDoc] = useState<{ title: string; source: string; type: string; name: string; openUrl: string; download: string; parcelHref?: string } | null>(null);
  const [openingDoc, setOpeningDoc] = useState(false);
  const key = useRef<string | null>(null);
  const input = useRef<HTMLInputElement>(null);
  const latest = useRef(0);
  const marked = useRef(0);
  const [target, setTarget] = useState<{ userId?: string | null; conversationId?: string | null }>();
  useEffect(() => {
    if (initialUser || initialConversation) setTarget({ userId: initialUser, conversationId: initialConversation });
  }, [initialUser, initialConversation]);
  useEffect(() => {
    const open = (event: Event) => {
      const detail = (event as CustomEvent<{ userId?: string; conversationId?: string }>).detail;
      if (detail?.userId || detail?.conversationId) {
        setTarget(detail);
        setRefresh(value => value + 1);
      }
    };
    window.addEventListener("acud:open-chat-thread", open);
    return () => window.removeEventListener("acud:open-chat-thread", open);
  }, []);
  const selectedId = recipient?.userId;
  const current = threads.find(item => item.userId === selectedId);
  const conversationId = current?.conversationId;
  const signal = () => setRefresh(value => value + 1);

  useEffect(() => () => { if (previewDoc?.source) URL.revokeObjectURL(previewDoc.source); }, [previewDoc]);

  useEffect(() => {
    let closed = false;
    let connection: ReturnType<HubConnectionBuilder["build"]> | undefined;
    let starting = false;
    const refreshInbox = () => setRefresh(value => value + 1);
    async function connect() {
      if (starting || closed || !navigator.onLine || (connection && connection.state !== HubConnectionState.Disconnected)) return;
      starting = true;
      try {
        const csrf = await fetch("/api/v1/auth/csrf", { cache: "no-store" });
        if (!csrf.ok) return;
        const { token } = await csrf.json();
        if (closed) return;
        connection = new HubConnectionBuilder().withUrl("/api/v1/chat/live", {
          transport: HttpTransportType.LongPolling, headers: { "X-CSRF-Token": token },
        }).configureLogging(LogLevel.None).withAutomaticReconnect().build();
        connection.on("Changed", refreshInbox);
        connection.onreconnecting(() => { if (!closed) setConnected(false); });
        connection.onreconnected(() => { if (!closed) { setConnected(true); refreshInbox(); } });
        connection.onclose(() => { if (!closed) setConnected(false); });
        await connection.start();
        if (!closed) { setConnected(true); refreshInbox(); }
      } catch { if (!closed) setConnected(false); }
      finally { starting = false; }
    }
    void connect();
    setOnline(navigator.onLine);
    function resume() {
      setOnline(navigator.onLine);
      if (navigator.onLine) { refreshInbox(); void connect(); }
    }
    function disconnect() {
      setConnected(false);
      setOnline(false);
      void connection?.stop().then(resume);
    }
    const timer = window.setInterval(() => {
      if (navigator.onLine) refreshInbox();
    }, 8000);
    window.addEventListener("online", resume);
    window.addEventListener("offline", disconnect);
    document.addEventListener("visibilitychange", resume);
    return () => {
      closed = true;
      clearInterval(timer);
      window.removeEventListener("online", resume);
      window.removeEventListener("offline", disconnect);
      document.removeEventListener("visibilitychange", resume);
      void connection?.stop();
    };
  }, []);

  useEffect(() => {
    const abort = new AbortController();
    const timer = setTimeout(() => {
      void readOffice<Person[]>("chat/people?q=" + encodeURIComponent(query) + "&page=" + page, abort.signal)
        .then(setPeople).catch(() => { if (!abort.signal.aborted) setError(labels.error); });
    }, 150);
    return () => { clearTimeout(timer); abort.abort(); };
  }, [query, page, labels.error]);

  useEffect(() => {
    const abort = new AbortController();
    void readOffice<Thread[]>("chat/inbox", abort.signal).then(setThreads)
      .catch(() => { if (!abort.signal.aborted) setError(labels.error); });
    return () => abort.abort();
  }, [refresh, labels.error]);


  useEffect(() => {
    if (!conversationId) return;
    const id = conversationId;
    const abort = new AbortController();
    async function synchronize() {
      const initial = latest.current === 0;
      let after = latest.current;
      const rows: Message[] = [];
      do {
        const batch = await readOffice<Message[]>("chat/conversations/" + id + "?after=" + after, abort.signal);
        if (abort.signal.aborted) return;
        rows.push(...batch);
        if (initial) setOlder(batch.length === 60);
        if (batch.length) after = Math.max(after, ...batch.map(item => item.position));
        if (initial || batch.length < 60) break;
      } while (!abort.signal.aborted);
      if (abort.signal.aborted) return;
      latest.current = after;
      if (rows.length) setMessages(old => merge(old, rows));
      if (after > marked.current && document.visibilityState === "visible") {
        await sessionWrite("chat/conversations/" + id + "/read", { position: after });
        if (!abort.signal.aborted) {
          marked.current = after;
          setRefresh(value => value + 1);
          window.dispatchEvent(new Event("acud:chat-updated"));
        }
      }
    }
    void synchronize().catch(() => { if (!abort.signal.aborted) setError(labels.error); });
    return () => abort.abort();
  }, [conversationId, refresh, labels.error]);

  function choose(person: Person) {
    setDirectoryOpen(false);
    setMobileShowThread(true);
    if (person.userId === selectedId || busy) return;
    latest.current = 0;
    marked.current = 0;
    setMessages([]);
    setOlder(false);
    setRecipient(person);
    setThreads(prev => prev.map(t => t.userId === person.userId ? { ...t, unread: 0 } : t));
    setReply(undefined);
    setBody("");
    setFiles([]);
    if (input.current) input.current.value = "";
    if (selectedId) setLinked(undefined);
    setError("");
    key.current = null;
  }

  useEffect(() => {
    if (!target || busy) return;
    const match = threads.find(thread => thread.userId === target.userId || thread.conversationId === target.conversationId)
      ?? people.find(person => person.userId === target.userId);
    if (match) {
      choose(match);
      setTarget(undefined);
    }
  }, [target, threads, people, busy]);


  async function openDocument(url: string, fallbackTitle: string, featureId?: string | null) {
    if (openingDoc) return;
    setOpeningDoc(true);
    try {
      const openUrl = url + (url.includes("?") ? "&" : "?") + "inline=1";
      const response = await fetch(openUrl, {
        cache: "no-store",
        credentials: "include",
      });
      if (!response.ok) {
        const problem = await response.json().catch(() => null);
        toast.error(problem?.title ?? (locale === "ar" ? "تعذّر فتح المستند المرفق." : "Could not open attached document."));
        return;
      }
      const bytes = await response.arrayBuffer();
      const disposition = response.headers.get("content-disposition") ?? "";
      const starMatch = /filename\*=UTF-8''([^;]+)/i.exec(disposition);
      const plainMatch = /filename="?([^";]+)"?/i.exec(disposition);
      const filename = starMatch?.[1]
        ? decodeURIComponent(starMatch[1])
        : (plainMatch?.[1] || fallbackTitle);
      let mime = response.headers.get("content-type")?.split(";")[0]?.trim() || "application/octet-stream";
      if ((mime === "application/octet-stream" || !mime) && filename.toLowerCase().endsWith(".pdf")) {
        mime = "application/pdf";
      }
      if (mime === "application/pdf") {
        const head = new TextDecoder("latin1").decode(new Uint8Array(bytes.slice(0, 8)));
        if (!head.startsWith("%PDF-")) {
          toast.error(locale === "ar" ? "ملف PDF تالف أو غير صالح." : "Invalid or corrupted PDF payload.");
          return;
        }
      }
      const blobUrl = URL.createObjectURL(new Blob([bytes], { type: mime }));
      setPreviewDoc({ title: filename, source: blobUrl, type: mime, name: filename, openUrl, download: url,
        parcelHref: featureId ? "/workspace/" + parcelRole + "?feature=" + encodeURIComponent(featureId) : undefined });
    } catch {
      toast.error(locale === "ar" ? "تعذّر فتح المستند المرفق." : "Could not open attached document.");
    } finally {
      setOpeningDoc(false);
    }
  }

  async function olderMessages() {
    if (!conversationId || !messages.length || busy) return;
    setBusy(true);
    try {
      const rows = await readOffice<Message[]>("chat/conversations/" + conversationId + "?before=" + messages[0].position);
      setMessages(old => merge(old, rows));
      setOlder(rows.length === 60);
    } catch { setError(labels.error); }
    finally { setBusy(false); }
  }

  async function send(event: FormEvent) {
    event.preventDefault();
    if (!recipient || busy || current?.active === false || !(body.trim() || files.length || linked)) return;
    setBusy(true);
    setError("");
    key.current ??= crypto.randomUUID();
    const form = new FormData();
    form.set("recipientId", recipient.userId);
    form.set("clientMessageId", key.current);
    form.set("body", body);
    if (reply) form.set("replyToId", reply.messageId);
    for (const file of files) form.append("files", file);
    if (linked) for (const [name, value] of Object.entries(linked)) form.set(name, String(value));
    try {
      const result = await sessionUpload("chat/messages", form, key.current);
      if (!result.ok) {
        const problem = await result.json().catch(() => null);
        const msg = problem?.title ?? labels.sendError;
        setError(msg);
        toast.error(msg);
        return;
      }
      await result.json();
      setBody("");
      setFiles([]);
      setReply(undefined);
      setLinked(undefined);
      if (input.current) input.current.value = "";
      key.current = null;
      signal();
      window.dispatchEvent(new Event("acud:chat-updated"));
    } catch {
      setError(labels.sendError);
      toast.error(labels.sendError);
    }
    finally { setBusy(false); }
  }

  const date = new Intl.DateTimeFormat(locale, { dateStyle: "medium", timeStyle: "short" });
  return <section className="panel-page chat-page">
    <header className="chat-header"><h1>{copy.messages}</h1><span role="status">{connected ? labels.live : online ? labels.polling : labels.reconnect}</span></header>
    <div className={"chat-layout" + (mobileShowThread && recipient ? " thread-focused" : "")}>
      <aside className="chat-sidebar" aria-label={labels.inbox}>
        <h2>{labels.inbox}</h2>
        {threads.length ? <ul>{threads.map(thread => <li key={thread.conversationId}>
          <button type="button" className="chat-person" aria-pressed={selectedId === thread.userId} disabled={busy}
            onClick={() => choose(thread)}>
            <span className="chat-person-main">
              <bdi dir="auto">{thread.userName}</bdi>
              {thread.unread > 0 && <span className="chat-unread-pill">{thread.unread} {labels.unread}</span>}
            </span>
            <Icon name="chevronRight" size={15} />
          </button>
          {thread.latest && <time dateTime={thread.latest}>{date.format(new Date(thread.latest))}</time>}
        </li>)}</ul> : <p>{labels.none}</p>}
        <details
          className="chat-directory"
          open={directoryOpen}
          onToggle={event => setDirectoryOpen(event.currentTarget.open)}
        >
          <summary>{labels.people}</summary>
          <label>{labels.search}<input type="search" value={query} maxLength={80}
            onChange={event => { setQuery(event.target.value); setPage(1); }} /></label>
          {people.length ? <ul>{people.map(person => <li key={person.userId}>
            <button className="chat-person" type="button" disabled={busy} onClick={() => choose(person)}>
              <span className="chat-person-main"><bdi dir="auto">{person.userName}</bdi></span>
              <Icon name="chevronRight" size={15} />
            </button>
          </li>)}</ul> : <p>{labels.nobody}</p>}
          {page > 1 && <button type="button" className="ui-button secondary" onClick={() => setPage(page-1)}>{labels.previous}</button>}
          {people.length === 30 && <button type="button" className="ui-button secondary"
            onClick={() => setPage(page+1)}>{labels.more}</button>}
        </details>
      </aside>
      <section className="chat-thread" aria-label={recipient?.userName ?? labels.draft}>
        {!recipient ? <p>{labels.select}</p> : <>
          <div className="chat-thread-top">
            <button
              type="button"
              className="ui-button secondary chat-back-btn"
              onClick={() => setMobileShowThread(false)}
            >
              {labels.backToInbox}
            </button>
            <h2><bdi dir="auto">{recipient.userName}</bdi></h2>
          </div>
          {older && <button type="button" disabled={busy} onClick={() => void olderMessages()}
            className="ui-button secondary">{labels.history}</button>}
          {messages.length ? <ol className="chat-history" aria-live="polite">{messages.map(message => <li key={message.messageId}
            className={message.senderId === actor ? "chat-own" : undefined}>
            {message.replyToId && <blockquote dir={getTextDirection(message.replyBody || labels.unnamed)}>{message.replyBody || labels.unnamed}</blockquote>}
            {message.body && <p dir={getTextDirection(message.body)}>{message.body}</p>}
            {message.attachments.map(file => <button key={file.documentId} type="button" className="chat-file-btn"
              disabled={openingDoc}
              onClick={() => void openDocument("/api/v1/chat/messages/" + message.messageId + "/attachments/" + file.documentId, file.name)}>
              <bdi dir={getTextDirection(file.name)}>{file.name}</bdi></button>)}
            {message.hasFeatureDocument && <button type="button" className="chat-file-btn" disabled={openingDoc}
              onClick={() => void openDocument("/api/v1/chat/messages/" + message.messageId + "/feature-document", labels.attached, message.featureId)}>
              {labels.attached}{message.parcelCode && <> · <bdi>{message.parcelCode}</bdi></>}</button>}
            <div className="chat-meta"><time dateTime={message.sentAt}>{date.format(new Date(message.sentAt))}</time>
              <button type="button" disabled={busy || current?.active === false} onClick={() => {
                key.current = null; setReply(message);
              }}>{labels.reply}</button></div>
          </li>)}</ol> : <p>{labels.empty}</p>}
          {current?.active === false ? <p>{labels.inactive}</p> : <form className="chat-compose" onSubmit={send}>
            {reply && <div className="chat-reference"><blockquote dir={getTextDirection(reply.body || labels.unnamed)}>{reply.body || labels.unnamed}</blockquote>
              <button type="button" disabled={busy} onClick={() => { setReply(undefined); key.current = null; }}>{labels.cancel}</button></div>}
            {linked && <div className="chat-reference">{labels.attached}
              <button type="button" disabled={busy} onClick={() => { setLinked(undefined); key.current = null; }}>{labels.unlink}</button></div>}
            <label>{labels.text}<textarea dir={getTextDirection(body)} rows={3} maxLength={4000} value={body} disabled={busy}
              onChange={event => { setBody(event.target.value); key.current = null; }} /></label>
            <label>{labels.attachments}<input ref={input} type="file" multiple accept=".pdf,.jpg,.jpeg,.png,.webp,.gif,.xlsx,.xls,.csv,.docx,.doc,.pptx,.ppt,.txt,.dwg,.dxf,.zip" disabled={busy}
              onChange={event => { setFiles(Array.from(event.target.files ?? [])); key.current = null; }} /></label>
            <small>{labels.rules}</small>
            <button className="ui-button primary" type="submit" disabled={busy || !(body.trim() || files.length || linked)}>{labels.send}</button>
          </form>}
        </>}
        {error && <p role="alert">{error}</p>}
      </section>
    </div>
    {previewDoc && (
      <FilePreview
        title={previewDoc.title}
        source={previewDoc.source}
        type={previewDoc.type}
        download={previewDoc.download}
        openUrl={previewDoc.openUrl}
        name={previewDoc.name}
        parcelHref={previewDoc.parcelHref}
        onClose={() => setPreviewDoc(null)}
      />
    )}
  </section>;
}

function merge(old: Message[], incoming: Message[]) {
  return [...new Map([...old, ...incoming].map(message => [message.messageId, message])).values()]
    .sort((a, b) => a.position - b.position);
}
