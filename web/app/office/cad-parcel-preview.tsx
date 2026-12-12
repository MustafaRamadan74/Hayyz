"use client";

import dynamic from "next/dynamic";
import { useMemo, useState, type FormEvent } from "react";
import type { CadDrawing } from "../editor/cad";
import { sessionWrite } from "../lib/session-client";
import { usePreferences } from "../preferences";
import { useOfficeRead } from "./data";
import { OfficeDialog } from "./dialog";
import type { DocumentVersion, FeatureDetails } from "./types";

const WorkspaceMap = dynamic(() => import("../workspace-map"), { ssr: false });

export default function CadParcelPreview({ featureId, file, onClose }: {
  featureId: string; file: DocumentVersion; onClose: () => void;
}) {
  const { locale } = usePreferences();
  const ar = locale === "ar";
  const { data: parcel } = useOfficeRead<FeatureDetails>("features/" + featureId);
  const [drawing, setDrawing] = useState<CadDrawing>();
  const [enabled, setEnabled] = useState<string[]>([]);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [srid, setSrid] = useState("22992");
  const [units, setUnits] = useState("m");
  const features = useMemo(() => parcel?.geometry ? [{ featureId, geometry: parcel.geometry }] : [], [featureId, parcel]);
  const layers = useMemo(() => drawing?.layers.filter(layer => enabled.includes(layer.name)), [drawing, enabled]);

  async function load(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    setBusy(true);
    setError("");
    try {
      const query = new URLSearchParams({ sourceSrid: srid, units });
      const result = await sessionWrite<CadDrawing>("cad/references/" + file.documentId + "/" + file.versionNo + "/preview?" + query);
      setDrawing(result);
      setEnabled(result.layers.map(layer => layer.name));
    } catch (error) {
      setError(error instanceof Error ? error.message : (ar ? "تعذرت معاينة الرسم." : "Unable to preview drawing."));
    } finally {
      setBusy(false);
    }
  }

  return <OfficeDialog title={file.title} locked={busy} onClose={onClose}>
    <form className="office-inline-actions" onSubmit={load}>
      <label>{ar ? "إحداثيات مصدر الرسم" : "Drawing source EPSG"} <input type="number" min={1} max={999999} value={srid} required onChange={event => setSrid(event.target.value)} /></label>
      <label>{ar ? "الوحدة" : "Drawing unit"} <select value={units} onChange={event => setUnits(event.target.value)}>
        {["m", "mm", "cm", "ft", "in", "deg"].map(unit => <option key={unit}>{unit}</option>)}
      </select></label>
      <button className="ui-button primary" disabled={busy}>{ar ? "عرض الرسم على الخريطة" : "Overlay CAD on map"}</button>
    </form>
    {error && <p role="alert">{error}</p>}
    {drawing && <fieldset className="office-inline-actions"><legend>{ar ? "طبقات الرسم" : "Drawing layers"}</legend>
      {drawing.layers.map(layer => <label key={layer.name}>
        <input type="checkbox" checked={enabled.includes(layer.name)} onChange={event => {
          const checked = event.target.checked;
          setEnabled(current => checked ? [...current, layer.name] : current.filter(name => name !== layer.name));
        }} /> {layer.name}
      </label>)}
    </fieldset>}
    <div style={{ height: "min(55vh, 560px)", minWidth: "min(75vw, 740px)" }}>
      <WorkspaceMap features={features} cadLayers={layers} />
    </div>
  </OfficeDialog>;
}
