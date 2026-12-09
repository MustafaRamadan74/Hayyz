"use client";

import { useId } from "react";
import type { FormEvent } from "react";
import { usePreferences } from "../preferences";
import { textDirection } from "../lib/workspace";
import type { Dictionary, FeatureDetails, Layer } from "../office/types";
import { useOfficeRead } from "../office/data";
import { editorCopy } from "./copy";
import { managedFields, type Command, type Edit, type Operation, type Point, type Snap, type Snapshot, type Values } from "./model";

export type Fields = Record<string, string>;
type DictionaryField = Dictionary["fields"][number] & { type: string; nullable: boolean };

export function numberField(fields: Fields, key: string, fallback?: number) {
  const raw = fields[key];
  const value = raw?.trim() ? Number(raw) : fallback;
  if (value === undefined || !Number.isFinite(value)) throw new Error(editorCopy("en").invalid);
  return value;
}

export function editableFields(dictionary: Dictionary | undefined) {
  return (dictionary?.fields as DictionaryField[] | undefined ?? []).filter(field => !managedFields.has(field.name)
    && !/geometry|oid|blob|raster|guid/i.test(field.type));
}

export function createEdit(operation: Operation, selected: FeatureDetails[], layer: Layer, scope: string, fields: Fields,
  dictionary: Dictionary | undefined, snapshot: Snapshot | undefined, snap: Snap | null, snapTolerance: number): Edit {
  const n = (key: string, fallback?: number) => numberField(fields, key, fallback);
  const sources = selected.map(feature => ({ featureId: feature.featureId, baseVersion: feature.version }));
  if (operation === "shared") {
    const [first, second] = sources;
    const shared = { operation: "reshape" as const, layerId: layer.layerId, scopeId: scope, srid: layer.srid,
      toolWkt: fields.toolWkt, toleranceMetres: n("anchorTolerance", .05) };
    return { boundary: { confirmed: false, commands: [
      { ...shared, sources: [first], part: n("part", 0), pathToReplace: fields.path ?? "forward" },
      { ...shared, sources: [second], part: n("neighborPart", 0), pathToReplace: fields.neighborPath ?? "reverse" },
    ] } };
  }

  const previous = snapshot?.edit && "command" in snapshot.edit ? snapshot.edit.command : undefined;
  const lastShape = snapshot?.preview.results.find(shape => shape.featureId === sources[0]?.featureId);
  const attrs: Values = { ...previous?.attributes };
  for (const field of editableFields(dictionary)) {
    const key = "attr:" + field.name;
    const value = fields[key];
    if (value === undefined) continue;
    attrs[field.name] = value === "" && field.nullable ? null
      : /int|long|short|double|float|single|numeric|decimal/i.test(field.type) || field.domain ? n(key) : value;
  }
  const command: Command = { operation, layerId: layer.layerId, scopeId: scope, srid: layer.srid,
    sources: operation === "draw" ? [] : sources, attributes: attrs };

  if (operation === "attributes" && previous && lastShape) return { command: { ...previous, attributes: attrs } };
  if (["vertices", "move", "rotate", "reshape", "split"].includes(operation) && lastShape?.geometryWkt)
    command.basisWkt = lastShape.geometryWkt;
  switch (operation) {
    case "draw":
    case "replace":
    case "multipart":
    case "holes":
      command.geometryWkt = fields.geometryWkt;
      break;
    case "split": {
      command.toolWkt = fields.toolWkt ?? (previous?.operation === "split" ? previous.toolWkt : undefined);
      if (previous?.operation === "split") command.basisWkt = previous.basisWkt;
      const businessKey = selected[0].attributes.parcel_number !== undefined ? "parcel_number" : "name";
      if (snapshot?.preview.results.some(result => result.suggestedBusinessId)) {
        const results = snapshot.preview.results.map((shape, index) => ({
          [businessKey]: (fields["partId:" + index] ?? previous?.resultAttributes?.[index]?.[businessKey]
            ?? shape.suggestedBusinessId ?? "").toString().trim(),
        }));
        if (results.some(result => !result[businessKey])) throw new Error(editorCopy("en").invalid);
        command.resultAttributes = results;
      }
      break;
    }
    case "reshape":
      Object.assign(command, { toolWkt: fields.toolWkt, part: n("part", 0),
        pathToReplace: fields.path ?? "forward", toleranceMetres: n("anchorTolerance", .05) });
      break;
    case "move":
      Object.assign(command, { deltaX: n("deltaX"), deltaY: n("deltaY") });
      break;
    case "rotate":
      Object.assign(command, { pivotX: n("pivotX"), pivotY: n("pivotY"), angleDegrees: n("angle") });
      break;
    case "vertices": {
      const action = fields.vertexAction ?? "move";
      command.vertex = { part: n("part", 0), ring: n("ring", 0), index: n("index", 0), action };
      if (action !== "remove") {
        command.vertex.x = n("vertexX");
        command.vertex.y = n("vertexY");
        if (snap) command.vertex.snapTo = { referenceFeatureId: snap.referenceFeatureId, mode: snap.mode,
          expectedVersion: snap.referenceVersion, toleranceMetres: snapTolerance };
      }
      break;
    }
  }
  return { command };
}

export function segment(fields: Fields): [Point, Point] {
  const x = numberField(fields, "startX"), y = numberField(fields, "startY");
  const distance = numberField(fields, "distance"), bearing = numberField(fields, "bearingAngle");
  if (distance <= 0) throw new Error(editorCopy("en").invalid);
  const radians = bearing * Math.PI / 180;
  return [[x, y], [Number((x + distance * Math.sin(radians)).toFixed(4)),
    Number((y + distance * Math.cos(radians)).toFixed(4))]];
}

export function polygonRing(shape: FeatureDetails["geometry"] | undefined, part: number, ring: number): Point[] {
  if (shape?.type === "Polygon") return (shape.coordinates as Point[][])[ring]?.slice(0, -1) ?? [];
  if (shape?.type === "MultiPolygon") return (shape.coordinates as Point[][][])[part]?.[ring]?.slice(0, -1) ?? [];
  return [];
}

export default function ToolForm({ operation, layer, scope, sources, fields, snapshot, dictionaryData, update, onPreview, onSegment,
  onSnap, onVertex, snap, snapTolerance, snapEnabled, blocked, onError }: {
  operation: Operation; layer: Layer; sources: FeatureDetails[]; fields: Fields; snapshot: Snapshot | undefined;
  scope: string; dictionaryData?: Dictionary; snap: Snap | null; snapTolerance: number; onError: (error: unknown) => void;
  update: (patch: Fields) => void; onPreview: (edit: Edit) => void; onSegment: (fields: Fields) => void;
  onSnap: () => void; onVertex: (index: number, point: Point) => void; snapEnabled: boolean; blocked: string;
}) {
  const uid = useId();
  const { locale, copy } = usePreferences();
  const labels = editorCopy(locale);
  const fetchedDict = useOfficeRead<Dictionary>(dictionaryData || blocked ? null : "layers/" + layer.layerId + "/dictionary");
  const dict = dictionaryData ?? fetchedDict.data;
  const available = editableFields(dict);
  const chosen = available.find(field => field.name === (fields.attribute ?? "project_name")) ?? available[0];
  const current = snapshot?.preview.results.find(result => result.featureId === sources[0]?.featureId);
  const isLine = operation === "split" || operation === "reshape" || operation === "shared";
  const isShape = operation === "replace" || operation === "draw" || operation === "multipart" || operation === "holes";
  const businessKey = sources[0]?.attributes.parcel_number !== undefined ? "parcel_number" : "name";
  const vertices = polygonRing(current?.geometry ?? sources[0]?.geometry, Number(fields.part ?? 0), Number(fields.ring ?? 0));
  const area = snapshot?.preview;

  function input(key: string, label: string, defaultValue = "", integer = false) {
    return <label>{label}<input type="number" step={integer ? "1" : "any"} min={integer ? 0 : undefined}
      dir="ltr" value={fields[key] ?? defaultValue} onChange={event => update({ [key]: event.target.value })} /></label>;
  }

  function path(key: string, label: string, initial: string) {
    return <label>{label}<select value={fields[key] ?? initial} onChange={event => update({ [key]: event.target.value })}>
      <option value="forward">{labels.forward}</option><option value="reverse">{labels.reverse}</option>
    </select></label>;
  }

  function attribute(field: DictionaryField, before: unknown, defaultValue: unknown) {
    const key = "attr:" + field.name;
    const value = fields[key] ?? String(defaultValue ?? "");
    const title = field.name === "project_name" ? copy.project : field.label;
    const domains = dict?.domains.filter(domain => domain.domain === field.domain);
    return <label key={key}>{title}
      {domains?.length ? <select value={value} onChange={event => update({ [key]: event.target.value })}>
        {field.nullable && <option value="">—</option>}
        {domains.map(domain => <option key={domain.code} value={domain.code}>{domain.label}</option>)}
      </select> : <textarea rows={1} value={value} dir={textDirection(value)}
        onChange={event => update({ [key]: event.target.value })} />}
      {before != null && <small className="label-muted">{labels.before} <bdi dir="auto">{String(before)}</bdi></small>}
    </label>;
  }

  function preview(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    try {
      onPreview(createEdit(operation, sources, layer, scope, fields, dict, snapshot, snap, snapTolerance));
    } catch (error) { onError(error); }
  }

  if (blocked) return <p className="editor-note">{blocked}</p>;
  return <form className="editor-tool-form" onSubmit={preview}>
    {(isLine || isShape) && <details className="editor-details">
      <summary>{locale === "ar" ? "إحداثيات WKT المتقدمة" : "Advanced WKT Geometry"}</summary>
      <label>{isLine ? labels.lineWkt : labels.shapeWkt}
        <textarea dir="ltr" className="technical" rows={2} value={fields[isLine ? "toolWkt" : "geometryWkt"] ?? ""}
          onChange={event => update({ [isLine ? "toolWkt" : "geometryWkt"]: event.target.value })} />
      </label>
    </details>}
    {isLine && <details className="editor-details">
      <summary>{labels.bearing}</summary>
      <p className="editor-note">{labels.bearingHint}</p>
      <div className="editor-fields">
        {input("startX", labels.startX)}{input("startY", labels.startY)}
        {input("distance", labels.distance)}{input("bearingAngle", labels.bearingAngle)}
      </div>
      <button type="button" className="ui-button secondary" onClick={() => onSegment(fields)}>{labels.useSegment}</button>
    </details>}
    {(operation === "reshape" || operation === "shared") && <>
      <p className="editor-note">{labels.anchors}</p>
      <div className="editor-fields">
        {input("part", labels.part, "0", true)}{path("path", labels.path, "forward")}
        {operation === "shared" && <>{input("neighborPart", labels.neighborPart, "0", true)}
          {path("neighborPath", labels.neighborPath, "reverse")}</>}
        {input("anchorTolerance", labels.anchorTolerance, "0.05")}
      </div>
    </>}
    {operation === "vertices" && <>
      <p className="editor-note">{labels.vertexHint}</p>
      <div className="editor-fields">
        <label>{labels.vertexAction}<select value={fields.vertexAction ?? "move"}
          onChange={event => update({ vertexAction: event.target.value })}>
          <option value="move">{labels.moveVertex}</option><option value="add">{labels.addVertex}</option>
          <option value="remove">{labels.deleteVertex}</option>
        </select></label>
        {input("part", labels.part, "0", true)}{input("ring", labels.ring, "0", true)}
        {input("index", labels.index, "0", true)}
        {vertices.length > 0 && <label>{labels.chooseVertex}
          <select dir="ltr" value={fields.index ?? "0"} onChange={event => {
            const index = Number(event.target.value);
            onVertex(index, vertices[index]);
          }}>
            {vertices.map(([x, y], index) => <option value={index} key={index}>{index} · {x} / {y}</option>)}
          </select>
        </label>}
        {fields.vertexAction !== "remove" && <>{input("vertexX", labels.vertexX)}{input("vertexY", labels.vertexY)}</>}
      </div>
      {fields.vertexAction !== "remove" && <button type="button" className="ui-button secondary" disabled={!snapEnabled}
        onClick={onSnap}>{labels.snapPoint}</button>}
    </>}
    {operation === "move" && <div className="editor-fields">{input("deltaX", labels.deltaX)}{input("deltaY", labels.deltaY)}</div>}
    {operation === "rotate" && <>
      <p className="editor-note">{labels.rotateHint}</p>
      <div className="editor-fields">{input("pivotX", labels.pivotX)}{input("pivotY", labels.pivotY)}{input("angle", labels.angle)}</div>
    </>}
    {(operation === "attributes" || operation === "draw") && <>
      {!dict && fetchedDict.error && <p role="alert">{copy.unavailable}</p>}
      {!dict && fetchedDict.pending && <p role="status">{copy.loading}</p>}
      {chosen && <>
        <label htmlFor={uid + "-attr"}>{labels.attributeField}</label>
        <select id={uid + "-attr"} value={chosen.name} onChange={event => update({ attribute: event.target.value })}>
          {available.map(field => <option key={field.name} value={field.name}>
            {field.name === "project_name" ? copy.project : field.label}
          </option>)}
        </select>
        {attribute(chosen, sources[0]?.attributes[chosen.name],
          current ? current.attributes[chosen.name] : sources[0]?.attributes[chosen.name])}
      </>}
    </>}
    {operation === "merge" && Boolean(area?.attributeConflicts.length) && <>
      <p className="editor-note">{labels.resolve}</p>
      {area?.attributeConflicts.map(name => {
        const field = available.find(item => item.name === name);
        return field && <div key={name}>{attribute(field, sources.map(source => source.attributes[name] ?? "—").join(" / "), "")}</div>;
      })}
    </>}
    {operation === "split" && area?.results.some(shape => shape.suggestedBusinessId) && <>
      <p className="editor-note">{labels.splitHint}</p>
      {area.results.map((shape, index) => <label key={index}>{labels.identifier} {index + 1}
        <input value={fields["partId:" + index] ?? String(shape.attributes[businessKey] ?? shape.suggestedBusinessId ?? "")}
          dir="auto" onChange={event => update({ ["partId:" + index]: event.target.value })} />
      </label>)}
    </>}
    {operation === "archive" && <p className="editor-note">{labels.archiveHint}</p>}
    <button type="submit" className="ui-button secondary" disabled={!dict && fetchedDict.pending}>{labels.ready}</button>
  </form>;
}
