// Angoli arrotondati dei widget: stessa regola del backend (`corners.rs`).
// Raggio effettivo = override del widget → raggio globale manuale → raggio rilevato
// (Windhawk/Windows). Il raggio della finestra lo decide DWM: il pannello CSS disegna
// lo stesso raggio, così bordo e vetro coincidono.

export const CORNER_AUTO = -1;
export const CORNER_MAX = 40;
export const DEFAULT_CORNER_PROFILE = { radius: 8, smallRadius: 4, source: 'windows' };

function clamp(v, min, max) {
  return Math.min(max, Math.max(min, v));
}

/** Profilo rilevato (Windhawk/Windows), normalizzato e con default sicuri. */
export function normalizeCornerProfile(p) {
  const src = p && typeof p === 'object' ? p : {};
  const num = (v, fb) => {
    const n = Number(v);
    if (!Number.isFinite(n)) return fb;
    return clamp(Math.round(n), 0, 100);
  };
  return {
    radius: num(src.radius, 8),
    smallRadius: num(src.smallRadius, 4),
    source: src.source === 'windhawk' ? 'windhawk' : 'windows',
  };
}

/** Preferenza globale: -1 = automatico, altrimenti intero 0..40. */
export function normalizeGlobalCorner(v) {
  const n = Number(v);
  if (!Number.isFinite(n) || n < 0) return CORNER_AUTO;
  return clamp(Math.round(n), 0, CORNER_MAX);
}

/** Override del widget: null = come globale, altrimenti intero 0..40. */
export function normalizeWidgetCorner(v) {
  if (v === null || v === undefined || v === '') return null;
  const n = Number(v);
  if (!Number.isFinite(n)) return null;
  return clamp(Math.round(n), 0, CORNER_MAX);
}

/** Raggio effettivo del widget (stessa precedenza del backend). */
export function effectiveCornerRadius(cfg, globalValue, profile) {
  const p = normalizeCornerProfile(profile);
  const own = normalizeWidgetCorner(cfg ? cfg.cornerRadius : null);
  if (own !== null) return own;
  const g = normalizeGlobalCorner(globalValue);
  if (g >= 0) return g;
  return clamp(Math.round(p.radius), 0, CORNER_MAX);
}

/** Raggio DWM (ROUND/ROUNDSMALL/squadrato) scelto per il raggio del pannello. */
export function dwmCornerRadius(radius, profile) {
  const p = normalizeCornerProfile(profile);
  const r = Number(radius);
  if (!Number.isFinite(r) || r <= 0.5) return 0;
  return Math.abs(r - p.smallRadius) < Math.abs(r - p.radius) ? p.smallRadius : p.radius;
}

/** Il bordo combacia col vetro solo a 0, al raggio piccolo o al raggio grande. */
export function isCleanCorner(radius, profile) {
  const p = normalizeCornerProfile(profile);
  const r = Math.round(Number(radius));
  return r === 0 || r === p.smallRadius || r === p.radius;
}
