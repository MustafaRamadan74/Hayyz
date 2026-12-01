"use client";

import { usePreferences } from "../preferences";
import { textDirection } from "../lib/workspace";
import { editorCopy } from "./copy";
import { managedFields, type Snapshot } from "./model";

function Value({ value }: { value: unknown }) {
  const text = value == null || value === "" ? "—" : String(value);
  return <bdi dir={textDirection(text)}>{text}</bdi>;
}

export default function Comparison({ snapshot }: { snapshot: Snapshot }) {
  const { locale, copy } = usePreferences();
  const labels = editorCopy(locale);
  const { preview, sources } = snapshot;
  const format = new Intl.NumberFormat(locale, { maximumFractionDigits: 4 });
  const size = (value: number) => <><bdi dir="ltr">{format.format(value)}</bdi>{" "}{labels.areaUnit}</>;
  const total = [preview.beforeAreaSquareMetres, preview.afterAreaSquareMetres];
  const shared = snapshot.edit && "boundary" in snapshot.edit;
  const changed = preview.results.flatMap((shape, index) => {
    const original = sources.find(source => source.featureId === shape.featureId);
    const label = original?.label ?? String(shape.attributes.parcel_number ?? shape.attributes.name
      ?? shape.suggestedBusinessId ?? labels.newPart + " " + (index + 1));
    return Object.entries(shape.attributes).filter(([key, value]) => !managedFields.has(key) && (original
      ? JSON.stringify(original.attributes[key]) !== JSON.stringify(value)
      : key === "parcel_number" || key === "name" || key === "project_name"))
      .map(([key, value]) => ({ id: index + ":" + key, label, name: key === "project_name" ? copy.project : key,
        before: original?.attributes[key], after: value }));
  });
  return <section className="editor-comparison" aria-label={labels.edits}>
    <h3>{labels.compare}</h3>
    <dl className="editor-area">
      {([labels.before, labels.after]).map((label, index) => <div key={label}>
        <dt>{label}</dt><dd>{size(total[index])}</dd>
      </div>)}
    </dl>
    {Boolean(preview.addedAreaSquareMetres || preview.removedAreaSquareMetres) && <dl className="editor-area-delta">
      <div><dt>{labels.areaAdded}</dt><dd>{size(preview.addedAreaSquareMetres ?? 0)}</dd></div>
      <div><dt>{labels.areaRemoved}</dt><dd>{size(preview.removedAreaSquareMetres ?? 0)}</dd></div>
    </dl>}
    {shared && <ul className="editor-pair">
      {sources.map((source, index) => <li key={source.featureId}>
        <bdi dir="auto">{source.label}</bdi>
        <span>{labels.before} {size(preview.sourceAreas[index] ?? 0)}</span>
        <span>{labels.after} {size(preview.results.find(shape => shape.featureId === source.featureId)?.areaSquareMetres ?? 0)}</span>
      </li>)}
    </ul>}
    {!shared && preview.results.length > 1 && <ul className="editor-pair">
      {preview.results.map((shape, index) => <li key={index}>
        <Value value={shape.attributes.parcel_number ?? shape.attributes.name ?? shape.suggestedBusinessId ?? labels.newPart + " " + (index + 1)} />
        <span>{size(shape.areaSquareMetres)}</span>
      </li>)}
    </ul>}
    {changed.length > 0 && <div className="editor-table">
      <table>
        <thead><tr><th scope="col">{labels.attributes}</th><th scope="col">{labels.before}</th><th scope="col">{labels.after}</th></tr></thead>
        <tbody>{changed.map(row => <tr key={row.id}>
          <th scope="row">{(shared || preview.results.length > 1) && <><Value value={row.label} />{" · "}</>}{row.name}</th>
          <td><Value value={row.before} /></td><td className="saved-value"><Value value={row.after} /></td>
        </tr>)}</tbody>
      </table>
    </div>}
    {preview.messages.length > 0 && <details className="editor-details" open>
      <summary>{labels.warnings}</summary>
      <ul className="editor-warnings">
        {preview.messages.map(message => <li key={message.code}>
          {message.code === "overlap" && message.areaSquareMetres !== undefined ?
            <>{labels.overlapArea} {size(message.areaSquareMetres)}</> :
            message.code === "splitIdentifiers" ? labels.splitHint : message.message}
        </li>)}
      </ul>
    </details>}
  </section>;
}
