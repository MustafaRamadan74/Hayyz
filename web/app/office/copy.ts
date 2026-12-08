import type { Locale } from "../lib/workspace";

const en = {
  search: "Search parcels", searchSubmit: "Search", searchHint: "Parcel number, project or district…",
  results: "Search results", noResults: "No accessible parcels match this search.", searchStart: "Search across your scope or select a parcel on the map.",
  previous: "Previous page", next: "Next page", parcels: "Parcel details", selectParcel: "Select a parcel to open its file.",
  attributes: "Attributes", documents: "Documents", sheets: "Sheets", history: "History",
  noDocuments: "No documents attached", noSheets: "No linked sheet rows", noHistory: "No recorded approvals",
  exportOptions: "Export parcel", pdf: "Open PDF", download: "Download", preview: "Preview", openTab: "Open in new tab",
  downloadPdf: "Download PDF", csv: "Download CSV", geojson: "Download GeoJSON",
  uploadDocument: "Upload document", addVersion: "Add version", version: "Version", versions: "Version history",
  title: "Document title", date: "Document date (optional)", file: "File", fileHint: "PDF, XLSX, JPG, or PNG up to 25 MiB.",
  uploaded: "Uploaded", upload: "Upload", uploading: "Uploading…", uploadDone: "Document saved.",
  uploadDenied: "You do not have permission to upload here.", uploadSize: "This file exceeds the attachment size limit.",
  uploadType: "Use a valid PDF, XLSX, JPG, or PNG file.", uploadError: "The upload could not be saved. Try again.",
  exportError: "The PDF could not be generated. Try again.", rendering: "Preparing PDF…", pdfPreview: "Parcel PDF",
  close: "Close", cancel: "Cancel", loading: "Loading…", retry: "Retry", loadError: "Could not load this information.",
  disabledGeometry: "This parcel has no map geometry.", focusParcel: "Zoom to parcel", fullExtent: "Full extent",
  layers: "Layers", opacity: "Opacity", showGrid: "Show local grid", layerLoadError: "Some layers could not be loaded.",
  extentError: "Could not load the visible extent.", basemap: "Local survey grid", distance: "Measure distance", area: "Measure area",
  clearMeasure: "Clear measurement", measurementHint: "Click points and double-click to finish.", measurements: "Measurement",
  row: "Row", source: "Source sheet", approvedAt: "Approved", changes: "Changes",
  created: "Created", updated: "Updated", split: "Split", merge: "Merged", archived: "Archived",
  cp_parcel: "Parcels", au_cluster: "Clusters", au_setback_area: "Setback areas",
  au_gross_land_area: "Gross land areas", au_district_project: "District projects",
} as const;

const ar: Record<keyof typeof en, string> = {
  search: "البحث عن قطعة", searchSubmit: "بحث", searchHint: "رقم القطعة أو المشروع أو الحي…",
  results: "نتائج البحث", noResults: "لا توجد قطع متاحة تطابق البحث.", searchStart: "ابحث في نطاقك أو حدّد قطعة من الخريطة.",
  previous: "الصفحة السابقة", next: "الصفحة التالية", parcels: "تفاصيل القطعة", selectParcel: "حدّد قطعة لفتح ملفها.",
  attributes: "الصفات", documents: "المستندات", sheets: "الشيتات", history: "السجل",
  noDocuments: "لا توجد مستندات مرفقة", noSheets: "لا توجد صفوف شيتات مرتبطة", noHistory: "لا توجد اعتمادات مسجّلة",
  exportOptions: "تصدير بطاقة القطعة", pdf: "فتح PDF", download: "تنزيل", preview: "معاينة", openTab: "فتح في تبويب جديد",
  downloadPdf: "تنزيل PDF", csv: "تنزيل CSV", geojson: "تنزيل GeoJSON",
  uploadDocument: "رفع مستند", addVersion: "إضافة إصدار", version: "الإصدار", versions: "سجل الإصدارات",
  title: "عنوان المستند", date: "تاريخ المستند (اختياري)", file: "الملف", fileHint: "PDF أو XLSX أو JPG أو PNG بحد ٢٥ ميبي بايت.",
  uploaded: "تاريخ الرفع", upload: "رفع", uploading: "جارٍ الرفع…", uploadDone: "تم حفظ المستند.",
  uploadDenied: "حسابك لا يملك صلاحية الرفع هنا.", uploadSize: "حجم الملف أكبر من الحد المسموح.",
  uploadType: "استخدم ملف PDF أو XLSX أو JPG أو PNG صالح.", uploadError: "تعذّر حفظ الملف. جرّب تاني.",
  exportError: "تعذّر إنشاء PDF. جرّب تاني.", rendering: "جارٍ إعداد PDF…", pdfPreview: "بطاقة القطعة PDF",
  close: "إغلاق", cancel: "إلغاء", loading: "جارٍ التحميل…", retry: "إعادة المحاولة", loadError: "تعذّر تحميل البيانات.",
  disabledGeometry: "القطعة دي مفيش لها هندسة على الخريطة.", focusParcel: "تكبير على القطعة", fullExtent: "المدى الكامل",
  layers: "الطبقات", opacity: "الشفافية", showGrid: "عرض الشبكة المحلية", layerLoadError: "تعذّر تحميل بعض الطبقات.",
  extentError: "تعذّر تحديد مدى الطبقات المتاحة.", basemap: "شبكة القياس المحلية", distance: "قياس مسافة", area: "قياس مساحة",
  clearMeasure: "مسح القياس", measurementHint: "اختر النقاط وانقر نقرتين للإنهاء.", measurements: "القياس",
  row: "الصف", source: "الشيت المصدر", approvedAt: "تاريخ الاعتماد", changes: "التغييرات",
  created: "إنشاء", updated: "تحديث", split: "تقسيم", merge: "دمج", archived: "أرشفة",
  cp_parcel: "قطع الأراضي", au_cluster: "التجمعات", au_setback_area: "مناطق الارتداد",
  au_gross_land_area: "مساحات الأراضي الإجمالية", au_district_project: "مشروعات الأحياء",
};

export type OfficeCopy = Record<keyof typeof en, string>;
export const officeCopy = (locale: Locale): OfficeCopy => locale === "ar" ? ar : en;
