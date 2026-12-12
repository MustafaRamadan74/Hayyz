const arabic = /[\u0600-\u06FF\u0750-\u077F\u08A0-\u08FF\uFB50-\uFDFF\uFE70-\uFEFF]/u;

export function getTextDirection(text?: string | null): "rtl" | "ltr" {
  return text && arabic.test(text) ? "rtl" : "ltr";
}
