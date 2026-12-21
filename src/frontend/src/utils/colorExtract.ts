const accentCache = new Map<string, string>();
let sharedCanvas: HTMLCanvasElement | null = null;

function clampByte(n: number): number {
  return Math.max(0, Math.min(255, Math.round(n)));
}

function rgbToHex(r: number, g: number, b: number): string {
  return (
    '#' +
    [clampByte(r), clampByte(g), clampByte(b)]
      .map((x) => x.toString(16).padStart(2, '0'))
      .join('')
  );
}

function hslToHex(hDeg: number, sPct: number, lPct: number): string {
  const s = sPct / 100;
  const l = lPct / 100;
  const c = (1 - Math.abs(2 * l - 1)) * s;
  const x = c * (1 - Math.abs(((hDeg / 60) % 2) - 1));
  const m = l - c / 2;
  let r = 0, g = 0, b = 0;
  if (hDeg < 60) { r = c; g = x; }
  else if (hDeg < 120) { r = x; g = c; }
  else if (hDeg < 180) { g = c; b = x; }
  else if (hDeg < 240) { g = x; b = c; }
  else if (hDeg < 300) { r = x; b = c; }
  else { r = c; b = x; }
  return rgbToHex((r + m) * 255, (g + m) * 255, (b + m) * 255);
}

function cacheSet(key: string, val: string) {
  if (accentCache.size >= 64) {
    const first = accentCache.keys().next().value;
    if (first !== undefined) accentCache.delete(first);
  }
  accentCache.set(key, val);
}

export function fallbackAccentFromText(seed: string): string {
  let hash = 0;
  for (let i = 0; i < seed.length; i++) {
    hash = (hash * 31 + seed.charCodeAt(i)) | 0;
  }
  const hue = Math.abs(hash) % 360;
  return hslToHex(hue, 76, 62);
}

export function extractAccentFromImage(url: string | undefined, seedTitle: string): Promise<string> {
  const key = url || seedTitle;
  const cached = accentCache.get(key);
  if (cached) return Promise.resolve(cached);

  if (!url || !/^https?:/i.test(url)) {
    const fb = fallbackAccentFromText(seedTitle);
    cacheSet(key, fb);
    return Promise.resolve(fb);
  }

  return new Promise((resolve) => {
    const img = new Image();
    img.crossOrigin = 'anonymous';
    img.onload = () => {
      try {
        if (!sharedCanvas) {
          sharedCanvas = document.createElement('canvas');
          sharedCanvas.width = 24;
          sharedCanvas.height = 24;
        }
        const ctx = sharedCanvas.getContext('2d', { willReadFrequently: true });
        if (!ctx) throw new Error('no ctx');
        ctx.clearRect(0, 0, 24, 24);
        ctx.drawImage(img, 0, 0, 24, 24);
        const data = ctx.getImageData(0, 0, 24, 24).data;

        let bestScore = -1;
        let br = 130;
        let bg = 104;
        let bb = 255;

        for (let i = 0; i < data.length; i += 4) {
          const r = data[i];
          const g = data[i + 1];
          const b = data[i + 2];
          const max = Math.max(r, g, b);
          const min = Math.min(r, g, b);
          const lum = (max + min) / 510;
          if (lum < 0.16 || lum > 0.88) continue;
          const sat = max === 0 ? 0 : (max - min) / max;
          const score = sat * 2.0 + (1 - Math.abs(lum - 0.52));
          if (score > bestScore) {
            bestScore = score;
            br = r;
            bg = g;
            bb = b;
          }
        }
        const color = bestScore > 0.25 ? rgbToHex(br, bg, bb) : fallbackAccentFromText(seedTitle);
        cacheSet(key, color);
        resolve(color);
      } catch {
        const fb = fallbackAccentFromText(seedTitle);
        cacheSet(key, fb);
        resolve(fb);
      }
    };
    img.onerror = () => {
      const fb = fallbackAccentFromText(seedTitle);
      cacheSet(key, fb);
      resolve(fb);
    };
    img.src = url;
  });
}
