import { createContext, useContext } from 'react';
import { en, type I18nDict, type I18nKey } from './en';
import { ko } from './ko';

export type Locale = 'en' | 'ko';
export type { I18nKey };

const DICTS: Record<Locale, I18nDict> = { en, ko };

export function detectSystemLocale(): Locale {
  if (typeof navigator === 'undefined') return 'en';
  const langs = [navigator.language, ...(navigator.languages ?? [])];
  for (const lang of langs) {
    if (!lang) continue;
    const low = lang.toLowerCase();
    if (low.startsWith('ko')) return 'ko';
    if (low.startsWith('en')) return 'en';
  }
  return 'en';
}

export function resolveLocale(pref?: string | null): Locale {
  if (pref === 'ko') return 'ko';
  if (pref === 'en') return 'en';
  return detectSystemLocale();
}

let activeLocale: Locale = detectSystemLocale();

export function setActiveLocale(locale: Locale) {
  activeLocale = locale;
}

export function getActiveLocale(): Locale {
  return activeLocale;
}

export function translate(locale: Locale, key: I18nKey, vars?: Record<string, string | number>): string {
  const dict = DICTS[locale] ?? en;
  let text = dict[key] ?? en[key] ?? key;
  if (vars) {
    for (const [k, v] of Object.entries(vars)) {
      text = text.replaceAll(`{${k}}`, String(v));
    }
  }
  return text;
}

export function tGlobal(key: I18nKey, vars?: Record<string, string | number>): string {
  return translate(activeLocale, key, vars);
}

export interface I18nContextValue {
  locale: Locale;
  t: (key: I18nKey, vars?: Record<string, string | number>) => string;
}

export const I18nContext = createContext<I18nContextValue>({
  locale: activeLocale,
  t: (key, vars) => translate(activeLocale, key, vars),
});

export function useI18n(): I18nContextValue {
  return useContext(I18nContext);
}
