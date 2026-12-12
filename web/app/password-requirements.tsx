import type { Locale } from "./lib/workspace";

const rules = [
  { code: "PasswordTooShort", test: (value: string) => value.length >= 12,
    en: "At least 12 characters", ar: "١٢ حرفًا على الأقل" },
  { code: "PasswordRequiresUpper", test: (value: string) => /[A-Z]/.test(value),
    en: "At least one uppercase letter (A–Z)", ar: "حرف إنجليزي كبير واحد على الأقل (A–Z)" },
  { code: "PasswordRequiresLower", test: (value: string) => /[a-z]/.test(value),
    en: "At least one lowercase letter (a–z)", ar: "حرف إنجليزي صغير واحد على الأقل (a–z)" },
  { code: "PasswordRequiresDigit", test: (value: string) => /[0-9]/.test(value),
    en: "At least one number (0–9)", ar: "رقم واحد على الأقل (0–9)" },
  { code: "PasswordRequiresNonAlphanumeric", test: (value: string) => /[^a-zA-Z0-9]/.test(value),
    en: "At least one special character (e.g. @#$%!)", ar: "رمز خاص واحد على الأقل (مثل @#$%!)" },
];

export function passwordProblem(value: string, locale: Locale, codes?: string[]) {
  const rule = codes?.length ? rules.find(item => codes.includes(item.code)) : rules.find(item => !item.test(value));
  return rule ? (locale === "ar" ? "يلزم استخدام " + rule.ar : "Password requires: " + rule.en) : null;
}

export default function PasswordRequirements({ value, locale }: { value: string; locale: Locale }) {
  return <div className="password-requirements">
    <strong>{locale === "ar" ? "متطلبات كلمة المرور" : "Password requirements"}</strong>
    <ul>{rules.map(rule => <li key={rule.code} data-met={rule.test(value)}>
      <span aria-hidden="true">{rule.test(value) ? "✓ " : "○ "}</span>{rule[locale]}
    </li>)}</ul>
  </div>;
}
