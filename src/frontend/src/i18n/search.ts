const CHOSEONG = [
  'ㄱ', 'ㄲ', 'ㄴ', 'ㄷ', 'ㄸ', 'ㄹ', 'ㅁ', 'ㅂ', 'ㅃ',
  'ㅅ', 'ㅆ', 'ㅇ', 'ㅈ', 'ㅉ', 'ㅊ', 'ㅋ', 'ㅌ', 'ㅍ', 'ㅎ',
];

export function extractChoseong(text: string): string {
  let out = '';
  for (let i = 0; i < text.length; i++) {
    const code = text.charCodeAt(i);
    if (code >= 0xac00 && code <= 0xd7a3) {
      const idx = Math.floor((code - 0xac00) / 588);
      out += CHOSEONG[idx] ?? '';
    } else {
      out += text[i].toLowerCase();
    }
  }
  return out;
}

export function isChoseongQuery(query: string): boolean {
  const trimmed = query.replace(/\s+/g, '');
  return trimmed.length > 0 && /^[ㄱ-ㅎ]+$/.test(trimmed);
}

/** Word-initial acronym for Latin/numeric titles: "Red Dead Redemption 2" -> "rdr2", "Baldur's Gate 3" -> "bg3". */
export function extractAcronym(text: string): string {
  const tokens = text
    .toLowerCase()
    .replace(/['’]/g, '')
    .split(/[^a-z0-9]+/)
    .filter(Boolean);
  let out = '';
  for (const tok of tokens) {
    if (/^\d+$/.test(tok)) out += tok;
    else out += tok[0];
  }
  return out;
}

/**
 * Bilingual smart matcher (always active regardless of UI locale):
 * - Normalized substring & whitespace-stripped substring
 * - English word-initial acronym matching ("rdr2", "bg3", "p5r")
 * - Korean choseong matching ("ㅇㄷㄹ", "ㅁㅍ")
 */
export function matchQuery(target: string | null | undefined, query: string): boolean {
  if (!target) return false;
  const q = query.trim().toLowerCase();
  if (!q) return true;

  const lower = target.toLowerCase();
  if (lower.includes(q)) return true;

  const qCompact = q.replace(/[\s'’:\-._]+/g, '');
  const tCompact = lower.replace(/[\s'’:\-._]+/g, '');
  if (qCompact && tCompact.includes(qCompact)) return true;

  // Korean choseong matching
  if (isChoseongQuery(q)) {
    const cho = extractChoseong(target).replace(/\s+/g, '');
    if (cho.includes(qCompact)) return true;
  }

  // English acronym matching (e.g., "rdr2", "bg3", "p5r", "fh6")
  if (qCompact.length >= 2 && /^[a-z0-9]+$/.test(qCompact)) {
    const acr = extractAcronym(target);
    if (acr && acr.includes(qCompact)) return true;
  }

  return false;
}
