const paths = {
  logo: "M12 2.5 22 8.2v7.6L12 21.5 2 15.8V8.2L12 2.5Zm0 0v19M2 8.2 12 14l10-5.8M7 5.4l10 5.7v7.5",
  editor: "m5 19-1 1 1-5L16 4a2.8 2.8 0 0 1 4 4L9 19l-4 1m9-14 4 4",
  office: "M4 5h16v15H4zM4 9h16M8 13h8M8 16h5",
  review: "M8 5H5v15h14V5h-3M8 3h8v5H8zM8 14l3 3 5-6",
  admin: "M12 21s7-3 7-10V5l-7-2-7 2v6c0 7 7 10 7 10Zm-3-9 2 2 4-4",
  account: "M5 21v-2a4 4 0 0 1 4-4h6a4 4 0 0 1 4 4v2M16 7a4 4 0 1 1-8 0 4 4 0 0 1 8 0Z",
  messages: "M4 5h16v12H9l-5 4V5Zm4 5h8m-8 3h5",
  logout: "M10 4H5v16h5m6-12 4 4-4 4m-7-4h11",
  language: "M3 6h12m-6-3v3m4 0c-1 5-5 8-9 10m2-7c1 3 3 5 6 6m2 5 4-9 4 9m-7-3h6",
  sun: "M12 2v2m0 16v2M2 12h2m16 0h2M5 5l1.5 1.5m11 11L19 19M5 19l1.5-1.5m11-11L19 5m-2 7a5 5 0 1 1-10 0 5 5 0 0 1 10 0Z",
  moon: "M20 15.5A8.5 8.5 0 0 1 8.5 4 8.5 8.5 0 1 0 20 15.5Z",
  plus: "M12 5v14M5 12h14",
  minus: "M5 12h14",
  fit: "M9 4H4v5m11-5h5v5M4 15v5h5m11-5v5h-5M9 9h6v6H9z",
  panel: "M4 5h16v14H4zM10 5v14",
  close: "m6 6 12 12M18 6 6 18",
  menu: "M4 6h16M4 12h16M4 18h16",
  layers: "m12 3 9 5-9 5-9-5 9-5Zm-9 9 9 5 9-5m-18 4 9 5 9-5",
  target: "M12 2v5m0 10v5M2 12h5m10 0h5m-3 0a7 7 0 1 1-14 0 7 7 0 0 1 14 0Zm-5 0a2 2 0 1 1-4 0 2 2 0 0 1 4 0Z",
  ruler: "m3 16 13-13 5 5L8 21zM7 12l2 2m2-6 2 2m2-6 2 2",
  area: "M4 4h16v16H4zM4 4l16 16M10 4v3m10 3h-3",
  search: "M15 15l6 6m-4-10a6 6 0 1 1-12 0 6 6 0 0 1 12 0Z",
  file: "M6 3h8l4 4v14H6zM14 3v5h4M9 12h6m-6 4h6",
  download: "M12 3v12m-4-4 4 4 4-4M5 16v4h14v-4",
  upload: "M12 15V3M8 7l4-4 4 4M5 16v4h14v-4",
} satisfies Record<string, string>;

export function Icon({ name }: { name: keyof typeof paths }) {
  return <svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor"
    strokeWidth="1.65" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
    <path d={paths[name]} />
  </svg>;
}
