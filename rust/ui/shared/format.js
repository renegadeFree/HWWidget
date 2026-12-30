// Formattazioni condivise fra widget, hub e anteprime.
// Le unità e le soglie replicano la versione desktop (Fx.cs / Formats).

let locale = 'it-IT';

export function setLocale(lang) {
  locale = lang === 'en' ? 'en-US' : 'it-IT';
}

export function currentLocale() {
  return locale;
}

function fixed(value, digits) {
  if (!Number.isFinite(value)) value = 0;
  const nf = new Intl.NumberFormat(locale, {
    minimumFractionDigits: digits,
    maximumFractionDigits: digits,
  });
  return nf.format(value);
}

function compact(value, digits) {
  if (!Number.isFinite(value)) value = 0;
  const nf = new Intl.NumberFormat(locale, {
    minimumFractionDigits: 0,
    maximumFractionDigits: digits,
  });
  return nf.format(value);
}

export function fmtRate(bytesPerSecond) {
  let v = Number.isFinite(bytesPerSecond) && bytesPerSecond > 0 ? bytesPerSecond : 0;
  if (v >= 1073741824) return `${fixed(v / 1073741824, 1)} GB/s`;
  if (v >= 1048576) return `${fixed(v / 1048576, 1)} MB/s`;
  if (v >= 1024) return `${fixed(v / 1024, 0)} KB/s`;
  return `${fixed(v, 0)} B/s`;
}

export function fmtLinkRate(bitsPerSecond) {
  if (!Number.isFinite(bitsPerSecond) || bitsPerSecond <= 0) return 'n/d';
  if (bitsPerSecond >= 1_000_000_000) return `${compact(bitsPerSecond / 1_000_000_000, 1)} Gbps`;
  if (bitsPerSecond >= 1_000_000) return `${fixed(bitsPerSecond / 1_000_000, 0)} Mbps`;
  return `${fixed(bitsPerSecond / 1000, 0)} Kbps`;
}

export function fmtMemory(usedGb, totalGb) {
  return `${fixed(usedGb, 1)}/${fixed(totalGb, 1)} GB`;
}

export function fmtPercent(value, decimals = 0) {
  const v = Number.isFinite(value) ? value : 0;
  return decimals <= 0 ? `${fixed(v, 0)}%` : `${fixed(v, decimals)}%`;
}

export function fmtTemperature(celsius) {
  const v = Number.isFinite(celsius) ? celsius : 0;
  return `${fixed(v, 1)} °C`;
}

export function fmtGigahertz(mhz) {
  const v = Number.isFinite(mhz) ? mhz : 0;
  return `${fixed(v / 1000, 2)} GHz`;
}

export function fmtWatts(watts) {
  const v = Number.isFinite(watts) ? watts : 0;
  return `${fixed(v, 0)} W`;
}

export function fmtMoneyFixed(v) {
  return `${fixed(Number.isFinite(v) ? v : 0, 2)} $`;
}

export function fmtTokens(v) {
  const n = Number.isFinite(v) ? v : 0;
  if (n >= 1_000_000_000) return `${fixed(n / 1e9, 2)} G`;
  if (n >= 1_000_000) return `${fixed(n / 1e6, 1)} M`;
  if (n >= 1_000) return `${fixed(n / 1e3, 1)} K`;
  return fixed(n, 0);
}

/** Compatto per etichette piccole: 1,2 M / 900 K / 38,3 M */
export function fmtCompactTokens(v) {
  const n = Number.isFinite(v) ? v : 0;
  if (n >= 1e9) return `${compact(n / 1e9, 1)}G`;
  if (n >= 1e6) return `${compact(n / 1e6, 1)}M`;
  if (n >= 1e3) return `${compact(n / 1e3, 1)}K`;
  return fixed(n, 0);
}

export function fmtChartLabel(v) {
  const n = Number.isFinite(v) ? v : 0;
  if (n >= 1e9) return `${compact(n / 1e9, 1)}G`;
  if (n >= 100e6) return `${fixed(n / 1e6, 0)}M`;
  if (n >= 1e6) return `${compact(n / 1e6, 1)}M`;
  if (n >= 1e3) return `${compact(n / 1e3, 1)}K`;
  return fixed(n, 0);
}

export function fmtCurrencyMoney(value, currency) {
  const v = Number.isFinite(value) ? value : 0;
  let symbol;
  switch (currency) {
    case 'CNY': symbol = '¥'; break;
    case 'USD': symbol = '$'; break;
    case 'EUR': symbol = '€'; break;
    default: symbol = currency ? `${currency} ` : '$';
  }
  return symbol + fixed(v, 2);
}

export function fmtClock(ts) {
  const d = ts instanceof Date ? ts : new Date(ts);
  if (Number.isNaN(d.getTime())) return '';
  return `${String(d.getHours()).padStart(2, '0')}:${String(d.getMinutes()).padStart(2, '0')}`;
}

export function esc(value) {
  return String(value ?? '')
    .replaceAll('&', '&amp;')
    .replaceAll('<', '&lt;')
    .replaceAll('>', '&gt;')
    .replaceAll('"', '&quot;')
    .replaceAll("'", '&#39;');
}

export function clamp(v, min, max) {
  return Math.min(max, Math.max(min, v));
}

export function niceMax(value) {
  if (!Number.isFinite(value) || value <= 0) return 1;
  const exp = Math.pow(10, Math.floor(Math.log10(value)));
  const f = value / exp;
  let nice;
  if (f <= 1) nice = 1;
  else if (f <= 2) nice = 2;
  else if (f <= 2.5) nice = 2.5;
  else if (f <= 5) nice = 5;
  else nice = 10;
  return nice * exp;
}
