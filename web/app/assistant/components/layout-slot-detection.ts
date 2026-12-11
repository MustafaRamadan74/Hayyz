import type { LayoutSlot } from "../types";

export function detectLayoutSlots(image: HTMLImageElement, anchors: LayoutSlot[]): LayoutSlot[] {
  const scale = 360 / Math.max(image.naturalWidth, image.naturalHeight);
  const canvas = document.createElement("canvas");
  const width = canvas.width = Math.round(image.naturalWidth * scale);
  const height = canvas.height = Math.round(image.naturalHeight * scale);
  const ctx = canvas.getContext("2d", { willReadFrequently: true });
  if (!ctx || Math.min(width, height) < 32) return anchors;
  ctx.fillStyle = "white";
  ctx.fillRect(0, 0, width, height);
  ctx.drawImage(image, 0, 0, width, height);
  const pixels = ctx.getImageData(0, 0, width, height).data;

  function edgeNear(anchor: number, start: number, end: number, vertical: boolean): number {
    const axisSize = vertical ? width : height;
    const reach = Math.round(axisSize * 0.04);
    const stride = vertical ? 4 : width * 4;
    const lineStride = vertical ? width * 4 : 4;
    let best = Math.round(anchor);
    let bestScore = 0.65;
    for (let pos = Math.max(2, best - reach); pos <= Math.min(axisSize - 3, anchor + reach); pos++) {
      let hits = 0;
      let samples = 0;
      for (let along = Math.ceil(start); along < end; along += 2) {
        const a = (pos - 2) * stride + along * lineStride;
        const b = a + 4 * stride;
        const contrast = Math.abs(pixels[a] - pixels[b]) + Math.abs(pixels[a + 1] - pixels[b + 1]) + Math.abs(pixels[a + 2] - pixels[b + 2]);
        if (contrast >= 48) hits++;
        samples++;
      }
      const score = hits / samples - Math.abs(pos - anchor) * 0.005;
      if (score > bestScore) {
        bestScore = score;
        best = pos;
      }
    }
    return best;
  }

  return anchors.map(anchor => {
    const x = anchor.xPct * width / 100;
    const y = anchor.yPct * height / 100;
    const w = anchor.wPct * width / 100;
    const h = anchor.hPct * height / 100;
    const left = edgeNear(x, y + h * 0.2, y + h * 0.8, true);
    const right = edgeNear(x + w, y + h * 0.2, y + h * 0.8, true);
    const top = edgeNear(y, x + w * 0.2, x + w * 0.8, false);
    const bottom = edgeNear(y + h, x + w * 0.2, x + w * 0.8, false);
    if (right - left < width * 0.02 || bottom - top < height * 0.02) return anchor;

    // The most common interior color avoids sampling printed characters or lines as the mask.
    const colors = new Map<number, number>();
    let dominant = 0xffffff;
    for (let row = Math.ceil(top + (bottom - top) * 0.15); row < bottom; row += 2) {
      for (let col = Math.ceil(left + (right - left) * 0.15); col < right; col += 2) {
        const offset = (row * width + col) * 4;
        const color = (pixels[offset] << 16) | (pixels[offset + 1] << 8) | pixels[offset + 2];
        colors.set(color, (colors.get(color) ?? 0) + 1);
        if (colors.get(color)! > (colors.get(dominant) ?? 0)) dominant = color;
      }
    }
    return {
      ...anchor,
      xPct: left / width * 100,
      yPct: top / height * 100,
      wPct: (right - left) / width * 100,
      hPct: (bottom - top) / height * 100,
      maskBackgroundColor: `#${dominant.toString(16).padStart(6, "0")}`,
    };
  });
}
