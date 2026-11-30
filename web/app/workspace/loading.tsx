"use client";

import { usePreferences } from "../preferences";

export default function WorkspaceLoading() {
  const { copy } = usePreferences();
  return <main className="workspace-loading" role="status">{copy.loading}</main>;
}
