"use client";

import { toast as cadToast } from "sonner";
import { sessionWrite as cadSessionWrite } from "../lib/session-client";

import { useEffect, useMemo, useState } from "react";
import { sessionPost, sessionUpload } from "../lib/session-client";
import { useOfficeRead } from "../office/data";
import { usePreferences } from "../preferences";
import { alignCad, drawingUnits, type CadAlignment, type CadDrawing, type CadLayer, type CadOverlay, type DrawingUnit } from "./cad";
import { cadCopy } from "./cad-copy";
import { editorCopy } from "./copy";
import type { Point, SnapRules } from "./model";

type Controls = [string, string, string, string];
type Pick = { side: "cad" | "grid"; index: 0 | 2 };
type StoredSource = { documentId: string; versionNo: number; originalFilename: string };
type CadLibraryItem = {
  documentId: string;
  versionNo: number;
  ticketId: string | null;
  title: string;
  originalFilename: string;
  fileExtension: string;
  sizeBytes: number;
  uploadedAt: string;
  uploadedBy: string;
  isMaster: boolean;
  isLinked: boolean;
  linkedParcels: string[];
};
const blank: Controls = ["", "", "", ""];
const noLayers: CadLayer[] = [];

function points(values: Controls): [Point, Point] | null {
  if (values.some(value => !value.trim() || !Number.isFinite(Number(value)) || Math.abs(Number(value)) > 1e10)) return null;
  return [[Number(values[0]), Number(values[1])], [Number(values[2]), Number(values[3])]];
}

export default function CadReference({ owner, layer, scope, onOverlay, editing, ticketId, featureId, savedAlignment, pasteTargets }: {
  owner: string; layer: string; scope: string; onOverlay: (overlay: CadOverlay | undefined) => void; editing: boolean;
  ticketId?: string; featureId?: string; savedAlignment?: CadAlignment;
  pasteTargets: { layerId: string; scopeId: string; label: string }[];
}) {
  const { locale } = usePreferences();
  const labels = cadCopy(locale);
  const snaps = editorCopy(locale);
  const [sourceMode, setSourceMode] = useState<"database" | "device">("database");
  const [file, setFile] = useState<File>();
  const [document, setDocument] = useState<CadDrawing>();
  const [aligned, setAligned] = useState<CadLayer[]>();
  const [enabled, setEnabled] = useState<string[]>([]);
  const [method, setMethod] = useState<"local" | "epsg">("local");
  const [units, setUnits] = useState("");
  const [epsg, setEpsg] = useState("");
  const [cad, setCad] = useState<Controls>(blank);
  const [grid, setGrid] = useState<Controls>(blank);
  const [visible, setVisible] = useState(true);
  const [opacity, setOpacity] = useState(70);
  const [snap, setSnap] = useState<SnapRules[string]>("off");
  const [raw, setRaw] = useState(false);
  const [fit, setFit] = useState(0);
  const [pick, setPick] = useState<Pick>();
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(false);
  const [savingDb, setSavingDb] = useState(false);
  const [loadedSource, setLoadedSource] = useState<StoredSource>();
  const library = useOfficeRead<CadLibraryItem[]>(
    "cad/references/library" + (featureId ? "?featureId=" + encodeURIComponent(featureId) : ""),
  );

  const [pasteLayer, setPasteLayer] = useState("");
  const [pickingPaths, setPickingPaths] = useState(false);
  const [selectedPaths, setSelectedPaths] = useState<string[]>([]);
  const destination = pasteTargets.find(item => item.layerId === pasteLayer) ?? pasteTargets[0];
  const ar = locale === "ar";

  async function pasteSpecial() {
    if (!destination || !aligned || !selectedPaths.length) return;
    const selected = new Set(selectedPaths);
    const paths = layers.flatMap(item => item.paths.filter((path, i) =>
      path.length >= 2 && selected.has(JSON.stringify([item.name, i]))));
    if (!paths.length) return;
    setSavingDb(true);
    try {
      const wkt = "MULTILINESTRING(" + paths.map(path => "(" + path.map(([x, y]) => x + " " + y).join(",") + ")").join(",") + ")";
      const body = { scopeId: destination.scopeId, layerId: destination.layerId, wkt };
      const polygon = await cadSessionWrite<{ wkt: string }>("cad/references/polygonize", body);
      const created = await cadSessionWrite<{ requestId: string }>("review/requests", {
        scopeId: destination.scopeId,
        items: [{
          layerId: destination.layerId, operation: "create", geometryWkt: polygon.wkt, srid: 22992,
          attributes: destination.layerId === "cp_parcel"
            ? { parcel_number: "CAD-" + crypto.randomUUID().slice(0, 8), district_name: "New Administrative Capital" } : {},
        }],
      });
      location.assign("/workspace/editor?draft=" + encodeURIComponent(created.requestId));
    } catch (error) {
      cadToast.error(error instanceof Error ? error.message : labels.uploadError);
    } finally {
      setSavingDb(false);
    }
  }
  const ticket = useOfficeRead<{ sources: StoredSource[] }>(
    ticketId ? "tickets/" + ticketId : null);
  const stored = ticket.data?.sources.find(source => /\.(dxf|dwg)$/i.test(source.originalFilename));
  const savedSource = ticket.data?.sources.find(source =>
    source.documentId === savedAlignment?.documentId && source.versionNo === savedAlignment?.versionNo);

  const display = raw ? document?.layers ?? noLayers : aligned ?? noLayers;
  const layers = useMemo(() => display.filter(item => enabled.includes(item.name)), [display, enabled]);
  const alignment = useMemo<CadAlignment | undefined>(() => {
    if (!loadedSource || !aligned || enabled.length===0) return undefined;
    return { documentId: loadedSource.documentId, versionNo: loadedSource.versionNo, method, units, layers: enabled,
      ...(method === "epsg" ? { sourceSrid: Number(epsg) } : { cadPoints: cad.map(Number), gridPoints: grid.map(Number) }) };
  }, [loadedSource,aligned,method,units,enabled,epsg,cad,grid]);

  useEffect(() => {
    function point([x, y]: Point) {
      if (!pick) return;
      const update = pick.side === "cad" ? setCad : setGrid;
      update(old => {
        const values = [...old] as Controls;
        values[pick.index] = String(x);
        values[pick.index + 1] = String(y);
        return values;
      });
      setPick(undefined);
      setAligned(undefined);
    }
    onOverlay(document ? { owner, layers, raw, visible: raw || visible, opacity: raw ? 1 : opacity / 100,
      snap: raw ? "off" : snap, fit, pick: pick ? { point } : null, source: loadedSource, alignment,
      selection: pickingPaths && !raw ? {
        keys: selectedPaths,
        toggle: key => setSelectedPaths(current => current.includes(key) ? current.filter(item => item !== key) : [...current, key]),
      } : undefined } : undefined);
  }, [owner, document, layers, raw, visible, opacity, snap, fit, pick, loadedSource, alignment, onOverlay, pickingPaths, selectedPaths]);

  async function read(source: File | undefined, projected: boolean, version?: StoredSource, projection?: { epsg: string; units: string }) {
    if (version) {
      const query = projected ? "?" + new URLSearchParams({ sourceSrid: projection?.epsg ?? epsg, units: projection?.units ?? units }) : "";
      const path = ticketId
        ? "tickets/" + ticketId + "/sources/" + version.documentId + "/versions/" + version.versionNo + "/cad-preview" + query
        : "cad/references/" + version.documentId + "/" + version.versionNo + "/preview" + query;
      const response = await sessionPost(path);
      if (response.ok) return response.json() as Promise<CadDrawing>;
      const problem = await response.json().catch(() => null);
      throw new Error(problem?.title ?? labels.uploadError);
    }
    if (!source) throw new Error(labels.uploadError);
    const form = new FormData();
    form.set("file", source);
    form.set("layerId", layer);
    form.set("scopeId", scope);
    if (projected) {
      form.set("sourceSrid", epsg);
      form.set("units", units);
    }
    const response = await sessionUpload("cad/references", form, crypto.randomUUID());
    if (response.ok) return response.json() as Promise<CadDrawing>;
    const problem = await response.json().catch(() => null);
    throw new Error(problem?.title ?? labels.uploadError);
  }

  async function openSaved() {
    if (!savedSource || !savedAlignment || busy) return;
    setBusy(true);
    setError("");
    try {
      const loaded = await read(undefined,false,savedSource);
      const storedCad = savedAlignment.cadPoints?.map(String) as Controls | undefined;
      const storedGrid = savedAlignment.gridPoints?.map(String) as Controls | undefined;
      let restored: CadLayer[];
      if (savedAlignment.method === "epsg") {
        restored = (await read(undefined,true,savedSource, {
          epsg:String(savedAlignment.sourceSrid), units:savedAlignment.units,
        })).layers;
      } else {
        const from = storedCad && points(storedCad), to = storedGrid && points(storedGrid);
        if (!from || !to || !(savedAlignment.units in drawingUnits)) throw new Error(labels.coordinatesRequired);
        const transformed = alignCad(loaded.layers,savedAlignment.units as DrawingUnit,from,to);
        if (!Array.isArray(transformed)) throw new Error(labels.outOfRange);
        restored = transformed;
      }
      setDocument(loaded);
      setLoadedSource(savedSource);
      setMethod(savedAlignment.method);
      setUnits(savedAlignment.units);
      setEpsg(savedAlignment.sourceSrid?.toString() ?? "");
      setCad(storedCad ?? blank);
      setGrid(storedGrid ?? blank);
      setEnabled(savedAlignment.layers);
      setAligned(restored);
      setVisible(true);
      setRaw(false);
      setPick(undefined);
      setFit(value=>value+1);
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : labels.uploadError);
    } finally {
      setBusy(false);
    }
  }

  async function loadStoredDrawing(target: StoredSource) {
    if (busy) return;
    setBusy(true);
    setError("");
    try {
      const loaded = await read(undefined, false, target);
      setLoadedSource(target);
      setFile(undefined);
      setDocument(loaded);
      setEnabled(loaded.layers.map(item => item.name));
      const inEgyptRedBelt = loaded.layers.some(layerItem =>
        layerItem.paths.some(path =>
          path.some(([x, y]) => Number.isFinite(x) && Number.isFinite(y)
            && x >= 200000 && x <= 1000000 && y >= 700000 && y <= 1000000)));
      if (inEgyptRedBelt) {
        setMethod("epsg");
        setUnits(loaded.declaredUnits ?? "m");
        setEpsg("22992");
        setAligned(loaded.layers);
        setFit(v => v + 1);
      } else {
        setAligned(undefined);
        setUnits(loaded.declaredUnits ?? "");
      }
      setCad(blank);
      setGrid(blank);
      setRaw(false);
      setVisible(true);
      setPick(undefined);
    } catch (err) {
      setError(err instanceof Error ? err.message : labels.uploadError);
    } finally {
      setBusy(false);
    }
  }

  async function upload() {
    if ((!file && !stored) || busy) return;
    if (stored && !file) {
      await loadStoredDrawing(stored);
      return;
    }
    setBusy(true);
    setError("");
    try {
      const loaded = await read(file, false, undefined);
      setLoadedSource(undefined);
      setDocument(loaded);
      setEnabled(loaded.layers.map(item => item.name));
      const inEgyptRedBelt = loaded.layers.some(layerItem =>
        layerItem.paths.some(path =>
          path.some(([x, y]) => Number.isFinite(x) && Number.isFinite(y)
            && x >= 200000 && x <= 1000000 && y >= 700000 && y <= 1000000)));
      if (inEgyptRedBelt) {
        setMethod("epsg");
        setUnits(loaded.declaredUnits ?? "m");
        setEpsg("22992");
        setAligned(loaded.layers);
        setFit(v => v + 1);
      } else {
        setAligned(undefined);
        setUnits(loaded.declaredUnits ?? "");
      }
      setCad(blank);
      setGrid(blank);
      setRaw(false);
      setVisible(true);
      setPick(undefined);
    } catch (error) {
      setError(error instanceof Error ? error.message : labels.uploadError);
    } finally { setBusy(false); }
  }

  async function align() {
    if (!document || (!file && !loadedSource) || busy) return;
    setError("");
    if (!units) { setError(labels.sourceRequired); return; }
    if (method === "local") {
      const source = points(cad), target = points(grid);
      if (!source || !target) { setError(labels.coordinatesRequired); return; }
      if (!(units in drawingUnits)) { setError(labels.sourceRequired); return; }
      const result = alignCad(document.layers, units as DrawingUnit, source, target);
      if (result === "coincident") { setError(labels.coincident); return; }
      if (result === "units") { setError(labels.unitMismatch); return; }
      if (result === "outside") { setError(labels.outOfRange); return; }
      setAligned(result);
    } else {
      if (!/^[1-9][0-9]{0,5}$/.test(epsg)) { setError(labels.epsgRequired); return; }
      setBusy(true);
      try {
        setAligned((await read(file, true, loadedSource)).layers);
      } catch (error) {
        setError(error instanceof Error ? error.message : labels.uploadError);
        return;
      } finally { setBusy(false); }
    }
    setRaw(false);
    setVisible(true);
    setPick(undefined);
  }

  function coordinates(side: Pick["side"], values: Controls) {
    const update = side === "cad" ? setCad : setGrid;
    const label = side === "cad" ? labels.cadPoint : labels.gridPoint;
    return ([0, 2] as const).map((index, order) => <fieldset key={index} className="cad-pair">
      <legend>{label} {order + 1}</legend>
      {([labels.east, labels.north]).map((axis, column) => <label key={axis}>{axis}
        <input dir="ltr" inputMode="decimal" type="number" step="any" aria-label={label + " " + (order + 1) + " " + axis}
          value={values[index + column]} onChange={event => {
            update(values.map((value, i) => i === index + column ? event.target.value : value) as Controls);
            setAligned(undefined);
          }} />
      </label>)}
      <button className="ui-button secondary" type="button" aria-label={(side === "cad" ? labels.captureCad : labels.capture) + " " + (order + 1)}
        onClick={() => { setRaw(side === "cad"); setPick({ side, index }); if (side === "cad") setFit(old => old + 1); }}>
        {side === "cad" ? labels.captureCad : labels.capture}
      </button>
    </fieldset>);
  }

  return <details className="editor-details cad-reference">
    <summary>{labels.cad}</summary>
    <fieldset disabled={!scope || busy || editing} className="editor-fieldset">
      {!stored && (
        <div style={{ display: "flex", gap: "6px", flexWrap: "wrap", marginBlockEnd: "6px" }}>
          <button
            type="button"
            className={sourceMode === "database" ? "ui-button primary" : "ui-button secondary"}
            aria-pressed={sourceMode === "database"}
            style={{ minBlockSize: "32px", padding: "4px 10px", fontSize: ".8rem" }}
            onClick={() => setSourceMode("database")}
          >
            {locale === "ar" ? "من قاعدة البيانات" : "From Database"}
          </button>
          <button
            type="button"
            className={sourceMode === "device" ? "ui-button primary" : "ui-button secondary"}
            aria-pressed={sourceMode === "device"}
            style={{ minBlockSize: "32px", padding: "4px 10px", fontSize: ".8rem" }}
            onClick={() => setSourceMode("device")}
          >
            {locale === "ar" ? "من الجهاز" : "From Device"}
          </button>
        </div>
      )}

      {stored ? (
        <div className="cad-actions">
          <span><bdi>{stored.originalFilename} · v{stored.versionNo}</bdi></span>
          <button className="ui-button secondary" type="button" onClick={() => void upload()}>{labels.read}</button>
        </div>
      ) : sourceMode === "database" ? (
        <div style={{ display: "grid", gap: "6px" }}>
          <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", gap: "6px" }}>
            <span className="editor-note">
              {locale === "ar" ? "ملفات CAD المرفوعة في النظام" : "CAD drawings available in system"}
            </span>
            <button
              type="button"
              className="ui-button secondary"
              style={{ minBlockSize: "28px", padding: "3px 8px", fontSize: ".75rem" }}
              onClick={() => library.retry()}
            >
              {locale === "ar" ? "تحديث" : "Refresh"}
            </button>
          </div>
          {library.pending && !library.data && <p className="editor-note">{labels.reading}</p>}
          {library.data && library.data.length === 0 && (
            <p className="editor-note">
              {locale === "ar" ? "لا توجد ملفات DWG/DXF في قاعدة البيانات." : "No DWG/DXF CAD files found in database."}
            </p>
          )}
          {library.data && library.data.length > 0 && (
            <ul className="cad-library-list" style={{ maxBlockSize: "190px", overflowY: "auto" }}>
              {library.data.map(item => {
                const active = loadedSource?.documentId === item.documentId && loadedSource.versionNo === item.versionNo;
                return (
                  <li key={`${item.documentId}:${item.versionNo}`} style={{ display: "grid", gap: "4px", padding: "7px 8px" }}>
                    <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", gap: "6px" }}>
                      <strong dir="auto" style={{ fontSize: ".82rem" }}>{item.title || item.originalFilename}</strong>
                      <div style={{ display: "flex", gap: "4px", alignItems: "center" }}>
                        {item.isLinked && (
                          <span className="record-state active-state" style={{ fontSize: ".7rem" }}>
                            {locale === "ar" ? "مرتبط بهذه القطعة" : "Linked to this parcel"}
                          </span>
                        )}
                        {!item.isLinked && item.isMaster && (
                          <span className="record-state" style={{ fontSize: ".7rem" }}>
                            {locale === "ar" ? "مخطط عام" : "Master"}
                          </span>
                        )}
                      </div>
                    </div>
                    <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", gap: "6px" }}>
                      <span className="editor-note" style={{ fontSize: ".74rem" }}>
                        <bdi dir="ltr">{item.originalFilename}</bdi> · {(item.sizeBytes / 1024).toFixed(1)} KiB · {item.uploadedBy}
                      </span>
                      <button
                        type="button"
                        className={active ? "ui-button primary" : "ui-button secondary"}
                        style={{ minBlockSize: "28px", padding: "3px 9px", fontSize: ".75rem" }}
                        onClick={() => void loadStoredDrawing({
                          documentId: item.documentId,
                          versionNo: item.versionNo,
                          originalFilename: item.originalFilename,
                        })}
                      >
                        {active ? (locale === "ar" ? "محمّل" : "Loaded") : (locale === "ar" ? "تحميل" : "Load")}
                      </button>
                    </div>
                  </li>
                );
              })}
            </ul>
          )}
        </div>
      ) : (
        <div className="cad-actions">
          <label>{labels.file}<input type="file" accept=".dxf,.dwg" onChange={event => {
            setFile(event.target.files?.[0]); setLoadedSource(undefined); setDocument(undefined); setAligned(undefined); setRaw(false); setPick(undefined); setError("");
          }} /></label>
          <button className="ui-button secondary" type="button" disabled={!file} onClick={() => void upload()}>{labels.read}</button>
        </div>
      )}

      {savedSource && <div className="cad-actions"><button className="ui-button secondary" type="button" onClick={() => void openSaved()}>
        {locale === "ar" ? "فتح المحاذاة المحفوظة" : "Open saved alignment"} <bdi>v{savedSource.versionNo}</bdi></button></div>}
      <p className="editor-note">{labels.formats}</p>
      {document && <>
        <div className="cad-status"><bdi dir="ltr" className="technical">{document.format}</bdi>
          <span>{aligned ? labels.aligned : labels.pending}</span>
        </div>
        {document.ignored > 0 && <p className="editor-note">{labels.exported} <bdi dir="ltr">{document.ignored}</bdi></p>}
        <div className="editor-fields">
          <label>{labels.alignment}<select value={method} onChange={event => {
            setMethod(event.target.value === "epsg" ? "epsg" : "local");
            if (event.target.value === "local" && units === "deg") setUnits("");
            setAligned(undefined); setPick(undefined);
          }}><option value="local">{labels.local}</option><option value="epsg">{labels.epsg}</option></select></label>
          <label>{labels.units}<select value={units} onChange={event => { setUnits(event.target.value); setAligned(undefined); }}>
            <option value="">{labels.chooseUnits}</option>
            {(Object.keys(drawingUnits) as DrawingUnit[]).map(unit => <option key={unit} value={unit}>{labels[unit]}</option>)}
            {method === "epsg" && <option value="deg">{labels.deg}</option>}
          </select></label>
          {method === "epsg" && <label>{labels.sourceEpsg}<input dir="ltr" type="number" min="1" max="999999"
            value={epsg} onChange={event => { setEpsg(event.target.value); setAligned(undefined); }} /></label>}
        </div>
        {method === "local" && <>
          <p className="editor-note">{labels.pointsHint}</p>
          <div className="cad-control-points">{coordinates("cad", cad)}{coordinates("grid", grid)}</div>
        </>}
        <div className="cad-actions">
          <button className="ui-button primary" type="button" onClick={() => void align()}>{labels.apply}</button>
          {destination && aligned && !raw && <>
            <button className="ui-button secondary" type="button" aria-pressed={pickingPaths}
              onClick={() => { setPickingPaths(value => !value); setSelectedPaths([]); }}>
              {ar ? "تحديد خطوط CAD" : "Select CAD lines"}
            </button>
            {pickingPaths && <>
              <label>{ar ? "طبقة الوجهة" : "Destination feature class"}
                <select value={destination.layerId} onChange={event => setPasteLayer(event.target.value)}>
                  {pasteTargets.map(item => <option key={item.layerId} value={item.layerId}>{item.label}</option>)}
                </select>
              </label>
              <button className="ui-button primary" type="button" disabled={savingDb || !selectedPaths.length}
                onClick={() => void pasteSpecial()}>{ar ? "لصق خاص" : "Paste Special"} ({selectedPaths.length})</button>
            </>}
          </>}
          <button className="ui-button secondary" type="button" onClick={() => {
            setRaw(!raw); setPick(undefined);
          }}>{raw ? labels.doneRaw : labels.showRaw}</button>
          <button className="ui-button secondary" type="button" disabled={!layers.length}
            onClick={() => setFit(old => old + 1)}>{labels.fit}</button>
          {pick && <button className="ui-button secondary" type="button" onClick={() => setPick(undefined)}>
            {labels.cancelPick}
          </button>}
        </div>
        <fieldset className="cad-layers"><legend>{labels.layers}</legend>
          {document.layers.map(item => <label key={item.name}>
            <input type="checkbox" checked={enabled.includes(item.name)}
              onChange={event => setEnabled(old => event.target.checked ? [...old, item.name] : old.filter(name => name !== item.name))} />
            <bdi dir="auto">{item.name}</bdi>
          </label>)}
        </fieldset>
        <div className="editor-fields">
          <label className="cad-check">
            <input type="checkbox" checked={visible} disabled={raw} onChange={event => setVisible(event.target.checked)} />{labels.show}
          </label>
          <label>{labels.opacity}<input type="range" min="10" max="100" step="5" value={opacity} disabled={raw}
            onChange={event => setOpacity(event.target.valueAsNumber)} /></label>
          <label>{labels.snap}<select value={snap} disabled={raw || !aligned || !visible}
            onChange={event => setSnap(event.target.value as SnapRules[string])}>
            <option value="off">{snaps.from}</option><option value="vertex">{snaps.vertex}</option><option value="edge">{snaps.edge}</option><option value="intersection">{snaps.intersection}</option>
          </select></label>
        </div>
      </>}
    </fieldset>
    {busy && <p className="editor-note" role="status">{labels.reading}</p>}
    {error && <p className="editor-note" role="alert">{error}</p>}
  </details>;
}
