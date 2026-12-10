"use client";

import dynamic from "next/dynamic";
import { useCallback, useEffect, useRef, useState, type FormEvent } from "react";
import { toast } from "sonner";
import ParcelFile, { type FileTab } from "../office/parcel-file";
import type { Dictionary, FeatureDetails, SearchPage, WorkspaceMapCatalog } from "../office/types";
import { readOffice, useOfficeRead } from "../office/data";
import { usePreferences } from "../preferences";
import { textDirection, type ParcelMapFeature, type Profile } from "../lib/workspace";
import { WorkspaceLayout } from "../workspace-view";
import { editorCopy } from "./copy";
import type { SketchType } from "./edit-map";
import { editOrder, operations, restore, scopesFor, write, type Draft, type DraftSummary, type Edit,
  type Operation, type Point, type Preview, type Snap, type SnapRules, type Snapshot } from "./model";
import ToolForm, { createEdit, numberField, segment, type Fields } from "./tool-form";
import Comparison from "./comparison";
import { ApiProblem } from "../lib/session-client";
import { reviewCopy } from "../review/copy";
import { RequestHistory } from "../review/history";
import { idLabel, requestPath } from "../review/model";
import Link from "next/link";
import { jobLink } from "../imports/model";
import { importCopy } from "../imports/copy";
import CadReference from "./cad-reference";
import type { CadOverlay, TraceMode } from "./cad";
import { cadCopy } from "./cad-copy";
import "./editor.css";
import "../office/office.css";
import "../review/review.css";

const EditMap = dynamic(() => import("./edit-map"), { ssr: false });
const StyleMap = dynamic(() => import("../workspace-map"), { ssr: false });
const noSelection: FeatureDetails[] = [];
const emptyHistory: { entries: Snapshot[]; at: number } = { entries: [], at: -1 };

function setRequestUrl(id?: string) {
  const url = new URL(location.href);
  if (id) url.searchParams.set("draft", id);
  else url.searchParams.delete("draft");
  history.replaceState(null, "", url);
}

export default function EditorWorkbench({ catalog, sampleFeatures, profile, initialShare, initialRequest, ticketId, initialFeature }: {
  catalog: WorkspaceMapCatalog; sampleFeatures: ParcelMapFeature[]; profile: Profile; initialShare: number;
  initialRequest: string | undefined; ticketId?: string; initialFeature?: string;
}) {
  const { locale, copy } = usePreferences();
  const labels = editorCopy(locale);
  const cadLabels = cadCopy(locale);
  const workflow = reviewCopy(locale);
  const [stylePreview, setStylePreview] = useState(false);
  const [selected, setSelected] = useState<FeatureDetails[]>(noSelection);
  const [detailsTab, setDetailsTab] = useState<"edit" | "file">(() => {
    if (typeof window === "undefined") return "edit";
    const t = new URLSearchParams(window.location.search).get("tab");
    return t === "documents" || t === "attributes" || t === "history" ? "file" : "edit";
  });
  const [parcelFileTab, setParcelFileTab] = useState<FileTab>(() => {
    if (typeof window === "undefined") return "attributes";
    const t = new URLSearchParams(window.location.search).get("tab");
    return t === "documents" || t === "history" ? t : "attributes";
  });
  const [layerId, setLayerId] = useState(catalog.primaryLayer ?? "");
  const [scopeId, setScopeId] = useState("");
  const [operation, setOperation] = useState<Operation>("attributes");
  const [fields, setFields] = useState<Fields>({});
  const [formDirty, setFormDirty] = useState(false);
  const [journal, setJournal] = useState(emptyHistory);
  const [saved, setSaved] = useState<{ request: Draft; snapshot: Snapshot }>();
  const [correction, setCorrection] = useState<Draft>();
  const [box, setBox] = useState(false);
  const [drawing, setDrawing] = useState<SketchType | null>(null);
  const [cadOverlay, setCadOverlay] = useState<CadOverlay>();
  const [trace, setTrace] = useState<TraceMode | null>(null);
  const [rules, setRules] = useState<SnapRules>({ cp_parcel: "edge" });
  const [tolerance, setTolerance] = useState("0.001");
  const [marker, setMarker] = useState<Point | null>(null);
  const [snap, setSnap] = useState<Snap | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [status, setStatus] = useState("");
  const pending = useRef(false);
  const pendingDrawTool = useRef<Operation | null>(null);

  const current = journal.entries[journal.at];
  const layer = catalog.layers.find(item => item.layerId === layerId);
  const grants = scopesFor(profile, layerId);
  const scope = saved?.request.scopeId ?? (grants.some(item => item.scopeId === scopeId) ? scopeId : grants[0]?.scopeId ?? "");
  const cadOwner = layerId + ":" + scope;
  const cad = cadOverlay?.owner === cadOwner ? cadOverlay : undefined;
  const draftDetails = saved?.request.spatialDecision?.details;
  const savedAlignment = draftDetails?.boundary?.cadAlignment ?? draftDetails?.command?.cadAlignment;
  const sourceTicket = ticketId ?? saved?.request.ticketId ?? correction?.ticketId ?? undefined;
  const cadReady = Boolean(cad?.visible && !cad.raw && !cad.pick && cad.layers.some(item => item.paths.length));
  const isDraft = !saved || saved.request.status === "draft";
  const stale = (isDraft || saved?.request.status === "submitted") && saved?.request.items.some(item => item.stale);
  const dirty = formDirty || drawing !== null || trace !== null || current !== saved?.snapshot;
  const activeSnap = Number(tolerance) > 0 && Number(tolerance) <= 100;
  const scanLayers = Object.entries(rules).flatMap(([layerId, mode]) => mode === "off" ? [] : [{ layerId, mode }]);
  const lockedSelection = Boolean(current || saved);
  const canEdit = isDraft && !stale && (!current || Boolean(current.edit));
  const canSave = canEdit && current?.preview.canCreateDraft && current.edit && !formDirty && !drawing && !trace
    && (!("boundary" in current.edit) || current.edit.boundary.confirmed);
  const canSubmit = saved && isDraft && !stale && !dirty && saved.snapshot.preview.canCreateDraft;
  const [requestPage, setRequestPage] = useState(1);
  const requests = useOfficeRead<DraftSummary[]>("review/requests?own=true&pageSize=15&page=" + requestPage);
  const mine = requests.data?.filter(request => request.proposerId === profile.id) ?? [];
  const dictQuery = useOfficeRead<Dictionary>(layerId ? "layers/" + layerId + "/dictionary" : null);

  useEffect(() => {
    const refresh = () => requests.retry();
    window.addEventListener("acud:map-updated", refresh);
    return () => window.removeEventListener("acud:map-updated", refresh);
  }, [requests]);

  useEffect(() => {
    if (!dirty) return;
    const guard = (event: BeforeUnloadEvent) => { event.preventDefault(); event.returnValue = ""; };
    const leave = (event: Event) => { if (!window.confirm(labels.discard)) event.preventDefault(); };
    function onLink(event: MouseEvent) {
      const link = (event.target as Element | null)?.closest?.("a[href]") as HTMLAnchorElement | null;
      if (!link || link.download || link.target || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
      const destination = new URL(link.href);
      if (destination.origin === location.origin && destination.pathname !== location.pathname
        && !window.confirm(labels.discard)) {
        event.preventDefault();
        event.stopPropagation();
      }
    }
    window.addEventListener("beforeunload", guard);
    window.addEventListener("acud:leave-workspace", leave);
    document.addEventListener("click", onLink, true);
    return () => {
      window.removeEventListener("beforeunload", guard);
      window.removeEventListener("acud:leave-workspace", leave);
      document.removeEventListener("click", onLink, true);
    };
  }, [dirty, labels.discard]);

  function report(problem: unknown) {
    setError(problem instanceof Error ? (problem.message === editorCopy("en").invalid ? labels.invalid : problem.message)
      : labels.draftError);
  }

  const run = useCallback(async (action: () => Promise<void>) => {
    if (pending.current) return;
    pending.current = true;
    setBusy(true);
    setError("");
    setStatus("");
    try { await action(); } catch (problem) {
      setError(problem instanceof Error ? problem.message : "HTTP error");
    } finally {
      pending.current = false;
      setBusy(false);
    }
  }, []);

  function clearInputs() {
    setFields({});
    setFormDirty(false);
    setDrawing(null);
    setTrace(null);
    setSnap(null);
    setMarker(null);
  }

  const choose = useCallback((ids: string[], toggle = false) => {
    if (lockedSelection || formDirty) { setError(labels.sourceChanged); return; }
    void run(async () => {
      const unique = [...new Set(ids)].slice(0, 49);
      if (toggle && unique.length === 1 && selected.some(item => item.featureId === unique[0])) {
        setSelected(old => old.filter(item => item.featureId !== unique[0]));
        return;
      }
      const additions = await Promise.all(unique.filter(id => !selected.some(item => item.featureId === id))
        .map(id => readOffice<FeatureDetails>("features/" + id)));
      const editLayer = selected[0]?.layerId ?? additions[0]?.layerId;
      if (additions.some(item => item.layerId !== editLayer)) {
        setError(labels.selectMore);
        return;
      }
      if (editLayer) setLayerId(editLayer);
      const nextSelected = [...selected, ...additions].slice(0, 49);
      setSelected(nextSelected);
      const deferred = pendingDrawTool.current;
      if (deferred && !lockedSelection) {
        const needed = deferred === "merge" ? nextSelected.length >= 2
          : deferred === "shared" ? nextSelected.length === 2
            : deferred === "draw" || nextSelected.length === 1;
        if (needed) {
          pendingDrawTool.current = null;
          setBox(false);
          setTrace(null);
          if (deferred === "split" || deferred === "reshape" || deferred === "shared") setDrawing("LineString");
          else if (deferred === "draw" || deferred === "replace" || deferred === "multipart" || deferred === "holes") {
            setDrawing(layer?.geometryType.includes("Polygon") ? "Polygon" : "LineString");
          }
        }
      }
    });
  }, [formDirty, lockedSelection, labels, run, selected, layer?.geometryType]);

  const applyRequest = useCallback(async (detail: Draft) => {
    if (detail.proposerId !== profile.id) throw new Error("This request belongs to another account.");
    const rows = await Promise.allSettled(editOrder(detail).map(featureId => readOffice<FeatureDetails>("features/" + featureId)));
    const sources = rows.flatMap(row => row.status === "fulfilled" ? [row.value] : []);
    const snapshot = restore(detail, sources);
    const edit = snapshot.edit;
    const resumedLayer = edit && ("command" in edit ? edit.command.layerId : edit.boundary.commands[0].layerId);
    setLayerId(resumedLayer || detail.items[0]?.layerId || catalog.primaryLayer || "");
    setOperation(edit ? "command" in edit ? edit.command.operation : "shared" : "attributes");
    setScopeId(detail.scopeId);
    setSelected(snapshot.sources);
    setCorrection(undefined);
    setSaved({ request: detail, snapshot });
    setJournal({ entries: [snapshot], at: 0 });
    clearInputs();
    setRequestUrl(detail.requestId);
  }, [catalog.primaryLayer, profile.id]);

  const loadRequest = useCallback((id: string) => run(async () => {
    await applyRequest(await readOffice<Draft>(requestPath(id)));
  }), [applyRequest, run]);

  const mountedRequest = useRef(initialRequest);
  useEffect(() => { if (mountedRequest.current) void loadRequest(mountedRequest.current); }, [loadRequest]);

  const mountedFeature = useRef(initialFeature);
  useEffect(() => {
    if (mountedFeature.current && !mountedRequest.current) {
      choose([mountedFeature.current], false);
    }
  }, [choose]);

  useEffect(() => {
    const handler = (event: Event) => {
      const detail = (event as CustomEvent<{ featureId?: string; tab?: string }>).detail;
      if (detail?.featureId) {
        void run(async () => {
          const item = await readOffice<FeatureDetails>("features/" + detail.featureId);
          setLayerId(item.layerId);
          setSelected([item]);
          if (detail.tab === "documents" || detail.tab === "history" || detail.tab === "attributes") {
            setDetailsTab("file");
            setParcelFileTab(detail.tab);
          }
        });
      }
    };
    window.addEventListener("acud:select-parcel", handler);
    return () => window.removeEventListener("acud:select-parcel", handler);
  }, [run]);

  function reset() {
    if (dirty && !window.confirm(labels.discard)) return;
    setSaved(undefined);
    setCorrection(undefined);
    setJournal(emptyHistory);
    setOperation("attributes");
    setSelected(noSelection);
    setError("");
    setStatus("");
    setScopeId("");
    clearInputs();
    setRequestUrl();
  }

  function revise(rejected: boolean) {
    if (!saved || (dirty && !window.confirm(labels.discard))) return;
    const { request, snapshot } = saved;
    void run(async () => {
      if (rejected && !request.spatialDecision) {
        const draft = await write<Draft>(requestPath(request.requestId) + "/revise");
        await applyRequest(draft);
        requests.retry();
        setStatus(workflow.revised);
        return;
      }
      const sources = await Promise.all(editOrder(request).map(id => readOffice<FeatureDetails>("features/" + id)));
      const sameVersion = !request.items.some(item => item.stale) && sources.every(source =>
        request.items.find(item => item.featureId === source.featureId)?.baseVersion === source.version);
      const reuse = rejected && sameVersion && snapshot.edit && snapshot.preview.canCreateDraft;
      clearInputs();
      setSelected(sources);
      setScopeId(request.scopeId);
      setSaved(undefined);
      setCorrection(rejected ? request : undefined);
      const entry = snapshot.edit && "boundary" in snapshot.edit
        ? { ...snapshot, edit: { boundary: { ...snapshot.edit.boundary, confirmed: false } } } : snapshot;
      setJournal(reuse ? { entries: [entry], at: 0 } : emptyHistory);
      setRequestUrl();
      setStatus(reuse ? workflow.revised : workflow.takeCurrent);
    });
  }

  function changeTool(next: Operation) {
    if (formDirty && !window.confirm(labels.discard)) return;
    setOperation(next);
    setError("");
    setStatus("");
    clearInputs();
  }

  const clearSelection = useCallback(() => {
    if (lockedSelection || formDirty) { setError(labels.sourceChanged); return; }
    setSelected(noSelection);
    setError("");
  }, [lockedSelection, formDirty, labels.sourceChanged]);

  const onSketch = useCallback((value: string) => {
    if (!drawing) return;
    const usesLine = operation === "split" || operation === "reshape" || operation === "shared";
    const key = usesLine ? "toolWkt" : "geometryWkt";
    const baseFields = operation === "split"
      ? Object.fromEntries(Object.entries(fields).filter(([k]) => !k.startsWith("partId:")))
      : fields;
    const nextFields: Fields = { ...baseFields, [key]: value };
    setFields(nextFields);
    setDrawing(null);
    const currentlyBlocked = !scope
      || (operation === "merge" && selected.length < 2)
      || (operation === "shared" && selected.length !== 2)
      || (operation !== "merge" && operation !== "shared" && operation !== "draw" && selected.length !== 1);
    if (!currentlyBlocked && layer) {
      try {
        const baseSnapshot = operation === "split" ? undefined : current;
        const edit = createEdit(operation, selected, layer, scope, nextFields, dictQuery.data, baseSnapshot, snap, Number(tolerance));
        void run(async () => {
          let activeEdit = edit;
          let outcome = "boundary" in activeEdit
            ? await write<Preview>("spatial/shared-preview", activeEdit.boundary)
            : await write<Preview>("spatial/preview", activeEdit.command);

          if (
            operation === "split"
            && !outcome.canCreateDraft
            && outcome.results.length >= 2
            && outcome.results.every(r => Boolean(r.suggestedBusinessId))
          ) {
            const ids = outcome.results.map(r => r.suggestedBusinessId as string);
            if (new Set(ids).size === ids.length) {
              const splitFields: Fields = { ...nextFields };
              ids.forEach((idVal, idx) => { splitFields["partId:" + idx] = idVal; });
              setFields(splitFields);
              const firstSnapshot: Snapshot = { preview: outcome, sources: selected, edit: activeEdit };
              activeEdit = createEdit(operation, selected, layer, scope, splitFields, dictQuery.data, firstSnapshot, snap, Number(tolerance));
              if (!("boundary" in activeEdit)) {
                outcome = await write<Preview>("spatial/preview", activeEdit.command);
              }
            }
          }

          const snapshot = { preview: outcome, sources: selected, edit: activeEdit };
          setJournal(previous => {
            const entries = [...previous.entries.slice(0, previous.at + 1), snapshot].slice(-50);
            return { entries, at: entries.length - 1 };
          });
          setFormDirty(false);
          setTrace(null);
        });
        return;
      } catch (err) {
        report(err);
        toast.error(err instanceof Error ? err.message : labels.invalid);
      }
    }
    setFormDirty(true);
  }, [drawing, operation, fields, scope, selected, layer, dictQuery.data, current, snap, tolerance, run, labels.invalid]);

  const onTrace = useCallback((value: string) => {
    setFields(previous => ({ ...previous, [operation === "reshape" ? "toolWkt" : "geometryWkt"]: value }));
    setStatus(cadLabels.traced);
    setError("");
    setFormDirty(true);
    setTrace(null);
  }, [operation, cadLabels.traced]);

  function update(patch: Fields) {
    setFields(previous => ({ ...previous, ...patch }));
    if (Object.keys(patch).some(key => !["attribute", "startX", "startY", "distance", "bearingAngle"].includes(key)))
      setFormDirty(true);
    if ("vertexX" in patch || "vertexY" in patch || "vertexAction" in patch) {
      setSnap(null);
      setMarker(null);
    }
  }

  function preview(edit: Edit) {
    void run(async () => {
      const outcome = "boundary" in edit
        ? await write<Preview>("spatial/shared-preview", edit.boundary)
        : await write<Preview>("spatial/preview", edit.command);
      const snapshot = { preview: outcome, sources: selected, edit };
      setJournal(previous => {
        const entries = [...previous.entries.slice(0, previous.at + 1), snapshot].slice(-50);
        return { entries, at: entries.length - 1 };
      });
      setFormDirty(false);
      setDrawing(null);
      setTrace(null);
    });
  }

  function navigateHistory(offset: number) {
    const index = journal.at + offset;
    if (formDirty && !window.confirm(labels.discard)) return;
    setJournal({ ...journal, at: index });
    const entry = journal.entries[index];
    const edit = entry?.edit;
    if (edit) setOperation("boundary" in edit ? "shared" : edit.command.operation);
    setError("");
    setStatus("");
    clearInputs();
    if (edit && "command" in edit) {
      const restoredFields: Fields = {};
      if (edit.command.geometryWkt) restoredFields.geometryWkt = edit.command.geometryWkt;
      if (edit.command.toolWkt) restoredFields.toolWkt = edit.command.toolWkt;
      if (Object.keys(restoredFields).length) setFields(restoredFields);
    }
  }

  function confirmNeighbors(confirmed: boolean) {
    const edit = current?.edit;
    if (edit && "boundary" in edit) {
      const entries = journal.entries.slice();
      entries[journal.at] = { ...current, edit: { boundary: { ...edit.boundary, confirmed } } };
      setJournal({ ...journal, entries });
    }
  }

  function save() {
    if (!canSave || !current.edit) return;
    const { edit } = current;
    void run(async () => {
      const isBoundary = "boundary" in edit;
      const path = isBoundary ? "spatial/shared-drafts" : "spatial/drafts";
      const ticketQuery = sourceTicket ? new URLSearchParams({ ticketId: sourceTicket }) : null;
      if (ticketQuery && cad?.source) {
        ticketQuery.set("sourceDocument",cad.source.documentId);
        ticketQuery.set("sourceVersion",String(cad.source.versionNo));
      }
      const payload = { ...(isBoundary ? edit.boundary : edit.command),
        cadAlignment:cad?.alignment ?? savedAlignment, supersedesRequestId:correction?.requestId };
      const request = saved
        ? await write<Draft>(path + "/" + saved.request.requestId,
          { ...(isBoundary ? { boundary:payload } : { command:payload }), revision:saved.request.revision },"PUT")
        : await write<Draft>(ticketQuery ? path + "?" + ticketQuery : path, payload);
      setSaved({ request, snapshot: current });
      setCorrection(undefined);
      setRequestUrl(request.requestId);
      requests.retry();
      setStatus(copy.saved);
      toast.success(copy.saved);
    });
  }

  function submit() {
    if (!canSubmit) return;
    void run(async () => {
      let request: Draft;
      try {
        request = await write<Draft>(requestPath(saved.request.requestId) + "/submit", { revision: saved.request.revision });
      } catch (problem) {
        if (problem instanceof ApiProblem && problem.status === 409 && problem.current)
          setSaved({ ...saved, request: problem.current as Draft });
        throw problem;
      }
      setSaved({ ...saved, request });
      requests.retry();
      setStatus(labels.sent);
      toast.success(labels.sent);
      window.dispatchEvent(new Event("acud:work-updated"));
    });
  }

  function saveAndSubmit() {
    if (canSubmit && !dirty) {
      submit();
      return;
    }
    if (!canSave || !dirty || !current?.edit) return;
    const { edit } = current;
    void run(async () => {
      const isBoundary = "boundary" in edit;
      const path = isBoundary ? "spatial/shared-drafts" : "spatial/drafts";
      const ticketQuery = sourceTicket ? new URLSearchParams({ ticketId: sourceTicket }) : null;
      if (ticketQuery && cad?.source) {
        ticketQuery.set("sourceDocument", cad.source.documentId);
        ticketQuery.set("sourceVersion", String(cad.source.versionNo));
      }
      const payload = { ...(isBoundary ? edit.boundary : edit.command),
        cadAlignment: cad?.alignment ?? savedAlignment, supersedesRequestId: correction?.requestId };
      const savedDraft = saved
        ? await write<Draft>(path + "/" + saved.request.requestId,
          { ...(isBoundary ? { boundary: payload } : { command: payload }), revision: saved.request.revision }, "PUT")
        : await write<Draft>(ticketQuery ? path + "?" + ticketQuery : path, payload);
      setSaved({ request: savedDraft, snapshot: current });
      setCorrection(undefined);
      setRequestUrl(savedDraft.requestId);
      const submitted = await write<Draft>(requestPath(savedDraft.requestId) + "/submit", { revision: savedDraft.revision });
      setSaved({ request: submitted, snapshot: current });
      requests.retry();
      setStatus(labels.sent);
      toast.success(labels.sent);
      window.dispatchEvent(new Event("acud:work-updated"));
    });
  }

  function snapCoordinates() {
    void run(async () => {
      const result = await write<Snap | null>("spatial/snap-layers", { scopeId: scope, srid: layer?.srid,
        x: numberField(fields, "vertexX"), y: numberField(fields, "vertexY"), toleranceMetres: Number(tolerance),
        layers: scanLayers });
      if (!result) { setStatus(labels.noSnap); return; }
      setSnap(result);
      setMarker([result.target.x, result.target.y]);
      setStatus(labels.snapped + " " + result.target.x + " / " + result.target.y);
    });
  }

  const line = operation === "split" || operation === "reshape" || operation === "shared";
  const shape = operation === "draw" || operation === "replace" || operation === "multipart" || operation === "holes";
  const sketchType = line ? "LineString" : layer?.geometryType.includes("Polygon") ? "Polygon"
    : layer?.geometryType.includes("LineString") ? "LineString" : "Point";
  const liveSketch = line ? fields.toolWkt : shape ? fields.geometryWkt : undefined;
  const previousCommand = current?.edit && "command" in current.edit ? current.edit.command : undefined;
  const hydratedFields = operation === "split" && previousCommand?.operation === "split"
    ? { toolWkt: previousCommand.toolWkt ?? "", ...fields } : fields;
  const requiredCount = operation === "draw" ? 0 : operation === "shared" || operation === "merge" ? 2 : 1;
  const blocked = !scope ? labels.noScope : operation === "merge" && selected.length < requiredCount ? labels.selectMerge
    : operation === "shared" && selected.length !== requiredCount ? labels.selectMore
    : operation !== "merge" && operation !== "shared" && operation !== "draw" && selected.length !== requiredCount
      ? labels.selectOne : "";
  const topology = previousCommand?.operation === "split" || previousCommand?.operation === "merge";
  const mapAvailable = !cad?.raw && !cad?.pick;
  const cadTool = operation === "reshape" ? "edge" : (operation === "replace" || operation === "draw")
    && layer?.geometryType.includes("Polygon") ? "perimeter" : null;

  function cancelMapEdit() {
    setDrawing(null);
    setTrace(null);
  }

  return <WorkspaceLayout role="editor" initialShare={initialShare}
    map={stylePreview ? <div className="editor-style-preview">
      <button type="button" className="ui-button secondary" onClick={() => setStylePreview(false)}>{labels.returnMap}</button>
      <StyleMap features={sampleFeatures} selected={sampleFeatures[0]?.featureId} sample />
    </div> : <EditMap catalog={catalog} selected={selected} layerId={layerId} scope={scope} preview={current?.preview}
      rules={rules} tolerance={activeSnap ? Number(tolerance) : 0} drawing={drawing}
      box={box} operation={operation} canEdit={Boolean(canEdit && !busy && mapAvailable)} lockedSelection={lockedSelection || formDirty}
      selectedCount={selected.length}
      marker={marker} sketchWkt={formDirty ? liveSketch ?? "" : ""} onSelect={choose} onSketch={onSketch}
      onCancel={cancelMapEdit}
      onClearSelection={clearSelection}
      onBoxToggle={() => { setBox(v => !v); cancelMapEdit(); }}
      onStylePreview={() => { setStylePreview(true); cancelMapEdit(); }}
      onToolSelect={op => {
        if (op !== operation) changeTool(op);
        const isDrawOp = op === "draw" || op === "replace" || op === "multipart" || op === "holes";
        const isLineOp = op === "split" || op === "reshape" || op === "shared";
        if (!isDrawOp && !isLineOp) {
          pendingDrawTool.current = null;
          cancelMapEdit();
          return;
        }
        const needCount = op === "draw" ? 0 : op === "shared" ? 2 : 1;
        const okCount = op === "draw" || (op === "shared" ? selected.length === 2 : selected.length === needCount);
        if (!okCount) {
          pendingDrawTool.current = op;
          cancelMapEdit();
          toast.info(op === "shared" ? labels.selectMore : labels.selectOne);
          return;
        }
        pendingDrawTool.current = null;
        setBox(false);
        setTrace(null);
        if (isLineOp) setDrawing("LineString");
        else setDrawing(layer?.geometryType.includes("Polygon") ? "Polygon" : "LineString");
      }}
      cadTraceControl={cadReady && cadTool ? {
        active: Boolean(trace),
        disabled: busy || !canEdit || Boolean(blocked) || !activeSnap,
        label: cadTool === "edge" ? cadLabels.traceEdge : cadLabels.traceRing,
        longEdge: trace === "long-edge",
        showLongEdge: cadTool === "edge",
        onToggle: () => { setBox(false); setDrawing(null); setTrace(trace ? null : cadTool); },
        onLongEdgeChange: checked => setTrace(checked ? "long-edge" : "edge"),
      } : null}
      cad={cad} trace={trace} onTrace={onTrace} />}
    panel={<div className="pane-inner editor-panel">
      <header className="editor-panel-header">
        <h2>{copy.parcels}</h2>
        <div className="editor-panel-header-actions">
          {selected.length > 0 && (
            <button type="button" className="ui-button secondary" disabled={busy || lockedSelection || formDirty} onClick={clearSelection}>
              {labels.clearSelection}
            </button>
          )}
          <button type="button" className="ui-button secondary" disabled={busy} onClick={reset}>{labels.newDraft}</button>
        </div>
      </header>
      <fieldset className="editor-fieldset" disabled={busy}>
        <FeatureSearch
          onSelect={choose}
          selectedIds={selected.map(item => item.featureId)}
          disabled={lockedSelection || formDirty}
        />
        {selected.length === 1 && (
          <div className="office-tabs" role="tablist" aria-label={copy.details}>
            <button
              type="button"
              role="tab"
              aria-selected={detailsTab === "edit"}
              onClick={() => setDetailsTab("edit")}
            >
              {locale === "ar" ? "التعديل والرسم" : "Edit & Geometry"}
            </button>
            <button
              type="button"
              role="tab"
              aria-selected={detailsTab === "file"}
              onClick={() => setDetailsTab("file")}
            >
              {locale === "ar" ? "ملف القطعة والمستندات" : "Parcel File & Documents"}
            </button>
          </div>
        )}
        {selected.length === 1 && detailsTab === "file" ? (
          <ParcelFile
            key={selected[0].featureId}
            parcel={selected[0]}
            canExport={profile.grants.some(g => g.layerId === selected[0].layerId && g.action === "Export")}
            canUpload={profile.grants.some(g => g.layerId === selected[0].layerId && g.action === "UploadDocument")}
            canOpenDocuments={true}
            canRequestRemoval={true}
            onRemovalRequested={() => void run(async () => {
              const refreshed = await readOffice<FeatureDetails>("features/" + selected[0].featureId);
              setSelected([refreshed]);
            })}
            tab={parcelFileTab}
            onTab={setParcelFileTab}
          />
        ) : (
        <>
        <div className="editor-fields">
          <label>{labels.layer}<select value={layerId} disabled={lockedSelection || selected.length > 0 || formDirty}
            onChange={event => setLayerId(event.target.value)}>
            {catalog.layers.map(item => <option key={item.layerId} value={item.layerId}>{item.label}</option>)}
          </select></label>
          <label>{copy.scope}<select value={scope} disabled={Boolean(saved) || Boolean(current) || formDirty}
            onChange={event => setScopeId(event.target.value)}>
            {!grants.length && <option value="">{labels.none}</option>}
            {grants.map(grant => <option key={grant.scopeId} value={grant.scopeId}>{grant.scopeCode}</option>)}
          </select></label>
        </div>
        {selected.length ? <ul className="editor-selection" aria-label={labels.source}>
          {selected.map(item => <li key={item.featureId}>
            <bdi dir="auto">{item.label}</bdi><bdi dir="ltr" className="technical">v{item.version}</bdi>
            <button type="button" className="ui-button secondary" aria-label={labels.remove + " " + item.label}
              disabled={lockedSelection || formDirty} onClick={() => setSelected(old => old.filter(row => row !== item))}>
              {labels.remove}
            </button>
          </li>)}
        </ul> : <p className="editor-note">{labels.selectHint}</p>}
        <details className="editor-details">
          <summary>{labels.references}</summary>
          <div className="editor-fields">
            {catalog.layers.filter(item => item.srid === 22992).map(item => <label key={item.layerId}>{item.label}
              <select value={rules[item.layerId] ?? "off"} onChange={event => {
                setRules(old => ({ ...old, [item.layerId]: event.target.value as SnapRules[string] })); setSnap(null);
              }}>
                <option value="off">{labels.from}</option><option value="vertex">{labels.vertex}</option>
                <option value="edge">{labels.edge}</option>
              </select>
            </label>)}
            <label>{labels.tolerance}<input type="number" dir="ltr" step="any" min=".0001" max="100" value={tolerance}
              onChange={event => { setTolerance(event.target.value); setSnap(null); }} /></label>
          </div>
        </details>
        <CadReference key={cadOwner + (sourceTicket ?? "")} owner={cadOwner} layer={layerId} scope={scope} onOverlay={setCadOverlay}
          ticketId={sourceTicket} savedAlignment={savedAlignment}
          editing={Boolean(drawing || trace || stylePreview)} />
        <section className="editor-tool" aria-label={labels.editTools}>
          <h3>{labels[operation]}</h3>
          {stale ? <p role="alert">{labels.stale}</p> : canEdit && layer ? <ToolForm operation={operation} layer={layer}
            scope={scope} sources={selected} fields={hydratedFields} snapshot={current} dictionaryData={dictQuery.data} update={update} onPreview={preview}
            onSegment={values => {
              try { const [start, end] = segment(values); update({ toolWkt: "LINESTRING(" + start.join(" ") + "," + end.join(" ") + ")" }); }
              catch (problem) { report(problem); }
            }} onSnap={snapCoordinates} onVertex={(index, point) => {
              update({ index: String(index), vertexX: String(point[0]), vertexY: String(point[1]) });
              setMarker(point);
            }} snap={snap} snapTolerance={Number(tolerance)} snapEnabled={activeSnap && scanLayers.length > 0}
            blocked={blocked} onError={report} /> : isDraft && <p className="editor-note">{labels.storedOnly}</p>}
        </section>
        {current && <Comparison snapshot={current} />}
        {current?.edit && "boundary" in current.edit && isDraft && <label className="editor-confirm">
          <input type="checkbox" checked={current.edit.boundary.confirmed} onChange={event => confirmNeighbors(event.target.checked)} />
          {labels.acknowledge}
        </label>}
        <div className="editor-actions" aria-label={labels.proposal}>
          <button type="button" className="ui-button secondary" disabled={journal.at < (saved ? 1 : 0) || !isDraft}
            onClick={() => navigateHistory(-1)}>{labels.undo}</button>
          <button type="button" className="ui-button secondary" disabled={journal.at >= journal.entries.length - 1 || !isDraft}
            onClick={() => navigateHistory(1)}>{labels.redo}</button>
          {saved && isDraft && <>
            <button type="button" className="ui-button secondary" disabled={dirty || busy || !saved.request.canUndo}
              onClick={() => void run(async () => {
                await applyRequest(await write<Draft>(requestPath(saved.request.requestId) + "/undo", { revision: saved.request.revision }));
              })}>{locale === "ar" ? "التراجع عن حفظ" : "Undo saved edit"}</button>
            <button type="button" className="ui-button secondary" disabled={dirty || busy || !saved.request.canRedo}
              onClick={() => void run(async () => {
                await applyRequest(await write<Draft>(requestPath(saved.request.requestId) + "/redo", { revision: saved.request.revision }));
              })}>{locale === "ar" ? "إعادة تعديل محفوظ" : "Redo saved edit"}</button>
          </>}
          <button type="button" className="ui-button secondary" disabled={!canSave || !dirty}
            onClick={save}>{copy.saveDraft}</button>
          <button type="button" className="ui-button primary" disabled={busy || (!canSubmit && !(canSave && dirty))}
            onClick={saveAndSubmit}>{labels.saveAndSubmit}</button>
        </div>
        {dirty && <p className="editor-note" role="status">{labels.dirty}{formDirty && current ? " · " + labels.saveFirst : ""}</p>}
        {busy && <p className="editor-note" role="status">{copy.loading}</p>}
        {saved && <p className="editor-note">
          <bdi className="technical" dir="ltr">{saved.request.requestId.slice(0, 8)}</bdi>
          {" · "}{labels.savedRevision} {saved.request.revision}{" · "}{labels[saved.request.status as "draft"] ?? saved.request.status}
        </p>}
        {saved && <RequestHistory request={saved.request} openPrevious={id => {
          if (!dirty || window.confirm(labels.discard)) void loadRequest(id);
        }} />}
        {correction && <div className="review-conflict">
          <button type="button" className="ui-button secondary" onClick={() => {
            if (!dirty || window.confirm(labels.discard)) void loadRequest(correction.requestId);
          }}>{workflow.prior} <bdi dir="ltr">{idLabel(correction.requestId)}</bdi></button>
          {correction.decisionReason && <p dir={textDirection(correction.decisionReason)}>{correction.decisionReason}</p>}
        </div>}
        {saved?.request.importDecision && <Link href={jobLink(saved.request.importDecision.jobId)}
          className="ui-button secondary">{importCopy(locale).openJob}</Link>}
        {saved?.request.status === "rejected" && !saved.request.importDecision && <button type="button" className="ui-button secondary"
          onClick={() => revise(true)}>{workflow.amend}</button>}
        {stale && <button type="button" className="ui-button secondary" onClick={() => revise(false)}>{workflow.reopen}</button>}
        {status && <p className="editor-status" role="status">{status}</p>}
        {error && <p className="inline-status" role="alert">{error}</p>}
        <details className="editor-details">
          <summary>{labels.drafts}</summary>
          {requests.error && <p role="alert">{copy.unavailable}</p>}
          {requests.pending && <p role="status">{copy.loading}</p>}
          {requests.data && !mine.length && <p className="editor-note">{labels.noRequests}</p>}
          <ul className="workspace-list">
            {mine.map(item => <li key={item.requestId}>
              <bdi className="technical" dir="ltr">{item.requestId.slice(0, 8)}</bdi>
              <span>{labels[item.status as "draft"] ?? item.status}</span>
              <button type="button" className="ui-button secondary" aria-label={labels.open + " " + item.requestId.slice(0, 8)}
                onClick={() => { if (!dirty || window.confirm(labels.discard)) void loadRequest(item.requestId); }}>{labels.open}</button>
            </li>)}
          </ul>
          {(requestPage > 1 || mine.length === 15) && <div className="editor-pages">
            <button className="ui-button secondary" type="button" disabled={requestPage === 1}
              onClick={() => setRequestPage(requestPage - 1)}>{workflow.previous}</button>
            <bdi dir="ltr">{requestPage}</bdi>
            <button className="ui-button secondary" type="button" disabled={mine.length < 15}
              onClick={() => setRequestPage(requestPage + 1)}>{workflow.next}</button>
          </div>}
        </details>
        </>
        )}
      </fieldset>
    </div>} />;
}

function FeatureSearch({
  onSelect,
  selectedIds,
  disabled,
}: {
  onSelect: (ids: string[], toggle?: boolean) => void;
  selectedIds: string[];
  disabled: boolean;
}) {
  const { locale } = usePreferences();
  const labels = editorCopy(locale);
  const [input, setInput] = useState("");
  const [search, setSearch] = useState({ query: "", page: 1 });
  const results = useOfficeRead<SearchPage>(
    "features?" + new URLSearchParams({
      ...(search.query ? { q: search.query } : {}),
      page: String(search.page),
      pageSize: "12",
    }).toString(),
  );
  function find(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    setSearch({ query: input.trim(), page: 1 });
  }

  return <div className="editor-search">
    <form onSubmit={find}>
      <label htmlFor="editor-search">{labels.search}</label>
      <div className="office-search-input">
        <input id="editor-search" value={input} maxLength={100} dir={textDirection(input)} type="search"
          onChange={event => {
            const val = event.target.value;
            setInput(val);
            if (!val.trim() && search.query) setSearch({ query: "", page: 1 });
          }} />
        <button className="ui-button secondary" type="submit">{labels.searchButton}</button>
      </div>
    </form>
    {results.data && (
      <div className="search-results-heading" style={{ marginBlock: "10px 6px" }}>
        <span>{search.query ? (locale === "ar" ? "نتائج البحث" : "Results") : (locale === "ar" ? "القطع المتاحة" : "Available parcels")}</span>
        <span className="technical"><bdi dir="ltr">{results.data.total}</bdi></span>
      </div>
    )}
    {results.data && !results.data.total && <p className="editor-note">{labels.emptySearch}</p>}
    {results.data && results.data.total > 0 && <>
      <ul className="editor-results">
        {results.data.items.map(item => (
          <li key={item.featureId}>
            <button
              type="button"
              className="ui-button secondary"
              aria-pressed={selectedIds.includes(item.featureId)}
              disabled={disabled}
              onClick={() => onSelect([item.featureId], true)}
            >
              <bdi dir="auto">{item.label}</bdi>
            </button>
          </li>
        ))}
      </ul>
      {results.data.total > 12 && <div className="editor-pages">
        <button type="button" className="ui-button secondary" aria-label={locale === "ar" ? "السابق" : "Previous"}
          disabled={search.page === 1} onClick={() => setSearch({ ...search, page: search.page - 1 })}>‹</button>
        <bdi dir="ltr">{search.page} / {Math.ceil(results.data.total / 12)}</bdi>
        <button type="button" className="ui-button secondary" aria-label={locale === "ar" ? "التالي" : "Next"}
          disabled={search.page * 12 >= results.data.total} onClick={() => setSearch({ ...search, page: search.page + 1 })}>›</button>
      </div>}
    </>}
  </div>;
}
