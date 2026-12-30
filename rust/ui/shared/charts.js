// Grafici sparkline e barre giornaliere su Canvas 2D, condivisi da widget e hub.
// Stili: area, line, bars, step. Nessuna dipendenza esterna.

import { niceMax, fmtChartLabel } from './format.js';

function prep(canvas) {
  const rect = canvas.getBoundingClientRect();
  const dpr = Math.max(1, Math.min(3, window.devicePixelRatio || 1));
  const w = Math.max(1, rect.width);
  const h = Math.max(1, rect.height);
  const pw = Math.round(w * dpr);
  const ph = Math.round(h * dpr);
  if (canvas.width !== pw || canvas.height !== ph) {
    canvas.width = pw;
    canvas.height = ph;
  }
  const ctx = canvas.getContext('2d');
  ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
  ctx.clearRect(0, 0, w, h);
  return { ctx, w, h };
}

function withAlpha(hex, alpha) {
  let h = (hex || '#4CC2FF').replace('#', '');
  if (h.length === 3) h = h.split('').map((c) => c + c).join('');
  const n = parseInt(h, 16);
  if (Number.isNaN(n)) return `rgba(76,194,255,${alpha})`;
  const r = (n >> 16) & 255;
  const g = (n >> 8) & 255;
  const b = n & 255;
  return `rgba(${r},${g},${b},${alpha})`;
}

function normPoints(dims, points, opts) {
  const { w, h } = dims;
  const padX = opts.padX ?? 0;
  const padTop = opts.padTop ?? 2;
  const padBottom = opts.padBottom ?? 2;
  const plotW = Math.max(1, w - padX * 2);
  const plotH = Math.max(1, h - padTop - padBottom);

  const raw = Array.isArray(points) ? points : [];
  let now = opts.now ?? Date.now();
  let windowMs = opts.windowMs ?? 0;
  let pts = raw
    .map((p) => (typeof p === 'number' ? { t: null, v: p } : { t: p.t, v: Number(p.v) }))
    .filter((p) => Number.isFinite(p.v));
  if (opts.seconds && now) windowMs = opts.seconds * 1000;
  if (windowMs && now) {
    pts = pts.filter((p) => p.t == null || (p.t >= now - windowMs && p.t <= now + 500));
  }

  let lo = opts.min ?? 0;
  let hi = opts.max;
  if (hi === undefined) {
    let peak = 0;
    for (const p of pts) {
      if (windowMs && p.t != null && p.t < now - windowMs) continue;
      if (p.v > peak) peak = p.v;
    }
    if (opts.percent) {
      hi = 100;
    } else {
      hi = niceMax(Math.max(peak * 1.18, opts.fallbackMax ?? 1));
    }
  }
  if (opts.max !== undefined && opts.fallbackMax !== undefined) {
    hi = Math.max(hi, opts.fallbackMax);
  }
  if (!(hi > lo)) hi = lo + 1;

  const n = pts.length;
  const mapped = [];
  for (let i = 0; i < n; i++) {
    const p = pts[i];
    // I campioni sono regolari: si distribuiscono su tutta la larghezza (come lo
    // Sparkline WPF originale) così il grafico è leggibile anche appena avviato.
    const x = n <= 1 ? plotW : (i / (n - 1)) * plotW;
    const y = padTop + plotH - ((Math.min(hi, Math.max(lo, p.v)) - lo) / (hi - lo)) * plotH;
    mapped.push({ x: 0, y, v: p.v, px: padX + x });
  }
  return { mapped, hi, lo, padX, padTop, padBottom, plotW, plotH, w, h };
}

function smoothPath(ctx, pts) {
  if (pts.length === 0) return;
  ctx.moveTo(pts[0].px, pts[0].y);
  if (pts.length === 1) {
    ctx.lineTo(pts[0].px + 0.01, pts[0].y);
    return;
  }
  for (let i = 0; i < pts.length - 1; i++) {
    const p0 = pts[i - 1] || pts[i];
    const p1 = pts[i];
    const p2 = pts[i + 1];
    const p3 = pts[i + 2] || p2;
    const t = 0.2;
    const c1x = p1.px + (p2.px - p0.px) * t;
    const c1y = p1.y + (p2.y - p0.y) * t;
    const c2x = p2.px - (p3.px - p1.px) * t;
    const c2y = p2.y - (p3.y - p1.y) * t;
    ctx.bezierCurveTo(c1x, c1y, c2x, c2y, p2.px, p2.y);
  }
}

function stepPath(ctx, pts) {
  if (pts.length === 0) return;
  ctx.moveTo(pts[0].px, pts[0].y);
  for (let i = 1; i < pts.length; i++) {
    ctx.lineTo(pts[i].px, pts[i - 1].y);
    ctx.lineTo(pts[i].px, pts[i].y);
  }
}

/**
 * Disegna uno sparkline.
 * @param {HTMLCanvasElement} canvas
 * @param {Array<{t:number,v:number}|number>} points
 * @param {{color?:string, style?:'area'|'line'|'bars'|'step', seconds?:number, windowMs?:number, now?:number,
 *          max?:number, min?:number, percent?:boolean, fallbackMax?:number, padX?:number, padTop?:number,
 *          padBottom?:number, lineWidth?:number, fill?:boolean, fade?:boolean, baseline?:boolean, endDot?:boolean}} opts
 */
export function drawSpark(canvas, points, opts = {}) {
  const { ctx, w, h } = prep(canvas);
  if (w < 2 || h < 2) return;
  const color = opts.color || '#4CC2FF';
  const style = opts.style || 'area';
  const lineWidth = opts.lineWidth ?? 1.6;
  const { mapped, padX, h: hh } = normPoints({ w, h }, points, opts);

  // linea di base tenue
  if (opts.baseline !== false) {
    ctx.strokeStyle = 'rgba(255,255,255,0.08)';
    ctx.lineWidth = 1;
    ctx.beginPath();
    ctx.moveTo(padX, hh - 1.5);
    ctx.lineTo(w - padX, hh - 1.5);
    ctx.stroke();
  }
  if (mapped.length === 0) {
    return;
  }

  if (style === 'bars') {
    const step = mapped.length > 1 ? (mapped[mapped.length - 1].px - mapped[0].px) / (mapped.length - 1) : w;
    const bw = Math.max(1.5, Math.min(8, step * 0.58));
    for (const p of mapped) {
      const barH = Math.max(1, h - 3 - p.y);
      const g = ctx.createLinearGradient(0, p.y, 0, h);
      g.addColorStop(0, withAlpha(color, 0.88));
      g.addColorStop(1, withAlpha(color, 0.22));
      ctx.fillStyle = g;
      const x = p.px - bw / 2;
      const r = Math.min(bw / 2, 2);
      ctx.beginPath();
      ctx.roundRect(x, p.y, bw, barH, [r, r, 0, 0]);
      ctx.fill();
    }
    return;
  }

  // tracciato
  ctx.save();
  ctx.lineJoin = 'round';
  ctx.lineCap = 'round';
  ctx.lineWidth = lineWidth;

  let strokeStyle = color;
  if (opts.fade !== false) {
    const lg = ctx.createLinearGradient(padX, 0, w - padX, 0);
    lg.addColorStop(0, withAlpha(color, 0.25));
    lg.addColorStop(0.08, withAlpha(color, 0.96));
    lg.addColorStop(0.92, withAlpha(color, 0.96));
    lg.addColorStop(1, withAlpha(color, 0.25));
    strokeStyle = lg;
  }

  if (style === 'area' && opts.fill !== false) {
    ctx.beginPath();
    smoothPath(ctx, mapped);
    ctx.lineTo(mapped[mapped.length - 1].px, h - 1.5);
    ctx.lineTo(mapped[0].px, h - 1.5);
    ctx.closePath();
    const g = ctx.createLinearGradient(0, 0, 0, h);
    g.addColorStop(0, withAlpha(color, 0.34));
    g.addColorStop(0.65, withAlpha(color, 0.1));
    g.addColorStop(1, withAlpha(color, 0));
    ctx.fillStyle = g;
    ctx.fill();
  }

  ctx.beginPath();
  if (style === 'step') stepPath(ctx, mapped);
  else smoothPath(ctx, mapped);
  ctx.strokeStyle = strokeStyle;
  ctx.shadowColor = withAlpha(color, 0.35);
  ctx.shadowBlur = 4;
  ctx.stroke();
  ctx.restore();

  if (opts.endDot !== false && mapped.length > 0) {
    const last = mapped[mapped.length - 1];
    ctx.beginPath();
    ctx.arc(last.px, last.y, 2.2, 0, Math.PI * 2);
    ctx.fillStyle = color;
    ctx.shadowColor = color;
    ctx.shadowBlur = 6;
    ctx.fill();
    ctx.shadowBlur = 0;
  }
}

function easeOutCubic(t) {
  return 1 - Math.pow(1 - t, 3);
}

/**
 * Grafico a barre giornaliero DeepSeek (token o costo), con valori e date.
 * opts: { valueKey: 'tokens'|'cost', color, unit: 'tokens'|'money', currency, height? }
 */
export function drawDailyChart(canvas, days, opts = {}) {
  const { ctx, w, h } = prep(canvas);
  if (w < 2 || h < 2) return;
  const list = Array.isArray(days) ? days : [];
  const color = opts.color || '#5B8DEF';
  const valueKey = opts.valueKey || 'tokens';
  const values = list.map((d) => (valueKey === 'cost' ? Number(d.cost) : Number(d.tokens)));
  const maxVal = Math.max(1, ...values);
  const topPad = 18;
  const bottomPad = 16;
  const plotH = Math.max(8, h - topPad - bottomPad);
  const n = Math.max(1, list.length);
  const slot = w / n;
  const bw = Math.max(6, Math.min(34, slot * 0.62));

  const label = (v) => {
    if (opts.unit === 'money') {
      const sym = opts.currency === 'USD' ? '$' : opts.currency === 'EUR' ? '€' : '¥';
      return sym + (Number.isFinite(v) ? v.toFixed(2) : '0.00');
    }
    return fmtChartLabel(v);
  };

  ctx.textAlign = 'center';
  ctx.textBaseline = 'alphabetic';
  for (let i = 0; i < list.length; i++) {
    const val = values[i];
    const barH = Math.max(2, (val / maxVal) * plotH);
    const x = i * slot + (slot - bw) / 2;
    const y = topPad + (plotH - barH);
    const g = ctx.createLinearGradient(0, y, 0, topPad + plotH);
    g.addColorStop(0, withAlpha(color, 0.98));
    g.addColorStop(0.55, withAlpha(color, 0.7));
    g.addColorStop(1, withAlpha(color, 0.28));
    ctx.fillStyle = g;
    ctx.beginPath();
    ctx.roundRect(x, y, bw, barH, [4, 4, 1, 1]);
    ctx.fill();

    ctx.fillStyle = 'rgba(255,255,255,0.62)';
    ctx.font = '500 9.5px "Segoe UI Variable Text", "Segoe UI", sans-serif';
    const vlabel = label(val);
    if (slot >= 34) ctx.fillText(vlabel, x + bw / 2, Math.max(10, y - 5));
    ctx.fillStyle = 'rgba(255,255,255,0.45)';
    ctx.font = '500 9px "Segoe UI Variable Text", "Segoe UI", sans-serif';
    ctx.fillText(list[i].label || '', x + bw / 2, h - 2);
  }
}

export { withAlpha };
