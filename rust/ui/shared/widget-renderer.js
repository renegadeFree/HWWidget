// Renderer condiviso del widget HWWidget: unica fonte di rendering per la finestra
// widget, il palco dell'Hub, il campione Aspetto e le miniature di Aggiungi.
// Riproduce i 5 layout della versione desktop (righe, card, tessere, pannello,
// pannello con grafici) usando format.js e charts.js. Non conosce Tauri: gli eventi
// e i comandi sono gestiti da widget.js / hub.js.

import {
  setLocale, currentLocale,
  fmtRate, fmtLinkRate, fmtMemory, fmtPercent, fmtTemperature,
  fmtGigahertz, fmtWatts, fmtMoneyFixed, fmtTokens, fmtCompactTokens,
  fmtCurrencyMoney, clamp, niceMax,
} from './format.js';
import { drawSpark, drawDailyChart, withAlpha } from './charts.js';

// ------------------------------------------------------------------ costanti

const ELEMENT_KEYS = ['net', 'cpu', 'gpu', 'ram', 'disk', 'ai', 'ds'];
const METRIC_KEYS = ['net', 'cpu', 'gpu', 'ram', 'disk'];
const PROVIDER_KEYS = ['deepseek', 'openai', 'anthropic'];
const ROW_ORDER = ['net', 'cpu', 'gpu', 'ram', 'disk', 'ai', 'ds'];
const PANEL_ORDER = ['cpu', 'gpu', 'ram', 'disk', 'net', 'ai', 'ds'];
const LAYOUTS = ['rows', 'cards', 'tiles', 'panel', 'panelgraph'];
const GRAPH_STYLES = ['area', 'line', 'bars', 'step'];
const MAX_POINTS = 600; // limite serie interne (per chiave)
const RAW_KEYS = ['cpu', 'cpuFreq', 'cpuPower', 'gpuUsage', 'gpuTemp', 'gpuVram', 'gpuClock', 'gpuPower', 'ram', 'diskRead', 'diskWrite', 'diskTemp', 'netDown', 'netUp'];
const HISTORY_KEYS = ['cpu', 'cpuPower', 'gpuUsage', 'gpuTemp', 'gpuVram', 'gpuClock', 'gpuPower', 'ram', 'diskRead', 'diskWrite', 'diskTemp', 'netDown', 'netUp'];

const DEFAULT_CONFIG = {
  schema: 2, id: 'main', name: '',
  hasPosition: false, monitor: null, offsetX: 0, offsetY: 0, width: 360, height: 170,
  showNetwork: true, showCpu: true, showGpu: true, showRam: true, showDisk: true,
  showAi: false, showDeepSeek: false, showSecondary: true, showTitle: false,
  aiProviders: ['deepseek', 'openai', 'anthropic'], aiBudgets: {}, order: [],
  layout: 'rows', graphStyle: 'area', theme: 'system', backdrop: 'blur',
  panelOpacity: 0.45, textScale: 1, rowScale: 1, uiScale: 1, colors: {},
  graphWidthScale: 1, graphHeightScale: 1, graphSeconds: 60, intervalSeconds: 1,
  topmost: true, keepOnDesktop: false, locked: false, clickThrough: false,
  closed: false, softwareRender: true,
};

// Palette storica (Theme.cs), scuro e chiaro.
const DARK = {
  text: '#F2F2F2', dim: '#A6A6A6',
  cpu: '#A78BFA', gpu: '#FFB84D', gpuAlt: '#8FA6C6', ram: '#4FD1C5',
  netDown: '#4CC2FF', netUp: '#6CCB5F', watt: '#FF8A65',
  ok: '#5CD66E', warn: '#FFC107', bad: '#FF5B5B',
  dsAccent: '#4D6BFE', dsAccentText: '#4D6BFE', dsHit: '#30C47A', dsHitText: '#30C47A',
  dsOut: '#A855F7', dsOutText: '#A855F7',
};
const LIGHT = {
  text: '#1A1A1A', dim: '#666666',
  cpu: '#6B4AE8', gpu: '#D17A00', gpuAlt: '#5B7294', ram: '#008F86',
  netDown: '#0A84FF', netUp: '#28A745', watt: '#E05A1E',
  ok: '#1E9E4A', warn: '#C08A00', bad: '#D32F2F',
  dsAccent: '#4D6BFE', dsAccentText: '#3B55D9', dsHit: '#30C47A', dsHitText: '#1B8A53',
  dsOut: '#A855F7', dsOutText: '#7E3BD1',
};

// Pittogrammi SVG locali (nessun font icona, nessuna risorsa remota).
const ICON_PATHS = {
  net: '<path d="M8 13V9"/><circle cx="8" cy="7.5" r="1.4"/><path d="M5.5 5.1a3.6 3.6 0 0 1 5 0"/><path d="M3.5 3.1a6.2 6.2 0 0 1 9 0"/>',
  cpu: '<rect x="4.5" y="4.5" width="7" height="7" rx="1.4"/><rect x="6.9" y="6.9" width="2.2" height="2.2" rx="0.4"/><path d="M6 2v2.2M10 2v2.2M6 11.8V14M10 11.8V14M2 6h2.2M2 10h2.2M11.8 6H14M11.8 10H14"/>',
  gpu: '<rect x="1.6" y="4.4" width="12.8" height="8" rx="2"/><circle cx="5.6" cy="8.4" r="1.9"/><path d="M9.4 7.2h2.4M9.4 9.6h2.4M5 12.4V14M11 12.4V14"/>',
  ram: '<rect x="2" y="5" width="12" height="6" rx="1.4"/><path d="M5 7.2v1.8M8 7.2v1.8M11 7.2v1.8M4.5 11v2M8 11v2M11.5 11v2"/>',
  disk: '<rect x="2" y="3.4" width="12" height="9.2" rx="2"/><circle cx="8" cy="8" r="2.3"/><path d="M11.6 6.2h.01"/>',
  ai: '<path d="M9.1 1.6 3.6 9h3.9l-.7 5.4L12.4 7H8.3z"/>',
  ds: '<path d="M2 13.2h12"/><path d="M2.6 10.4 5.6 7l2.9 2.3 4.6-5.4"/>',
  info: '<circle cx="8" cy="8" r="6"/><path d="M8 7.3v3.8"/><circle cx="8" cy="5" r="0.6" fill="currentColor" stroke="none"/>',
  refresh: '<path d="M13 8a5 5 0 1 1-1.46-3.54"/><path d="M13 2.9v3.1h-3.1"/>',
  money: '<rect x="2" y="4.2" width="12" height="7.6" rx="1.6"/><circle cx="8" cy="8" r="1.8"/><path d="M4.4 8h.01M11.6 8h.01"/>',
  sun: '<circle cx="8" cy="8" r="2.6"/><path d="M8 1.8v1.4M8 12.8v1.4M1.8 8h1.4M12.8 8h1.4M3.6 3.6l1 1M11.4 11.4l1 1M12.4 3.6l-1 1M4.6 11.4l-1 1"/>',
  calendar: '<rect x="2.4" y="3.4" width="11.2" height="9.8" rx="1.6"/><path d="M2.4 6.6h11.2M5.2 1.9v2.7M10.8 1.9v2.7"/>',
  check: '<path d="M3.4 8.4 6.5 11.4 12.6 4.7"/>',
  chevron: '<path d="M6 3.8 10.2 8 6 12.2"/>',
};

// Testi UI (italiano predefinito, inglese per language === 'en').
const TEXT = {
  it: {
    el: { net: 'NET', cpu: 'CPU', gpu: 'GPU', ram: 'RAM', disk: 'DISCO', ai: 'AI', ds: 'DEEPSEEK' },
    title: 'HW Widget',
    usage: 'Uso', temp: 'Temp', vram: 'VRAM', read: 'Lettura', write: 'Scrittura',
    upload: 'Upload', download: 'Download',
    balance: 'Saldo', spent: 'Speso', remaining: 'Rimasto', consumed: 'Consumato',
    tokens: 'Token totali', today: 'Oggi', month: 'Mese', consumption: 'Consumo',
    total: 'Totale', available: 'disponibile', unavailable: 'non disponibile',
    noProvider: 'Nessun fornitore attivo',
    dsHint: 'token di utilizzo non impostato o non valido · Hub → AI & provider',
    dsBalanceHint: 'saldo non letto: controlla la chiave API DeepSeek in Hub → AI & provider',
    dsStale: 'dati non aggiornati',
    dsStaleAt: 'ultimo aggiornamento',
    details: 'Dettagli', refresh: 'Aggiorna saldo, token e API', waiting: 'in attesa…',
    totalRow: 'Totale', cores: 'Core', engine: 'Engine', disks: 'Dischi',
    frequency: 'Frequenza', memory: 'Memoria', adapter: 'Adattatore', link: 'Link',
    power: 'Potenza', temperature: 'Temperatura', rpm: 'RPM',
    rpmHint: 'RPM non disponibile: serve accesso amministrativo (SMART), come in Argus; gli SSD NVMe non hanno RPM.',
    gpuName: 'GPU', cacheHit: 'cache hit', tokenSuffix: ' token',
    detailsOf: (n) => `Dettagli ${n}`,
    freeGb: (v) => `${v} GB liberi`,
    chartAria: (name, cur, sec) => `${name}: ${cur || 'n/d'}, ultimi ${sec} secondi`,
    dailyAria: (sum, n) => `Consumo DeepSeek: ${sum} token negli ultimi ${n} giorni`,
    chartNames: {
      net: 'NET', cpu: 'CPU', cpuUse: 'CPU uso', cpuFreq: 'CPU frequenza', cpuPower: 'CPU potenza',
      gpu: 'GPU', gpuUse: 'GPU uso', gpuVram: 'GPU VRAM', gpuTemp: 'GPU temperatura', gpuPower: 'GPU potenza',
      gpuClock: 'GPU frequenza',
      ram: 'RAM', ramUse: 'RAM uso', disk: 'Disco', diskRead: 'Disco lettura', diskWrite: 'Disco scrittura',
      diskTemp: 'Disco temperatura',
      netDown: 'NET download', netUp: 'NET upload',
    },
  },
  en: {
    el: { net: 'NET', cpu: 'CPU', gpu: 'GPU', ram: 'RAM', disk: 'DISK', ai: 'AI', ds: 'DEEPSEEK' },
    title: 'HW Widget',
    usage: 'Usage', temp: 'Temp', vram: 'VRAM', read: 'Read', write: 'Write',
    upload: 'Upload', download: 'Download',
    balance: 'Balance', spent: 'Spent', remaining: 'Remaining', consumed: 'Spent',
    tokens: 'Total tokens', today: 'Today', month: 'Month', consumption: 'Usage',
    total: 'Total', available: 'available', unavailable: 'unavailable',
    noProvider: 'No active provider',
    dsHint: 'usage token not set or invalid · Hub → AI & provider',
    dsBalanceHint: 'balance not read: check the DeepSeek API key in Hub → AI & provider',
    dsStale: 'data not refreshed',
    dsStaleAt: 'last update',
    details: 'Details', refresh: 'Refresh balance, tokens and API', waiting: 'waiting…',
    totalRow: 'Total', cores: 'Core', engine: 'Engine', disks: 'Disks',
    frequency: 'Frequency', memory: 'Memory', adapter: 'Adapter', link: 'Link',
    power: 'Power', temperature: 'Temperature', rpm: 'RPM',
    rpmHint: 'RPM unavailable: requires administrator access (SMART), as in Argus; NVMe SSDs have no RPM.',
    gpuName: 'GPU', cacheHit: 'cache hit', tokenSuffix: ' token',
    detailsOf: (n) => `${n} details`,
    freeGb: (v) => `${v} GB free`,
    chartAria: (name, cur, sec) => `${name}: ${cur || 'n/d'}, last ${sec} seconds`,
    dailyAria: (sum, n) => `DeepSeek usage: ${sum} tokens in the last ${n} days`,
    chartNames: {
      net: 'NET', cpu: 'CPU', cpuUse: 'CPU usage', cpuFreq: 'CPU frequency', cpuPower: 'CPU power',
      gpu: 'GPU', gpuUse: 'GPU usage', gpuVram: 'GPU VRAM', gpuTemp: 'GPU temperature', gpuPower: 'GPU power',
      gpuClock: 'GPU frequency',
      ram: 'RAM', ramUse: 'RAM usage', disk: 'Disk', diskRead: 'Disk read', diskWrite: 'Disk write',
      diskTemp: 'Disk temperature',
      netDown: 'NET download', netUp: 'NET upload',
    },
  },
};

// ------------------------------------------------------------------ utility

function num(v, fallback = 0) {
  const n = typeof v === 'number' ? v : Number(v);
  return Number.isFinite(n) ? n : fallback;
}

function clampVal(v, min, max) {
  const n = num(v, min);
  return Math.min(max, Math.max(min, n));
}

function nonEmptyStr(v) {
  return typeof v === 'string' && v.trim().length > 0;
}

function firstNonEmpty(a, b) {
  if (nonEmptyStr(a)) return a;
  if (nonEmptyStr(b)) return b;
  return 'n/d';
}

function nonEmptyOrNd(v) {
  if (nonEmptyStr(v)) return v;
  if (typeof v === 'number' && Number.isFinite(v)) return String(v);
  return 'n/d';
}

function withDefaults(raw) {
  const c = { ...DEFAULT_CONFIG, ...(raw && typeof raw === 'object' ? raw : {}) };
  if (!LAYOUTS.includes(c.layout)) c.layout = 'rows';
  if (!GRAPH_STYLES.includes(c.graphStyle)) c.graphStyle = 'area';
  if (!['system', 'dark', 'light'].includes(c.theme)) c.theme = 'system';
  if (!Array.isArray(c.aiProviders)) c.aiProviders = [...PROVIDER_KEYS];
  else c.aiProviders = c.aiProviders.filter((p, i, a) => PROVIDER_KEYS.includes(p) && a.indexOf(p) === i);
  if (!Array.isArray(c.order)) c.order = [];
  c.colors = c.colors && typeof c.colors === 'object' ? c.colors : {};
  c.aiBudgets = c.aiBudgets && typeof c.aiBudgets === 'object' ? c.aiBudgets : {};
  c.textScale = clampVal(c.textScale, 0.6, 2.2);
  c.rowScale = clampVal(c.rowScale, 0.6, 3);
  c.uiScale = clampVal(c.uiScale, 0.5, 2.5);
  c.graphWidthScale = clampVal(c.graphWidthScale, 0.3, 4);
  c.graphHeightScale = clampVal(c.graphHeightScale, 0.4, 3);
  c.graphSeconds = clampVal(c.graphSeconds, 30, 600);
  c.panelOpacity = clampVal(c.panelOpacity, 0, 1);
  c.width = clampVal(c.width, 140, 4000);
  c.height = clampVal(c.height, 70, 2000);
  return c;
}

function elementsOf(c) {
  const visible = ELEMENT_KEYS.filter((k) => ({
    net: !!c.showNetwork, cpu: !!c.showCpu, gpu: !!c.showGpu, ram: !!c.showRam,
    disk: !!c.showDisk, ai: !!c.showAi, ds: !!c.showDeepSeek,
  })[k]);
  const panel = c.layout === 'panel' || c.layout === 'panelgraph';
  const base = c.order && c.order.length ? c.order : (panel ? PANEL_ORDER : ROW_ORDER);
  const out = [];
  for (const k of base) if (visible.includes(k) && !out.includes(k)) out.push(k);
  for (const k of visible) if (!out.includes(k)) out.push(k);
  if (!out.length) out.push('cpu'); // come Sanitized(): almeno un elemento visibile
  return out;
}

function configSignature(c) {
  return JSON.stringify([
    c.layout, elementsOf(c), !!c.showSecondary, !!c.showTitle,
    (c.aiProviders || []).filter((p) => PROVIDER_KEYS.includes(p)),
  ]);
}

function emptyRaw() {
  const o = {};
  for (const k of RAW_KEYS) o[k] = [];
  return o;
}

function normalizePoints(arr) {
  const pts = [];
  if (!Array.isArray(arr)) return pts;
  for (const p of arr) {
    if (!p || typeof p !== 'object') continue;
    const t = Number(p.t);
    const v = Number(p.v);
    if (!Number.isFinite(t) || !Number.isFinite(v)) continue;
    pts.push({ t, v });
  }
  pts.sort((a, b) => a.t - b.t);
  const out = [];
  for (const p of pts) {
    if (out.length && out[out.length - 1].t === p.t) out[out.length - 1] = p;
    else out.push(p);
  }
  return out.slice(-MAX_POINTS);
}

function dayLabel(date) {
  if (typeof date === 'string') {
    const m = date.match(/^(\d{4})-(\d{2})-(\d{2})/);
    if (m) return `${m[3]}/${m[2]}`;
  }
  const d = new Date(date);
  if (Number.isNaN(d.getTime())) return '';
  return `${String(d.getDate()).padStart(2, '0')}/${String(d.getMonth() + 1).padStart(2, '0')}`;
}

function fixed1(v) {
  const n = num(v, 0);
  try {
    return new Intl.NumberFormat(currentLocale(), { minimumFractionDigits: 1, maximumFractionDigits: 1 }).format(n);
  } catch {
    return n.toFixed(1);
  }
}

// ------------------------------------------------------------------ fabbrica vista

/**
 * Crea una vista widget condivisa.
 * @param {{preview?: boolean, onRefreshAi?: () => void, onRequestFit?: () => void}} [options]
 */
export function createWidgetView(options = {}) {
  const opts = {
    preview: !!options.preview,
    onRefreshAi: typeof options.onRefreshAi === 'function' ? options.onRefreshAi : null,
    onRequestFit: typeof options.onRequestFit === 'function' ? options.onRequestFit : null,
  };

  const st = {
    container: null, root: null, content: null, preview: opts.preview,
    config: withDefaults({}), snapshot: {}, ai: {}, language: 'it',
    theme: 'dark', raw: emptyRaw(), charts: [], updaters: [], daily: null,
    popup: null, refreshBtn: null, aiRefreshing: false,
    innerW: 0, fit: 1, extra: 0, ts: 1, rs: 1, u: 1,
    ro: null, mql: null, onMq: null, roBusy: false, built: false,
  };

  // ---------------- lingua / palette / letture

  function T() {
    return TEXT[st.language === 'en' ? 'en' : 'it'];
  }

  function elName(el) {
    return T().el[el] || el;
  }

  function chartName(key) {
    return T().chartNames[key] || key;
  }

  function customColor(el) {
    const v = st.config && st.config.colors ? st.config.colors[el] : null;
    return typeof v === 'string' && /^#[0-9a-fA-F]{6}$/.test(v) ? v : null;
  }

  function palette() {
    const light = st.theme === 'light';
    const B = light ? LIGHT : DARK;
    // Come WidgetView.cs classico: i colori personalizzati per elemento si applicano
    // solo ai layout Pannello / Pannello + grafici (barre, valori e grafici).
    // Righe, Card e Tessere usano sempre la palette predefinita del tema.
    const layout = st.config && st.config.layout;
    const allowCustom = layout === 'panel' || layout === 'panelgraph';
    const cc = (el) => (allowCustom ? customColor(el) : null);
    return {
      light, P: B, text: B.text, dim: B.dim,
      cpuUse: cc('cpu') || B.cpu,
      cpuFreq: cc('cpu') || B.ram,
      gpuUse: cc('gpu') || B.gpu,
      gpuVram: cc('gpu') || B.gpuAlt,
      gpuWatt: cc('gpu') || B.watt,
      ramMem: cc('ram') || B.ram,
      ramSpeed: cc('ram') || B.netDown,
      netDown: cc('net') || B.netDown,
      netUp: cc('net') || B.netUp,
      diskRead: cc('disk') || B.netDown,
      diskWrite: cc('disk') || B.watt,
      dsFill: cc('ds') || B.dsAccent,
      dsAccentText: cc('ds') || B.dsAccentText,
      dsHit: B.dsHit, dsHitText: B.dsHitText, dsOut: B.dsOut, dsOutText: B.dsOutText,
      ok: B.ok, warn: B.warn, bad: B.bad,
    };
  }

  // Colore "automatico" per barre/valori dei pannelli: override custom, altrimenti soglie.
  function meterColor(element, percent, isTemp) {
    const custom = customColor(element);
    if (custom) return custom;
    const B = palette().P;
    const v = clampVal(percent, 0, 100);
    if (isTemp) return v >= 80 ? B.bad : v >= 60 ? B.warn : B.ok;
    return v >= 85 ? B.bad : v >= 60 ? B.warn : B.ok;
  }

  // Lettura di un elemento metrico (stessa semantica di WidgetView.ReadoutFor).
  function readout(el, snapshot) {
    const s = snapshot && typeof snapshot === 'object' ? snapshot : {};
    const p = palette();
    const secondary = !!st.config.showSecondary;
    switch (el) {
      case 'net': {
        const n = s.network || {};
        const down = Math.max(0, num(n.downBytesPerSecond));
        const up = Math.max(0, num(n.upBytesPerSecond));
        const link = num(n.linkBitsPerSecond);
        const linkKnown = Number.isFinite(link) && link > 0;
        const lines = [
          { text: '↓ ' + fmtRate(down), value: down, color: p.netDown, auto: true, graph: true },
          { text: '↑ ' + fmtRate(up), value: up, color: p.netUp, auto: true, graph: true },
        ];
        if (secondary) {
          let linkText = '';
          if (linkKnown) {
            const lr = fmtLinkRate(link);
            const adapter = String(n.adapterName || '').trim();
            linkText = adapter ? `${lr} · ${adapter}` : lr;
          }
          lines.push({ text: linkText, value: 0, color: p.dim, auto: false, graph: false });
        }
        return {
          main: fmtRate(down), sub: '↑ ' + fmtRate(up), hasBar: linkKnown,
          subExt: secondary && linkKnown ? `↑ ${fmtRate(up)} · ${fmtLinkRate(link)}` : null,
          bar: linkKnown ? clamp(down * 8 / link, 0, 1) : 0, lines,
        };
      }
      case 'cpu': {
        const c = s.cpu || {};
        const usage = clampVal(c.usagePercent, 0, 100);
        const mhz = num(c.currentMhz);
        const freq = mhz > 0 ? fmtGigahertz(mhz) : 'n/d';
        const powerW = num(c.powerW, NaN);
        const powerKnown = Number.isFinite(powerW) && powerW > 0;
        const powerText = powerKnown ? fmtWatts(powerW) : 'n/d';
        const lines = [{ text: fmtPercent(usage, 0), value: usage, color: p.cpuUse, auto: false, graph: true }];
        if (secondary) {
          lines.push({ text: freq, value: mhz > 0 ? mhz : 0, color: p.cpuFreq, auto: true, graph: true });
          lines.push({ text: powerText, value: powerKnown ? powerW : 0, color: p.P.watt, auto: true, graph: true });
        }
        return {
          main: fmtPercent(usage, 0), sub: freq,
          subExt: secondary ? `${freq} · ${powerText}` : freq,
          hasBar: true, bar: usage / 100, lines,
        };
      }
      case 'gpu': {
        const g = s.gpu || {};
        if (!g.available) {
          return { main: 'n/d', sub: '', hasBar: false, bar: 0, lines: [{ text: 'n/d', value: 0, color: p.dim, auto: false, graph: true }] };
        }
        const util = clampVal(g.usagePercent, 0, 100);
        const used = Math.max(0, num(g.vramUsedGb));
        const total = Math.max(0, num(g.vramTotalGb));
        const vramPct = total > 0 ? clamp(used * 100 / total, 0, 100) : 0;
        const mem = fmtMemory(used, total);
        const watts = fmtWatts(num(g.powerW));
        const tempC = num(g.temperatureC, 0);
        const tempKnown = Number.isFinite(num(g.temperatureC, NaN)) && tempC > 0;
        const tempText = tempKnown ? fmtTemperature(tempC) : 'n/d';
        const tempColor = tempKnown ? meterColor('gpu', tempC, true) : p.dim;
        const clockMhz = Math.max(0, num(g.clockMhz));
        const clockText = clockMhz > 0 ? fmtGigahertz(clockMhz) : 'n/d';
        const lines = [
          { text: fmtPercent(util, 0), value: util, color: p.gpuUse, auto: false, graph: true },
          { text: mem, value: vramPct, color: p.gpuVram, auto: false, graph: true },
        ];
        if (secondary) {
          lines.splice(1, 0, { text: tempText, value: tempC, color: tempColor, auto: true, graph: true });
          lines.push({ text: clockText, value: clockMhz, color: p.gpuUse, auto: true, graph: true });
          lines.push({ text: watts, value: Math.max(0, num(g.powerW)), color: p.gpuWatt, auto: true, graph: true });
        }
        return {
          main: fmtPercent(util, 0),
          sub: secondary ? `${tempText} · ${mem}` : mem,
          subExt: secondary ? `${tempText} · ${mem} · ${clockText} · ${watts}` : `${mem} · ${watts}`,
          hasBar: true, bar: util / 100, lines,
        };
      }
      case 'ram': {
        const r = s.ram || {};
        const pct = clampVal(r.usagePercent, 0, 100);
        const mem = fmtMemory(Math.max(0, num(r.usedGb)), Math.max(0, num(r.totalGb)));
        const speed = nonEmptyStr(r.speedText) ? r.speedText : '';
        const lines = secondary
          ? [
            { text: fmtPercent(pct, 0), value: pct, color: p.ramMem, auto: false, graph: true },
            { text: mem, value: pct, color: p.ramMem, auto: false, graph: false },
            ...(speed ? [{ text: speed, value: 0, color: p.ramSpeed, auto: false, graph: false }] : []),
          ]
          : [{ text: mem, value: pct, color: p.ramMem, auto: false, graph: true }];
        return { main: mem, sub: secondary ? speed : '', hasBar: true, bar: pct / 100, lines };
      }
      case 'disk': {
        const d = s.disk || {};
        const read = Math.max(0, num(d.readBytesPerSecond));
        const write = Math.max(0, num(d.writeBytesPerSecond));
        const tempC = num(d.temperatureC, 0);
        const tempKnown = Number.isFinite(num(d.temperatureC, NaN)) && tempC > 0;
        const tempText = tempKnown ? fmtTemperature(tempC) : 'n/d';
        const tempColor = tempKnown ? meterColor('disk', tempC, true) : p.dim;
        const rpm = num(d.rpm, 0);
        const rpmText = rpm > 0 ? `${Math.round(rpm)} RPM` : 'RPM n/d';
        const lines = [
          { text: 'L ' + fmtRate(read), value: read, color: p.diskRead, auto: true, graph: true },
          { text: 'S ' + fmtRate(write), value: write, color: p.diskWrite, auto: true, graph: true },
        ];
        if (secondary) {
          lines.push({ text: tempText, value: tempC, color: tempColor, auto: true, graph: true });
          lines.push({ text: rpmText, value: 0, color: p.dim, auto: false, graph: false, title: rpm > 0 ? '' : T().rpmHint });
        }
        return {
          main: fmtRate(read), sub: 'S ' + fmtRate(write),
          subExt: secondary ? `S ${fmtRate(write)} · ${tempText} · ${rpmText}` : null,
          hasBar: false, bar: 0, lines,
        };
      }
      default:
        return { main: 'n/d', sub: '', hasBar: false, bar: 0, lines: [] };
    }
  }

  function rowText(el, r) {
    const texts = (r.lines || []).map((l) => l && l.text).filter(Boolean);
    if (el === 'net') {
      const extra = texts.slice(2).join(' · ');
      return `${texts[0] || '↓ —'}  ${texts[1] || ''}${extra ? ' · ' + extra : ''}`.trim();
    }
    return texts.length ? texts.join(' · ') : (r.sub ? `${r.main} · ${r.sub}` : r.main);
  }

  function ariaReadout(r) {
    return r.lines.filter((l) => l.text).map((l) => l.text).join(' · ') || 'n/d';
  }

  // ---------------- AI / DeepSeek (dati)

  function dsSaldo(ai) {
    const a = ai || {};
    return firstNonEmpty(a.deepSeekBalance, a.deep && a.deep.balance);
  }

  function dsSpeso(ai) {
    const a = ai || {};
    return firstNonEmpty(a.deepSeekSpent, a.deep && a.deep.spent);
  }

  function budgetRemain(budget, monthText, spent) {
    const b = num(budget, 0);
    const sp = Number(spent);
    if (!(b > 0) || !nonEmptyStr(monthText) || !Number.isFinite(sp)) return 'n/d';
    return fmtMoneyFixed(Math.max(0, b - sp));
  }

  function aiValues(ai) {
    const a = ai || {};
    const d = a.deep || {};
    const budgets = st.config.aiBudgets || {};
    // Il contratto usa `openaiMonth`; accettiamo anche `openAiMonth` (forma C#) per robustezza.
    const oaMonth = a.openaiMonth !== undefined ? a.openaiMonth : a.openAiMonth;
    const oaValue = a.openaiMonthValue !== undefined ? a.openaiMonthValue : a.openAiMonthValue;
    return {
      deepseek: {
        remaining: firstNonEmpty(a.deepSeekBalance, d.balance),
        spent: firstNonEmpty(a.deepSeekSpent, d.spent),
        tokens: 'n/d',
      },
      openai: {
        remaining: budgetRemain(budgets.openai, oaMonth, oaValue),
        spent: nonEmptyOrNd(oaMonth),
        tokens: nonEmptyOrNd(a.codexTokens),
      },
      anthropic: {
        remaining: budgetRemain(budgets.anthropic, a.anthropicMonth, a.anthropicMonthValue),
        spent: nonEmptyOrNd(a.anthropicMonth),
        tokens: nonEmptyOrNd(a.claudeTokens),
      },
    };
  }

  // ---------------- DOM helper + icone

  function E(tag, cls, text) {
    const n = document.createElement(tag);
    if (cls) n.className = cls;
    if (text !== undefined && text !== null) n.textContent = text;
    return n;
  }

  function iconEl(name, cls) {
    const span = E('span', 'wv-ico' + (cls ? ' ' + cls : ''));
    span.innerHTML = `<svg viewBox="0 0 16 16" aria-hidden="true" focusable="false" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round">${ICON_PATHS[name] || ''}</svg>`;
    return span;
  }

  // ---------------- serie interne

  function pushRaw(key, t, v) {
    const arr = st.raw[key];
    if (!arr) return;
    let val = Number(v);
    if (!Number.isFinite(val)) val = 0;
    const last = arr[arr.length - 1];
    if (last && t <= last.t) return;
    arr.push({ t, v: val });
    if (arr.length > MAX_POINTS) arr.splice(0, arr.length - MAX_POINTS);
  }

  function ingestHistory(history, snapshot) {
    const h = history && typeof history === 'object' ? history : {};
    const totalVram = num(snapshot && snapshot.gpu && snapshot.gpu.vramTotalGb, 0);
    for (const key of HISTORY_KEYS) {
      let pts = normalizePoints(h[key]);
      if (key === 'gpuVram') pts = pts.map((p) => ({ t: p.t, v: totalVram > 0 ? clamp(p.v * 100 / totalVram, 0, 100) : 0 }));
      else if (key === 'cpu' || key === 'gpuUsage' || key === 'ram') pts = pts.map((p) => ({ t: p.t, v: clamp(p.v, 0, 100) }));
      else pts = pts.map((p) => ({ t: p.t, v: Math.max(0, p.v) }));
      st.raw[key] = pts.slice(-MAX_POINTS);
    }
    st.raw.cpuFreq = [];
  }

  // Accoda lo snapshot alle serie (dedup per timestamp; cpu è sempre presente).
  function appendSnapshot(snapshot) {
    if (!snapshot || typeof snapshot !== 'object') return false;
    const parsed = Date.parse(snapshot.capturedUtc);
    const ts = Number.isFinite(parsed) ? parsed : Date.now();
    const lastCpu = st.raw.cpu.length ? st.raw.cpu[st.raw.cpu.length - 1].t : null;
    if (lastCpu !== null && ts <= lastCpu) return false;
    const cpu = snapshot.cpu || {};
    const gpu = snapshot.gpu || {};
    const ram = snapshot.ram || {};
    const disk = snapshot.disk || {};
    const net = snapshot.network || {};
  pushRaw('cpu', ts, clampVal(cpu.usagePercent, 0, 100));
  const mhz = num(cpu.currentMhz, 0);
  if (mhz > 0) pushRaw('cpuFreq', ts, mhz);
  const cpuPowerW = num(cpu.powerW, 0);
  if (cpuPowerW > 0) pushRaw('cpuPower', ts, cpuPowerW);
  const gpuAvail = !!gpu.available;
  pushRaw('gpuUsage', ts, gpuAvail ? clampVal(gpu.usagePercent, 0, 100) : 0);
  if (gpuAvail) {
    pushRaw('gpuTemp', ts, Math.max(0, num(gpu.temperatureC, 0)));
    const total = num(gpu.vramTotalGb, 0);
    if (total > 0) pushRaw('gpuVram', ts, clamp(num(gpu.vramUsedGb, 0) * 100 / total, 0, 100));
    const gpuClock = num(gpu.clockMhz, 0);
    if (gpuClock > 0) pushRaw('gpuClock', ts, gpuClock);
    pushRaw('gpuPower', ts, Math.max(0, num(gpu.powerW, 0)));
  }
  pushRaw('ram', ts, clampVal(ram.usagePercent, 0, 100));
  pushRaw('diskRead', ts, Math.max(0, num(disk.readBytesPerSecond, 0)));
  pushRaw('diskWrite', ts, Math.max(0, num(disk.writeBytesPerSecond, 0)));
  const diskTempC = num(disk.temperatureC, 0);
  if (diskTempC > 0) pushRaw('diskTemp', ts, diskTempC);
  pushRaw('netDown', ts, Math.max(0, num(net.downBytesPerSecond, 0)));
    pushRaw('netUp', ts, Math.max(0, num(net.upBytesPerSecond, 0)));
    return true;
  }

  // ---------------- grafici

  function clearCanvas(canvas) {
    if (!canvas) return;
    try {
      const ctx = canvas.getContext('2d');
      if (!ctx) return;
      ctx.setTransform(1, 0, 0, 1, 0, 0);
      ctx.clearRect(0, 0, canvas.width, canvas.height);
    } catch { /* canvas non disponibile */ }
  }

  function makeGraph({ mod, dual, series, seriesB, percent, colorA, colorB, name, current, max }) {
    const wrap = E('div', 'wv-graph wv-graph-' + mod);
    const cA = document.createElement('canvas');
    cA.className = 'wv-canvas';
    cA.setAttribute('role', 'img');
    cA.setAttribute('aria-label', name || '');
    wrap.append(cA);
    let cB = null;
    if (dual) {
      cB = document.createElement('canvas');
      cB.className = 'wv-canvas wv-canvas-b';
      cB.setAttribute('aria-hidden', 'true');
      wrap.append(cB);
    }
    st.charts.push({ canvasA: cA, canvasB: cB, series, seriesB: dual ? seriesB : null, dual: !!dual, percent: !!percent, colorA, colorB, name, current, max });
    return wrap;
  }

  function drawChart(ch) {
    const cfg = st.config;
    const seconds = clampVal(cfg.graphSeconds, 30, 600);
    const style = GRAPH_STYLES.includes(cfg.graphStyle) ? cfg.graphStyle : 'area';
    const ptsA = st.raw[ch.series] || [];
    const ptsB = ch.seriesB ? (st.raw[ch.seriesB] || []) : [];
    clearCanvas(ch.canvasA);
    if (ch.canvasB) clearCanvas(ch.canvasB);
    let cur = '';
    try { cur = ch.current ? String(ch.current() || '') : ''; } catch { cur = ''; }
    ch.canvasA.setAttribute('aria-label', T().chartAria(ch.name || '', cur, seconds));
    if (!ptsA.length && !ptsB.length) return;
    const lastA = ptsA.length ? ptsA[ptsA.length - 1].t : -Infinity;
    const lastB = ptsB.length ? ptsB[ptsB.length - 1].t : -Infinity;
    const now = Math.max(lastA, lastB);
    if (!Number.isFinite(now)) return;
    const base = { style, seconds, now, lineWidth: 1.4, min: 0 };
    const colA = typeof ch.colorA === 'function' ? ch.colorA() : (ch.colorA || DARK.ram);
    const colB = typeof ch.colorB === 'function' ? ch.colorB() : (ch.colorB || DARK.watt);
    let sharedMax;
    if (ch.dual && !ch.percent) {
      // Serie doppie: stessa scala per entrambi i canvas (max combinato * 1.18).
      const cutoff = now - seconds * 1000;
      let peak = 0;
      for (const p of ptsA) if (p.t >= cutoff && p.v > peak) peak = p.v;
      for (const p of ptsB) if (p.t >= cutoff && p.v > peak) peak = p.v;
      sharedMax = niceMax(Math.max(peak * 1.18, 1));
    }
    // Scala fissa opzionale (es. watt GPU 0..powerLimit); se assente/0 resta auto.
    let fixedMax = 0;
    if (typeof ch.max === 'function') {
      const v = Number(ch.max());
      if (Number.isFinite(v) && v > 0) fixedMax = v;
    }
    const optsA = { ...base, color: colA };
    if (ch.percent) optsA.percent = true;
    else if (sharedMax) optsA.max = sharedMax;
    else if (fixedMax) optsA.max = fixedMax;
    drawSpark(ch.canvasA, ptsA, optsA);
    if (ch.canvasB) {
      const optsB = { ...base, color: colB };
      if (ch.percent) optsB.percent = true;
      else if (sharedMax) optsB.max = sharedMax;
      else if (fixedMax) optsB.max = fixedMax;
      drawSpark(ch.canvasB, ptsB, optsB);
    }
  }

  // In tema chiaro drawDailyChart disegna le etichette in bianco (colori fissi in
  // charts.js): le ricoloriamo in scuro solo nelle fasce superiore/inferiore (etichette),
  // senza toccare le barre. ponytail: post-process locale; se charts.js esporrà i colori
  // delle etichette, rimuovere questo blocco.
  function remapDailyLabelsForLight(canvas) {
    const rect = canvas.getBoundingClientRect();
    if (!canvas.width || !canvas.height || !(rect.width > 0)) return;
    const dpr = canvas.width / rect.width;
    const ctx = canvas.getContext('2d');
    if (!ctx) return;
    const bands = [
      [0, Math.ceil(17 * dpr)],
      [Math.max(0, Math.floor(canvas.height - 15 * dpr)), canvas.height],
    ];
    for (const [y0, y1] of bands) {
      const h = y1 - y0;
      if (h <= 0) continue;
      try {
        const img = ctx.getImageData(0, y0, canvas.width, h);
        const data = img.data;
        for (let i = 0; i < data.length; i += 4) {
          if (data[i + 3] < 6) continue;
          const r = data[i], g = data[i + 1], b = data[i + 2];
          const mx = Math.max(r, g, b), mn = Math.min(r, g, b);
          if (mx - mn <= 24) { data[i] = 32; data[i + 1] = 32; data[i + 2] = 32; }
        }
        ctx.putImageData(img, 0, y0);
      } catch { /* lettura pixel non consentita */ }
    }
  }

  function drawDaily() {
    const dd = st.daily;
    if (!dd) return;
    const canvas = dd.canvas;
    clearCanvas(canvas);
    const ai = st.ai || {};
    const d = ai.deep || {};
    const days = (Array.isArray(d.days) ? d.days : []).slice(-7);
    if (!days.length || dd.card.hidden) {
      canvas.setAttribute('aria-label', T().consumption);
      return;
    }
    const list = days.map((day) => ({
      tokens: Math.max(0, num(day && day.tokens, 0)),
      cost: Math.max(0, num(day && day.cost, 0)),
      label: (day && day.label) || dayLabel(day && day.date),
    }));
    const p = palette();
    drawDailyChart(canvas, list, { valueKey: 'tokens', color: p.dsFill, unit: 'tokens', currency: d.currency || 'CNY' });
    if (st.theme === 'light') remapDailyLabelsForLight(canvas);
    let sum = 0;
    for (const x of list) sum += x.tokens;
    canvas.setAttribute('aria-label', T().dailyAria(fmtCompactTokens(sum), list.length));
    canvas.setAttribute('role', 'img');
  }

  function drawCharts() {
    if (!st.root) return;
    for (const ch of st.charts) {
      try { drawChart(ch); } catch (e) { console.error('[widget-renderer] grafico', e); }
    }
    try { drawDaily(); } catch (e) { console.error('[widget-renderer] grafico giorni', e); }
  }

  // ---------------- blocchi AI / DeepSeek

  function buildAiBlock(panelScale) {
    const S = T();
    const wrap = E('div', 'wv-ai' + (panelScale ? ' wv-ai-panel' : ''));
    const providers = (st.config.aiProviders || []).filter((p) => PROVIDER_KEYS.includes(p));
    if (!providers.length) {
      wrap.append(E('div', 'wv-ai-empty', S.noProvider));
      return wrap;
    }
    const B = palette().P;
    const toneOf = { deepseek: B.ok, openai: B.netDown, anthropic: B.watt };
    const refs = [];
    providers.forEach((prov, idx) => {
      const block = E('div', 'wv-ai-provider' + (idx === 0 ? ' is-first' : ''));
      block.dataset.provider = prov;
      block.style.setProperty('--tone', toneOf[prov]);
      const pname = prov === 'openai' ? 'ChatGPT' : prov === 'anthropic' ? 'Claude' : 'DeepSeek';
      block.append(E('div', 'wv-ai-name', pname));
      const vals = [];
      for (const [key, label] of [['remaining', S.remaining], ['spent', S.consumed], ['tokens', S.tokens]]) {
        const row = E('div', 'wv-ai-row');
        row.dataset.kind = key;
        row.append(E('span', 'wv-ai-label', label));
        const val = E('span', 'wv-ai-val', '—');
        row.append(val);
        block.append(row);
        vals.push(val);
      }
      refs.push({ prov, vals });
      wrap.append(block);
    });
    st.updaters.push(() => {
      const data = aiValues(st.ai || {});
      for (const ref of refs) {
        const v = data[ref.prov] || { remaining: 'n/d', spent: 'n/d', tokens: 'n/d' };
        ref.vals[0].textContent = v.remaining;
        ref.vals[1].textContent = v.spent;
        ref.vals[2].textContent = v.tokens;
      }
    });
    return wrap;
  }

  function buildAiCard(extraCls) {
    const card = E('div', 'wv-card wv-ai-card' + (extraCls ? ' ' + extraCls : ''));
    card.dataset.el = 'ai';
    card.append(E('div', 'wv-card-title', elName('ai')));
    card.append(buildAiBlock(false));
    return card;
  }

  function buildDsMini(extraCls) {
    const S = T();
    const card = E('div', 'wv-card wv-ds-mini' + (extraCls ? ' ' + extraCls : ''));
    card.dataset.el = 'ds';
    card.append(E('div', 'wv-card-title', elName('ds')));
    const vals = [];
    for (const key of ['balance', 'spent']) {
      const row = E('div', 'wv-card-row wv-ds-row');
      row.append(E('span', 'wv-ds-mini-label', S[key]));
      const val = E('span', 'wv-ds-mini-val', '—');
      row.append(val);
      card.append(row);
      vals.push(val);
    }
    st.updaters.push(() => {
      const ai = st.ai || {};
      const p = palette();
      vals[0].textContent = dsSaldo(ai);
      vals[0].style.color = p.dsAccentText;
      vals[1].textContent = dsSpeso(ai);
      vals[1].style.color = p.dsHitText;
    });
    return card;
  }

  function buildDsPanel() {
    const S = T();
    const block = E('div', 'wv-ds-body');

    // ---- card saldo ----
    const bal = E('div', 'wv-ds-balance');
    const head = E('div', 'wv-ds-head');
    const headLab = E('span', 'wv-ds-head-label');
    headLab.append(iconEl('money', 'wv-ds-money'), E('span', '', S.balance));
    const chip = E('span', 'wv-ds-chip', '');
    chip.hidden = true;
    head.append(headLab, chip);
    const amount = E('div', 'wv-ds-amount', '—');
    const pair = E('div', 'wv-ds-pair');
    const mkStat = (ico, label) => {
      const box = E('div', 'wv-ds-stat');
      const h = E('div', 'wv-ds-stat-head');
      h.append(iconEl(ico, 'wv-ds-stat-ico'), E('span', 'wv-ds-stat-label', label));
      const v = E('div', 'wv-ds-stat-val', '—');
      box.append(h, v);
      return { box, v };
    };
    const today = mkStat('sun', S.today);
    const month = mkStat('calendar', S.month);
    pair.append(today.box, month.box);
    bal.append(head, amount, pair);
    block.append(bal);

    // ---- righe modello (max 3) ----
    const modelRows = [];
    for (let i = 0; i < 3; i++) {
      const box = E('div', 'wv-ds-model');
      box.hidden = true;
      const badge = E('div', 'wv-ds-badge');
      const bIco = iconEl('ai', 'wv-ds-badge-ico');
      badge.append(bIco);
      const main = E('div', 'wv-ds-model-main');
      const top = E('div', 'wv-ds-model-top');
      const name = E('span', 'wv-ds-model-name', '—');
      const cost = E('span', 'wv-ds-model-cost', '—');
      const meta = E('div', 'wv-ds-model-meta');
      const tokens = E('span', 'wv-ds-model-tokens', '—');
      const hit = E('span', 'wv-ds-model-hit', '—');
      const bar = E('div', 'wv-bar wv-ds-model-bar');
      bar.setAttribute('role', 'img');
      const fill = E('div', 'wv-bar-fill');
      bar.append(fill);
      top.append(name, cost);
      meta.append(tokens, hit);
      main.append(top, meta, bar);
      box.append(badge, main);
      block.append(box);
      modelRows.push({ box, badge, bIco, name, cost, tokens, hit, bar, fill });
    }

    // ---- grafico giornaliero ----
    const chartCard = E('div', 'wv-ds-chart-card');
    // Visibilità iniziale coerente con i dati già presenti: syncScale(true) misura anche
    // questo grafico quando distribuisce lo spazio extra (allungando il widget).
    const initDays = (((st.ai || {}).deep) || {}).days;
    chartCard.hidden = !Array.isArray(initDays) || initDays.length === 0;
    const chead = E('div', 'wv-ds-chart-head');
    const ctitle = E('span', 'wv-ds-chart-title');
    ctitle.append(iconEl('ds', 'wv-ds-chart-ico'), E('span', '', S.consumption));
    const ctotal = E('span', 'wv-ds-chart-total', '');
    chead.append(ctitle, ctotal);
    const canvas = document.createElement('canvas');
    canvas.className = 'wv-ds-canvas';
    canvas.setAttribute('role', 'img');
    canvas.setAttribute('aria-label', S.consumption);
    chartCard.append(chead, canvas);
    block.append(chartCard);
    st.daily = { canvas, card: chartCard, total: ctotal };

    // ---- hint usage token ----
    const hint = E('div', 'wv-ds-hint', '');
    hint.hidden = true;
    block.append(hint);

    st.updaters.push(() => {
      const ai = st.ai || {};
      const d = ai.deep || {};
      const p = palette();
      const hasDeep = nonEmptyStr(d.balance);
      const hasSummary = nonEmptyStr(ai.deepSeekBalance);
      const hasBalance = hasDeep || hasSummary;
      const amountText = hasDeep
        ? fmtCurrencyMoney(num(d.balanceValue, 0), d.currency || '')
        : hasSummary ? String(ai.deepSeekBalance) : 'n/d';
      amount.textContent = amountText;
      amount.style.color = p.dsAccentText;
      const available = !!d.available || (!hasDeep && hasSummary);
      const toneFill = available ? p.dsHit : p.warn;
      const toneText = available ? p.dsHitText : p.warn;
      chip.hidden = !hasBalance;
      chip.textContent = available ? S.available : S.unavailable;
      chip.style.color = toneText;
      chip.style.background = withAlpha(toneFill, 0.18);
      today.v.textContent = nonEmptyOrNd(d.todayCost);
      month.v.textContent = nonEmptyOrNd(d.monthCost);

      const models = Array.isArray(d.models) ? d.models : [];
      let totalTokens = 0;
      for (const m of models) totalTokens += Math.max(0, num(m && m.tokens, 0));
      const tones = [
        { fill: p.dsFill, text: p.dsAccentText },
        { fill: p.dsOut, text: p.dsOutText },
        { fill: p.dsHit, text: p.dsHitText },
      ];
      for (let i = 0; i < modelRows.length; i++) {
        const row = modelRows[i];
        const m = models[i];
        if (!m) { row.box.hidden = true; continue; }
        row.box.hidden = false;
        const tone = tones[i];
        const mTokens = Math.max(0, num(m.tokens, 0));
        const hitPct = Number.isFinite(Number(m.hitPct))
          ? Number(m.hitPct)
          : (mTokens > 0 ? clamp(num(m.hit, 0) * 100 / mTokens, 0, 100) : 0);
        const mName = nonEmptyStr(m.name) ? m.name : '—';
        row.name.textContent = mName;
        row.cost.textContent = fmtCurrencyMoney(num(m.cost, 0), d.currency || '');
        row.tokens.textContent = fmtCompactTokens(mTokens) + S.tokenSuffix;
        row.hit.textContent = `${fmtPercent(hitPct, 0)} ${S.cacheHit}`;
        row.hit.style.color = tone.text;
        row.badge.style.background = withAlpha(tone.fill, 0.18);
        row.bIco.style.color = tone.text;
        row.fill.style.background = tone.fill;
        const share = totalTokens > 0 ? clamp(mTokens / totalTokens, 0, 1) : 0;
        row.fill.style.width = (share * 100).toFixed(2) + '%';
        row.fill.style.minWidth = share > 0 ? '2px' : '0px';
        row.bar.setAttribute('aria-label', `${mName}: ${fmtTokens(mTokens)} token, ${fmtPercent(hitPct, 0)} ${S.cacheHit}`);
      }

      const days = Array.isArray(d.days) ? d.days : [];
      const last7 = days.slice(-7);
      chartCard.hidden = last7.length === 0;
      if (last7.length) {
        let sum = 0;
        for (const day of last7) sum += Math.max(0, num(day && day.tokens, 0));
        ctotal.textContent = `${S.total} ${fmtCompactTokens(sum)}`;
      } else {
        ctotal.textContent = '';
      }
      const hasUsage = typeof d.usageOk === 'boolean' ? d.usageOk : (models.length > 0 || days.length > 0);
      // Il suggerimento dice cosa manca o che i dati non sono aggiornati: prima l'uso
      // (token/errore/timeout), poi (se l'uso funziona ma il saldo no) il saldo.
      const statusParts = String(d.status || '').split(' · ').map((x) => x.trim()).filter(Boolean);
      const usagePart = statusParts.find((x) => /^DeepSeek uso/i.test(x)) || '';
      const saldoPart = statusParts.find((x) => /^DeepSeek saldo/i.test(x)) || '';
      const usageMsg = usagePart.replace(/^DeepSeek uso:\s*/i, '');
      const usageStale = !!(d.usageStale && hasUsage);
      let hintText = '';
      if (!hasUsage) {
        hintText = usageMsg || S.dsHint;
      } else if (usageStale) {
        // Dati dell'ultima lettura riuscita: il backend li conserva quando il refresh
        // fallisce (es. timeout dell'endpoint costi) e li marca `usageStale`.
        const bits = [];
        if (usageMsg) bits.push(usageMsg);
        bits.push(S.dsStale);
        const t = new Date(String(d.usageFetchedUtc || ''));
        if (!Number.isNaN(t.getTime())) {
          const hh = String(t.getHours()).padStart(2, '0');
          const mm = String(t.getMinutes()).padStart(2, '0');
          bits.push(`${S.dsStaleAt} ${hh}:${mm}`);
        }
        if (!hasBalance) bits.push(saldoPart || S.dsBalanceHint);
        hintText = bits.join(' · ');
      } else if (!hasBalance) {
        hintText = saldoPart || S.dsBalanceHint;
      }
      hint.hidden = !hintText;
      hint.textContent = hintText;
      hint.title = hintText;
    });
    return block;
  }

  // ---------------- trigger informativi / refresh

  function infoTrigger(el) {
    const name = elName(el);
    if (st.preview) {
      const sp = E('span', 'wv-info wv-info-static');
      sp.append(iconEl('info'));
      sp.setAttribute('aria-hidden', 'true');
      return sp;
    }
    const btn = E('button', 'wv-info');
    btn.type = 'button';
    btn.append(iconEl('info'));
    btn.setAttribute('aria-label', T().detailsOf(name));
    btn.title = T().detailsOf(name);
    btn.setAttribute('aria-haspopup', 'dialog');
    btn.setAttribute('aria-expanded', 'false');
    btn.addEventListener('click', (e) => {
      e.stopPropagation();
      toggleDetail(el, btn);
    });
    return btn;
  }

  function refreshTrigger() {
    if (st.preview) {
      const sp = E('span', 'wv-refresh wv-refresh-static');
      sp.append(iconEl('refresh'));
      sp.setAttribute('aria-hidden', 'true');
      return sp;
    }
    const btn = E('button', 'wv-refresh');
    btn.type = 'button';
    btn.append(iconEl('refresh'));
    const label = T().refresh;
    btn.setAttribute('aria-label', label);
    btn.title = label;
    btn.addEventListener('click', (e) => {
      e.stopPropagation();
      if (st.aiRefreshing) return;
      if (opts.onRefreshAi) opts.onRefreshAi();
    });
    if (st.aiRefreshing) btn.classList.add('is-refreshing');
    st.refreshBtn = btn;
    return btn;
  }

  // ---------------- popup dettagli (solo live)

  function detailSignature(el, s) {
    const cpuCores = Array.isArray(s && s.cpu && s.cpu.cores) ? s.cpu.cores : [];
    const gpu = (s && s.gpu) || {};
    const engines = Array.isArray(gpu.engines) ? gpu.engines : [];
    const disk = (s && s.disk) || {};
    const volumes = Array.isArray(disk.volumes) ? disk.volumes : [];
    switch (el) {
      case 'cpu': return 'cpu|' + cpuCores.map((c) => (c && c.name) || '').join('|');
      case 'gpu': return 'gpu|' + (gpu.available ? 1 : 0) + '|' + engines.map((e) => (e && e.name) || '').join('|');
      case 'disk': return 'disk|' + (disk.available ? 1 : 0) + '|' + volumes.map((v) => (v && v.name) || '').join('|');
      default: return el;
    }
  }

  function addDetailRow(parent, updaters, label, valueFn, percentFn, toneFn) {
    const row = E('div', 'wv-drow');
    const top = E('div', 'wv-drow-top');
    const lab = E('span', 'wv-drow-label', label);
    const val = E('span', 'wv-drow-val', '—');
    top.append(lab, val);
    row.append(top);
    let fill = null;
    if (typeof percentFn === 'function') {
      const bar = E('div', 'wv-bar wv-dbar');
      fill = E('div', 'wv-bar-fill');
      bar.append(fill);
      row.append(bar);
    }
    parent.append(row);
    updaters.push((s) => {
      const text = valueFn(s);
      val.textContent = text || 'n/d';
      if (fill && typeof percentFn === 'function') {
        const p = clampVal(percentFn(s), 0, 100);
        const color = toneFn ? toneFn() : palette().text;
        val.style.color = color;
        fill.style.background = color;
        fill.style.width = p.toFixed(2) + '%';
      }
    });
  }

  function buildDetailRows(el, parent, updaters, s0) {
    const S = T();
    const B = palette().P;
    const s = s0 || {};
    if (el === 'cpu') {
      addDetailRow(parent, updaters, S.totalRow,
        (x) => fmtPercent(num(x && x.cpu && x.cpu.usagePercent, 0), 0),
        (x) => num(x && x.cpu && x.cpu.usagePercent, 0),
        () => palette().P.cpu);
      const cores = Array.isArray(s.cpu && s.cpu.cores) ? s.cpu.cores : [];
      if (!cores.length) {
        addDetailRow(parent, updaters, S.cores, () => S.waiting);
        return;
      }
      cores.forEach((core, i) => {
        addDetailRow(parent, updaters, (core && core.name) || `Core ${i}`,
          (x) => {
            const c = x && x.cpu && Array.isArray(x.cpu.cores) ? x.cpu.cores[i] : null;
            return c ? fmtPercent(num(c.percent, 0), 0) : 'n/d';
          },
          (x) => {
            const c = x && x.cpu && Array.isArray(x.cpu.cores) ? x.cpu.cores[i] : null;
            return c ? num(c.percent, 0) : 0;
          },
          () => palette().P.cpu);
      });
      return;
    }
    if (el === 'gpu') {
      const g = s.gpu || {};
      if (!g.available) {
        addDetailRow(parent, updaters, S.usage, () => 'n/d', () => 0, () => palette().P.gpu);
        addDetailRow(parent, updaters, S.gpuName, () => 'n/d');
        return;
      }
      addDetailRow(parent, updaters, S.usage,
        (x) => (x && x.gpu && x.gpu.available ? fmtPercent(num(x.gpu.usagePercent, 0), 0) : 'n/d'),
        (x) => (x && x.gpu && x.gpu.available ? num(x.gpu.usagePercent, 0) : 0),
        () => palette().P.gpu);
      const engines = Array.isArray(g.engines) ? g.engines : [];
      if (!engines.length) {
        addDetailRow(parent, updaters, S.engine, () => S.waiting);
        return;
      }
      engines.forEach((engine, i) => {
        addDetailRow(parent, updaters, (engine && engine.name) || `Engine ${i}`,
          (x) => {
            const e = x && x.gpu && Array.isArray(x.gpu.engines) ? x.gpu.engines[i] : null;
            return e ? fmtPercent(num(e.percent, 0), 0) : 'n/d';
          },
          (x) => {
            const e = x && x.gpu && Array.isArray(x.gpu.engines) ? x.gpu.engines[i] : null;
            return e ? num(e.percent, 0) : 0;
          },
          () => palette().P.gpu);
      });
      return;
    }
    if (el === 'ram') {
      addDetailRow(parent, updaters, S.frequency, (x) => {
        const txt = x && x.ram && x.ram.speedText;
        return nonEmptyStr(txt) ? txt : 'n/d';
      });
      addDetailRow(parent, updaters, S.memory, (x) => fmtMemory(
        Math.max(0, num(x && x.ram && x.ram.usedGb, 0)),
        Math.max(0, num(x && x.ram && x.ram.totalGb, 0)),
      ));
      return;
    }
    if (el === 'disk') {
      const d = s.disk || {};
      const volumes = Array.isArray(d.volumes) ? d.volumes : [];
      if (!volumes.length) {
        addDetailRow(parent, updaters, S.disks, (x) => {
          const avail = !!(x && x.disk && x.disk.available);
          return avail ? S.waiting : 'n/d';
        });
        return;
      }
      volumes.forEach((vol, i) => {
        const label = `${(vol && vol.name) || '—'} · ${fixed1(vol && vol.totalGb)} GB`;
        addDetailRow(parent, updaters, label, (x) => {
          const v = x && x.disk && Array.isArray(x.disk.volumes) ? x.disk.volumes[i] : null;
          return v ? S.freeGb(fixed1(v.freeGb)) : 'n/d';
        });
      });
      return;
    }
    // rete
    addDetailRow(parent, updaters, S.adapter, (x) => {
      const name = x && x.network && x.network.adapterName;
      return nonEmptyStr(name) ? name : 'n/d';
    });
    addDetailRow(parent, updaters, S.link, (x) => fmtLinkRate(num(x && x.network && x.network.linkBitsPerSecond, 0)));
  }

  function updateDetailPosition() {
    const p = st.popup;
    if (!p || !p.popup) return;
    const popup = p.popup;
    popup.dataset.theme = st.theme;
    popup.style.setProperty('--wv-u', String(st.u));
    popup.style.setProperty('--wv-ts', String(st.ts));
    popup.style.setProperty('--wv-rs', String(st.rs));
    popup.style.setProperty('--wv-fit', '1');
    const trigger = p.trigger;
    if (!trigger || !trigger.isConnected) return;
    const tr = trigger.getBoundingClientRect();
    const rect = popup.getBoundingClientRect();
    const vw = window.innerWidth || document.documentElement.clientWidth || 1024;
    const vh = window.innerHeight || document.documentElement.clientHeight || 768;
    const margin = 8;
    let left = tr.left;
    if (left + rect.width > vw - margin) left = vw - margin - rect.width;
    if (left < margin) left = margin;
    let top = tr.bottom + 6;
    if (top + rect.height > vh - margin) {
      const above = tr.top - 6 - rect.height;
      top = above >= margin ? above : Math.max(margin, vh - margin - rect.height);
    }
    popup.style.left = Math.round(left) + 'px';
    popup.style.top = Math.round(top) + 'px';
    popup.style.visibility = 'visible';
  }

  function updateDetail(forceRebuild) {
    const p = st.popup;
    if (!p) return;
    const s = st.snapshot || {};
    const sig = detailSignature(p.el, s);
    if (forceRebuild || sig !== p.sig) {
      p.sig = sig;
      p.updaters = [];
      p.popup.innerHTML = '';
      const card = E('div', 'wv-detail-card');
      const inner = E('div', 'wv-detail-inner');
      const scroll = E('div', 'wv-detail-scroll');
      scroll.append(E('div', 'wv-detail-title', `${elName(p.el)} · ${T().details}`));
      buildDetailRows(p.el, scroll, p.updaters, s);
      inner.append(scroll);
      card.append(inner);
      p.popup.append(card);
    }
    for (const u of p.updaters) {
      try { u(s); } catch (e) { console.error('[widget-renderer] dettaglio', e); }
    }
    updateDetailPosition();
  }

  function openDetail(el, trigger) {
    if (st.preview) return;
    closePopup(false);
    const popup = E('div', 'wv-detail');
    popup.setAttribute('role', 'dialog');
    popup.setAttribute('aria-label', `${elName(el)} · ${T().details}`);
    popup.dataset.theme = st.theme;
    popup.style.visibility = 'hidden';
    document.body.append(popup);
    st.popup = { el, trigger, popup, sig: '', updaters: [] };
    if (trigger) trigger.setAttribute('aria-expanded', 'true');
    updateDetail(true);
  }

  function closePopup(refocus) {
    const p = st.popup;
    if (!p) return;
    st.popup = null;
    if (p.popup && p.popup.parentNode) p.popup.parentNode.removeChild(p.popup);
    if (p.trigger) {
      p.trigger.setAttribute('aria-expanded', 'false');
      if (refocus) { try { p.trigger.focus(); } catch { /* */ } }
    }
  }

  function toggleDetail(el, trigger) {
    if (st.preview) return;
    if (st.popup && st.popup.el === el) { closePopup(false); return; }
    openDetail(el, trigger);
  }

  function onDocPointerDown(e) {
    const p = st.popup;
    if (!p) return;
    if (p.popup.contains(e.target)) return;
    if (p.trigger && p.trigger.contains(e.target)) return;
    closePopup(false);
  }

  function onDocKeyDown(e) {
    if (e.key === 'Escape' && st.popup) {
      e.stopPropagation();
      closePopup(true);
    }
  }

  // ---------------- layout: righe compatte

  function buildRows(cfg) {
    const S = T();
    const wrap = E('div', 'wv-rows');
    for (const el of elementsOf(cfg)) {
      if (el === 'ai') { wrap.append(buildAiBlock(false)); continue; }
      if (el === 'ds') {
        const row = E('div', 'wv-row wv-row-ds');
        const val = E('span', 'wv-row-val', '—');
        row.append(E('span', 'wv-row-label', elName('ds')), val);
        wrap.append(row);
        st.updaters.push(() => {
          const ai = st.ai || {};
          val.textContent = `${S.balance} ${dsSaldo(ai)} · ${S.spent} ${dsSpeso(ai)}`;
        });
        continue;
      }
      const row = E('div', 'wv-row' + (cfg.showSecondary ? ' is-ext' : ''));
      row.dataset.el = el;
      if (el === 'disk' && cfg.showSecondary) row.title = S.rpmHint;
      const label = E('span', 'wv-row-label', elName(el));
      const val = E('span', 'wv-row-val', '—');
      const spec = rowSeries(el);
      const graph = makeGraph({
        mod: 'rows', dual: !!spec.dual, series: spec.series, seriesB: spec.seriesB, percent: spec.percent,
        colorA: () => { const l = readout(el, st.snapshot).lines[0]; return l ? l.color : palette().ramMem; },
        colorB: () => { const l = readout(el, st.snapshot).lines[1]; return l ? l.color : palette().watt; },
        name: chartName(spec.nameKey),
        current: () => ariaReadout(readout(el, st.snapshot)),
      });
      row.append(label, val, graph);
      wrap.append(row);
      st.updaters.push(() => {
        val.textContent = rowText(el, readout(el, st.snapshot));
      });
    }
    return wrap;
  }

  function rowSeries(el) {
    switch (el) {
      case 'net': return { series: 'netDown', seriesB: 'netUp', dual: true, percent: false, nameKey: 'net' };
      case 'disk': return { series: 'diskRead', seriesB: 'diskWrite', dual: true, percent: false, nameKey: 'disk' };
      case 'cpu': return { series: 'cpu', percent: true, nameKey: 'cpu' };
      case 'gpu': return { series: 'gpuUsage', percent: true, nameKey: 'gpu' };
      default: return { series: 'ram', percent: true, nameKey: 'ram' };
    }
  }

  // ---------------- layout: card per elemento

  function cardRowCount(cfg, el) {
    const sec = !!cfg.showSecondary;
    switch (el) {
      case 'net': return sec ? 3 : 2;
      case 'cpu': return sec ? 3 : 1;
      case 'gpu': return sec ? 5 : 2;
      case 'ram': return sec ? 3 : 1;
      case 'disk': return sec ? 4 : 2;
      default: return 2;
    }
  }

  function cardRowHasGraph(el, i) {
    switch (el) {
      case 'net': return i < 2;
      case 'cpu': return i < 3;
      case 'gpu': return i < 5;
      case 'ram': return i === 0;
      case 'disk': return i < 3;
      default: return false;
    }
  }

  function cardSeries(el, i) {
    switch (el) {
      case 'net':
        return i === 0
          ? { series: 'netDown', percent: false, nameKey: 'netDown' }
          : { series: 'netUp', percent: false, nameKey: 'netUp' };
      case 'cpu':
        if (i === 0) return { series: 'cpu', percent: true, nameKey: 'cpuUse' };
        if (i === 1) return { series: 'cpuFreq', percent: false, nameKey: 'cpuFreq' };
        return { series: 'cpuPower', percent: false, nameKey: 'cpuPower' };
      case 'gpu':
        if (i === 0) return { series: 'gpuUsage', percent: true, nameKey: 'gpuUse' };
        if (i === 1) return { series: 'gpuTemp', percent: false, nameKey: 'gpuTemp' };
        if (i === 2) return { series: 'gpuVram', percent: true, nameKey: 'gpuVram' };
        if (i === 3) return { series: 'gpuClock', percent: false, nameKey: 'gpuClock' };
        return { series: 'gpuPower', percent: false, nameKey: 'gpuPower' };
      case 'ram':
        return { series: 'ram', percent: true, nameKey: 'ramUse' };
      default:
        if (i === 0) return { series: 'diskRead', percent: false, nameKey: 'diskRead' };
        if (i === 1) return { series: 'diskWrite', percent: false, nameKey: 'diskWrite' };
        return { series: 'diskTemp', percent: false, nameKey: 'diskTemp' };
    }
  }

  function buildCards(cfg) {
    const wrap = E('div', 'wv-cards');
    for (const el of elementsOf(cfg)) {
      if (el === 'ai') { wrap.append(buildAiCard('')); continue; }
      if (el === 'ds') { wrap.append(buildDsMini('')); continue; }
      const card = E('div', 'wv-card wv-card-metric');
      card.dataset.el = el;
      card.append(E('div', 'wv-card-title', elName(el)));
      const count = cardRowCount(cfg, el);
      const rows = [];
      for (let i = 0; i < count; i++) {
        const hasGraph = cardRowHasGraph(el, i);
        const row = E('div', 'wv-card-row' + (hasGraph ? ' has-graph' : ''));
        const val = E('span', 'wv-card-val', '—');
        row.append(val);
        if (hasGraph) {
          const spec = cardSeries(el, i);
          const isPower = el === 'gpu' && i === 4;
          const graph = makeGraph({
            mod: 'cards', dual: false, series: spec.series, seriesB: null, percent: spec.percent,
            colorA: () => { const l = readout(el, st.snapshot).lines[i]; return l ? l.color : palette().text; },
            name: chartName(spec.nameKey),
            current: () => { const l = readout(el, st.snapshot).lines[i]; return l ? l.text : ''; },
            // Watt GPU: scala 0..powerLimit (se nota), altrimenti auto.
            max: isPower ? () => Math.max(0, num(st.snapshot && st.snapshot.gpu && st.snapshot.gpu.powerLimitW, 0)) : null,
          });
          row.append(graph);
        }
        card.append(row);
        rows.push({ row, val });
      }
      wrap.append(card);
      st.updaters.push(() => {
        const r = readout(el, st.snapshot);
        for (let i = 0; i < rows.length; i++) {
          const line = r.lines[i];
          if (!line) { rows[i].row.hidden = true; continue; }
          const visible = i === 0 || !!line.text;
          rows[i].row.hidden = !visible;
          rows[i].val.textContent = line.text || '—';
          rows[i].row.title = line.title || '';
        }
      });
    }
    return wrap;
  }

  // ---------------- layout: tessere

  function tileSeries(el) {
    switch (el) {
      case 'net': return { series: 'netDown', seriesB: 'netUp', dual: true, percent: false, nameKey: 'net' };
      case 'disk': return { series: 'diskRead', seriesB: 'diskWrite', dual: true, percent: false, nameKey: 'disk' };
      case 'cpu': return { series: 'cpu', percent: true, nameKey: 'cpuUse' };
      case 'gpu': return { series: 'gpuUsage', percent: true, nameKey: 'gpuUse' };
      default: return { series: 'ram', percent: true, nameKey: 'ramUse' };
    }
  }

  function buildTile(el) {
    const tile = E('div', 'wv-tile');
    tile.dataset.el = el;
    if (st.config.showSecondary) tile.classList.add('is-ext');
    if (el === 'disk' && st.config.showSecondary) tile.title = T().rpmHint;
    tile.append(iconEl(el, 'wv-tile-icon'));
    tile.append(E('div', 'wv-tile-name', elName(el)));
    const main = E('div', 'wv-tile-main', '—');
    tile.append(main);
    let barWrap = null;
    let barFill = null;
    if (el !== 'disk') {
      barWrap = E('div', 'wv-tile-bar wv-bar');
      barFill = E('div', 'wv-bar-fill');
      barWrap.append(barFill);
      tile.append(barWrap);
    }
    const spec = tileSeries(el);
    const graph = makeGraph({
      mod: 'tiles', dual: !!spec.dual, series: spec.series, seriesB: spec.seriesB, percent: spec.percent,
      colorA: () => { const l = readout(el, st.snapshot).lines[0]; return l ? l.color : palette().ramMem; },
      colorB: () => { const l = readout(el, st.snapshot).lines[1]; return l ? l.color : palette().watt; },
      name: chartName(spec.nameKey),
      current: () => ariaReadout(readout(el, st.snapshot)),
    });
    tile.append(graph);
    const sub = E('div', 'wv-tile-sub', '');
    tile.append(sub);
    st.updaters.push(() => {
      const r = readout(el, st.snapshot);
      const ramTile = el === 'ram';
      const sec = !!st.config.showSecondary;
      main.textContent = ramTile ? fmtPercent(r.bar * 100, 0) : r.main;
      sub.textContent = ramTile
        ? r.main + (sec && r.sub ? ' · ' + r.sub : '')
        : ((sec && r.subExt) ? r.subExt : r.sub);
      if (barWrap && barFill) {
        barWrap.hidden = !r.hasBar;
        const line = r.lines[0];
        if (line) barFill.style.background = line.color;
        barFill.style.width = (clamp(r.bar, 0, 1) * 100).toFixed(2) + '%';
      }
    });
    return tile;
  }

  function buildTiles(cfg) {
    const wrap = E('div', 'wv-tiles');
    const els = elementsOf(cfg);
    const metricCount = els.filter((e) => METRIC_KEYS.includes(e)).length;
    const cols = metricCount === 1 ? 1 : 2;
    let grid = null;
    const flush = () => { if (grid) { wrap.append(grid); grid = null; } };
    for (const el of els) {
      if (el === 'ai') { flush(); wrap.append(buildAiCard('wv-ai-card-tiles')); continue; }
      if (el === 'ds') { flush(); wrap.append(buildDsMini('wv-ds-mini-tiles')); continue; }
      if (!grid) {
        grid = E('div', 'wv-tiles-grid');
        grid.style.gridTemplateColumns = `repeat(${cols}, minmax(0, 1fr))`;
      }
      grid.append(buildTile(el));
    }
    flush();
    return wrap;
  }

  // ---------------- layout: pannello / pannello con grafici

  function panelMetric(key, snapshot) {
    const s = snapshot && typeof snapshot === 'object' ? snapshot : {};
    const g = s.gpu || {};
    const gpuAvail = !!g.available;
    if (key === 'cpu.use') {
      const u = clampVal(s.cpu && s.cpu.usagePercent, 0, 100);
      return { text: fmtPercent(u, 1), percent: u, graphValue: u };
    }
    if (key === 'gpu.use') {
      const u = gpuAvail ? clampVal(g.usagePercent, 0, 100) : 0;
      return { text: gpuAvail ? fmtPercent(u, 1) : 'n/d', percent: u, graphValue: u };
    }
    if (key === 'gpu.vram') {
      const total = Math.max(0, num(g.vramTotalGb, 0));
      const ok = gpuAvail && total > 0;
      const used = Math.max(0, num(g.vramUsedGb, 0));
      const p = ok ? clamp(used * 100 / total, 0, 100) : 0;
      return { text: ok ? fmtMemory(used, total) : 'n/d', percent: p, graphValue: p };
    }
    if (key === 'ram.pct') {
      const pct = clampVal(s.ram && s.ram.usagePercent, 0, 100);
      return { text: fmtPercent(pct, 1), percent: pct, graphValue: pct };
    }
    // 'ram.use' (Metriche estese disattivate): testo in GB come nella 2.4.0.
    const pct = clampVal(s.ram && s.ram.usagePercent, 0, 100);
    return {
      text: fmtMemory(Math.max(0, num(s.ram && s.ram.usedGb, 0)), Math.max(0, num(s.ram && s.ram.totalGb, 0))),
      percent: pct, graphValue: pct,
    };
  }

  const PANEL_SERIES = {
    'cpu.use': 'cpu', 'gpu.use': 'gpuUsage', 'gpu.vram': 'gpuVram', 'ram.pct': 'ram', 'ram.use': 'ram',
  };

  function metricRow(element, key, label, graphs, isTemp, isLast) {
    const row = E('div', 'wv-prow' + (isTemp ? ' is-temp' : '') + (isLast ? ' is-last' : ''));
    const top = E('div', 'wv-prow-top');
    top.append(E('span', 'wv-prow-label', label));
    const val = E('span', 'wv-prow-val', '—');
    top.append(val);
    row.append(top);
    const bar = E('div', 'wv-bar wv-pbar');
    const fill = E('div', 'wv-bar-fill');
    bar.append(fill);
    row.append(bar);
    const tone = { color: palette().ok };
    if (graphs) {
      const graph = makeGraph({
        mod: 'panel', dual: false, series: PANEL_SERIES[key], percent: true,
        colorA: () => tone.color,
        name: chartName(key === 'ram.pct' ? 'ramUse' : key),
        current: () => panelMetric(key, st.snapshot).text,
      });
      row.append(graph);
    }
    st.updaters.push(() => {
      const m = panelMetric(key, st.snapshot);
      val.textContent = m.text;
      const p = clamp(m.percent, 0, 100);
      const color = meterColor(element, p, isTemp);
      tone.color = color;
      val.style.color = color;
      fill.style.background = color;
      fill.style.width = p.toFixed(2) + '%';
    });
    return row;
  }

  function pairRow(element, graphs) {
    const S = T();
    const isDisk = element === 'disk';
    const sides = isDisk
      ? [
        { pos: 'left', label: S.read, key: 'diskRead', nameKey: 'diskRead', color: () => palette().diskRead, value: (s) => fmtRate(Math.max(0, num(s && s.disk && s.disk.readBytesPerSecond, 0))) },
        { pos: 'right', label: S.write, key: 'diskWrite', nameKey: 'diskWrite', color: () => palette().diskWrite, value: (s) => fmtRate(Math.max(0, num(s && s.disk && s.disk.writeBytesPerSecond, 0))) },
      ]
      : [
        { pos: 'left', label: S.upload, key: 'netUp', nameKey: 'netUp', color: () => palette().netUp, value: (s) => fmtRate(Math.max(0, num(s && s.network && s.network.upBytesPerSecond, 0))) },
        { pos: 'right', label: S.download, key: 'netDown', nameKey: 'netDown', color: () => palette().netDown, value: (s) => fmtRate(Math.max(0, num(s && s.network && s.network.downBytesPerSecond, 0))) },
      ];
    const pair = E('div', 'wv-pair');
    const refs = [];
    for (const side of sides) {
      const cell = E('div', 'wv-pair-cell wv-pair-' + side.pos);
      const val = E('span', 'wv-pair-val', '—');
      cell.append(E('span', 'wv-pair-label', side.label), val);
      if (graphs) {
        const graph = makeGraph({
          mod: 'pair', dual: false, series: side.key, seriesB: null, percent: false,
          colorA: side.color,
          name: chartName(side.nameKey),
          current: () => side.value(st.snapshot),
        });
        cell.append(graph);
      }
      pair.append(cell);
      refs.push({ side, val });
    }
    st.updaters.push(() => {
      for (const ref of refs) {
        ref.val.textContent = ref.side.value(st.snapshot);
        ref.val.style.color = ref.side.color();
      }
    });
    return pair;
  }

  // Metriche estese accanto all'icona ⓘ del titolo di sezione (layout Pannello e
  // Pannello + grafici): frequenza e watt di CPU/GPU, temperatura e RPM del disco,
  // GB della RAM, link della rete. I grafici restano quelli principali dell'elemento
  // (per la GPU la memoria resta la riga VRAM con grafico; per disco/rete le due
  // letture restano la coppia di grafici).
  function sectionExt(el, snapshot) {
    const s = snapshot && typeof snapshot === 'object' ? snapshot : {};
    switch (el) {
      case 'cpu': {
        const c = s.cpu || {};
        const mhz = Math.max(0, num(c.currentMhz, 0));
        const w = num(c.powerW, NaN);
        const power = Number.isFinite(w) && w > 0 ? fmtWatts(w) : 'n/d';
        return { text: `${mhz > 0 ? fmtGigahertz(mhz) : 'n/d'} · ${power}` };
      }
      case 'gpu': {
        const g = s.gpu || {};
        if (!g.available) return { text: 'n/d' };
        const t = num(g.temperatureC, 0);
        const temp = Number.isFinite(num(g.temperatureC, NaN)) && t > 0 ? fmtTemperature(t) : 'n/d';
        const mhz = Math.max(0, num(g.clockMhz, 0));
        const clock = mhz > 0 ? fmtGigahertz(mhz) : 'n/d';
        const watts = fmtWatts(Math.max(0, num(g.powerW, 0)));
        return { text: `${temp} · ${clock} · ${watts}` };
      }
      case 'ram': {
        const r = s.ram || {};
        return { text: fmtMemory(Math.max(0, num(r.usedGb, 0)), Math.max(0, num(r.totalGb, 0))) };
      }
      case 'disk': {
        const d = s.disk || {};
        const t = num(d.temperatureC, 0);
        const temp = Number.isFinite(num(d.temperatureC, NaN)) && t > 0 ? fmtTemperature(t) : 'n/d';
        const rpm = num(d.rpm, 0);
        const rpmText = rpm > 0 ? `${Math.round(rpm)} RPM` : 'RPM n/d';
        return { text: `${temp} · ${rpmText}`, title: rpm > 0 ? '' : T().rpmHint };
      }
      case 'net': {
        const link = num(s.network && s.network.linkBitsPerSecond, 0);
        return { text: link > 0 ? fmtLinkRate(link) : 'n/d' };
      }
      default:
        return null;
    }
  }

  function buildSection(el, graphs) {
    const S = T();
    const cfg = st.config;
    const section = E('section', 'wv-section');
    section.dataset.el = el;
    const head = E('div', 'wv-section-head');
    const title = E('div', 'wv-section-title');
    title.append(iconEl(el, 'wv-section-icon'), E('span', 'wv-section-label', elName(el)));
    if (METRIC_KEYS.includes(el)) title.append(infoTrigger(el));
    head.append(title);
    if (el === 'ds') head.append(refreshTrigger());
    else if (cfg.showSecondary) {
      const ext = sectionExt(el, st.snapshot);
      if (ext) {
        const span = E('span', 'wv-section-ext', ext.text);
        if (ext.title) span.title = ext.title;
        head.append(span);
        st.updaters.push((snap) => {
          const next = sectionExt(el, snap);
          if (!next) return;
          span.textContent = next.text;
          span.title = next.title || '';
        });
      }
    }
    section.append(head);
    if (el === 'ds') {
      section.append(buildDsPanel());
      return section;
    }
    const card = E('div', 'wv-panel-card');
    switch (el) {
      case 'cpu':
        card.append(metricRow('cpu', 'cpu.use', S.usage, graphs, false, true));
        break;
      case 'gpu':
        card.append(metricRow('gpu', 'gpu.use', S.usage, graphs, false, false));
        card.append(metricRow('gpu', 'gpu.vram', S.vram, graphs, false, true));
        break;
      case 'ram':
        card.append(metricRow('ram', cfg.showSecondary ? 'ram.pct' : 'ram.use', S.usage, graphs, false, true));
        break;
      case 'disk':
        card.append(pairRow('disk', graphs));
        break;
      case 'net':
        card.append(pairRow('net', graphs));
        break;
      case 'ai':
        card.append(buildAiBlock(true));
        break;
      default:
        break;
    }
    section.append(card);
    return section;
  }

  function buildPanel(cfg, graphs) {
    const S = T();
    const wrap = E('div', 'wv-panel');
    if (cfg.showTitle) {
      const title = E('div', 'wv-title-row');
      title.append(iconEl('ai', 'wv-title-icon'), E('span', 'wv-title-text', S.title));
      wrap.append(title);
    }
    for (const el of elementsOf(cfg)) wrap.append(buildSection(el, graphs));
    return wrap;
  }

  // ---------------- tema, scala, ciclo di vita

  function resolveTheme(mode) {
    if (mode === 'light') return 'light';
    if (mode === 'dark') return 'dark';
    const mql = st.mql || (window.matchMedia ? window.matchMedia('(prefers-color-scheme: light)') : null);
    return mql && mql.matches ? 'light' : 'dark';
  }

  function applyThemeVars() {
    if (!st.root) return;
    st.theme = resolveTheme(st.config.theme);
    st.root.dataset.theme = st.theme;
    st.root.dataset.layout = st.config.layout;
    st.root.dataset.language = st.language;
  }

  function setScaleVars(fit, innerW, extra = 0) {
    if (!st.root) return;
    const c = st.config;
    const w = Math.max(1, innerW !== undefined ? innerW : (st.root.clientWidth - 24));
    const ts = c.textScale * c.uiScale * fit;
    const rs = c.rowScale * c.uiScale * fit;
    const u = clamp(w / 211, 0.62, 2.4) * c.textScale * c.uiScale * fit;
    st.ts = ts; st.rs = rs; st.u = u;
    const root = st.root;
    root.style.setProperty('--wv-ts', String(ts));
    root.style.setProperty('--wv-rs', String(rs));
    root.style.setProperty('--wv-u', String(u));
    root.style.setProperty('--wv-fit', String(fit));
    root.style.setProperty('--wv-ghs', String(clampVal(c.graphHeightScale, 0.4, 3)));
    root.style.setProperty('--wv-gws', clampVal(c.graphWidthScale, 0.3, 4) + 'fr');
    root.style.setProperty('--wv-extra', String(Math.max(0, extra)) + 'px');
  }

  // Calcola scala dalla larghezza e, in live, il fattore fit (come WidgetWindow C#).
  function syncScale(measureFit) {
    if (!st.root) return false;
    const root = st.root;
    const innerW = Math.max(1, root.clientWidth - 24);
    const prevFit = st.fit;
    const prevW = st.innerW;
    const prevExtra = st.extra || 0;
    let fit = st.preview ? 1 : st.fit;
    let extra = 0;
    if (!st.preview && measureFit) {
      fit = 1;
      setScaleVars(1, innerW, 0);
      const avail = root.clientHeight - 20; // padding verticale 10+10; il bordo è escluso da clientHeight
      // offsetHeight = altezza di layout, immune a eventuali transform di antenati (Hub).
      const natural = st.content.offsetHeight;
      // Oltre ai grafici dei sensori, partecipa allo spazio extra anche il grafico
      // giornaliero DeepSeek (quando visibile): il widget DeepSeek non ha altri grafici.
      const dailyVisible = !!(st.daily && st.daily.card && !st.daily.card.hidden);
      const chartCount = st.charts.length + (dailyVisible ? 1 : 0);
      if (avail > 0 && natural > avail + 0.5) {
        // Non ci sta: si cerca la scala PIÙ GRANDE che entra (come Rebuild classico).
        // La scala non è esattamente proporzionale (spazi e righe seguono il fattore):
        // si corregge sul contenuto davvero misurato, provando anche a risalire se il
        // primo tentativo lascia spazio.
        let tryFit = clamp(avail / natural, 0.2, 1);
        let bestFit = tryFit;
        let bestH = -1;
        for (let pass = 0; pass < 5; pass++) {
          setScaleVars(tryFit, innerW, 0);
          const h = st.content.offsetHeight;
          if (h <= avail + 0.5) {
            if (h > bestH) { bestH = h; bestFit = tryFit; }
            if (avail - h <= 1) break;
            tryFit = Math.min(1, tryFit * avail / h);
          } else {
            tryFit = Math.max(0.2, tryFit * avail / h);
          }
        }
        fit = bestFit;
        setScaleVars(fit, innerW, 0);
      } else if (avail > 0 && chartCount > 0 && avail - natural > 0.5) {
        // Avanza spazio: lo prendono i grafici, in parti uguali (extraGraph del classico).
        // Così allargando/allungando la finestra il contenuto riempie tutto lo spazio.
        const n = chartCount;
        extra = (avail - natural) / n;
        for (let i = 0; i < 3; i++) {
          setScaleVars(1, innerW, extra);
          const h = st.content.offsetHeight;
          const diff = avail - h;
          if (Math.abs(diff) <= 1) break;
          extra = Math.max(0, extra + diff / n);
        }
      }
    }
    st.innerW = innerW;
    st.fit = fit;
    st.extra = extra;
    setScaleVars(fit, innerW, extra);
    return fit !== prevFit || innerW !== prevW || Math.abs(extra - prevExtra) > 0.25;
  }

  function updateAll() {
    if (!st.root) return;
    const s = st.snapshot || {};
    const ai = st.ai || {};
    for (const u of st.updaters) {
      try { u(s, ai); } catch (e) { console.error('[widget-renderer]', e); }
    }
    drawCharts();
    if (st.popup) {
      try { updateDetail(false); } catch (e) { console.error('[widget-renderer] dettaglio', e); }
    }
  }

  function handleResize() {
    if (!st.root || st.roBusy) return;
    st.roBusy = true;
    try {
      syncScale(true);
      updateAll();
    } finally {
      st.roBusy = false;
    }
  }

  function rebuildView() {
    if (!st.root) return;
    closePopup(false);
    st.charts = [];
    st.updaters = [];
    st.daily = null;
    st.refreshBtn = null;
    st.content.innerHTML = '';
    st.content.className = 'wv-content';
    applyThemeVars();
    st.fit = 1;
    st.extra = 0;
    setScaleVars(1);
    const cfg = st.config;
    let layoutEl;
    switch (cfg.layout) {
      case 'cards': layoutEl = buildCards(cfg); break;
      case 'tiles': layoutEl = buildTiles(cfg); break;
      case 'panel': layoutEl = buildPanel(cfg, false); break;
      case 'panelgraph': layoutEl = buildPanel(cfg, true); break;
      default: layoutEl = buildRows(cfg); break;
    }
    st.content.append(layoutEl);
    if (!st.preview) syncScale(true);
    updateAll();
    if (st.refreshBtn) {
      st.refreshBtn.classList.toggle('is-refreshing', !!st.aiRefreshing);
      st.refreshBtn.setAttribute('aria-busy', st.aiRefreshing ? 'true' : 'false');
    }
  }

  // ---------------- API pubblica

  function mount(container, data = {}) {
    if (!container || typeof container.append !== 'function') return;
    if (st.root) destroy();
    st.container = container;
    st.preview = opts.preview;
    const d = data && typeof data === 'object' ? data : {};
    st.language = d.language === 'en' ? 'en' : 'it';
    setLocale(st.language);
    st.config = withDefaults(d.config);
    st.snapshot = d.snapshot && typeof d.snapshot === 'object' ? d.snapshot : {};
    st.ai = d.ai && typeof d.ai === 'object' ? d.ai : {};
    st.aiRefreshing = false;
    st.raw = emptyRaw();
    st.charts = [];
    st.updaters = [];
    st.daily = null;
    st.popup = null;
    st.refreshBtn = null;
    st.fit = 1;
    st.extra = 0;
    st.innerW = 0;

    st.mql = typeof window.matchMedia === 'function' ? window.matchMedia('(prefers-color-scheme: light)') : null;
    st.onMq = () => {
      if (!st.root) return;
      const prev = st.theme;
      applyThemeVars();
      if (st.theme !== prev) updateAll();
    };
    if (st.mql && st.mql.addEventListener) st.mql.addEventListener('change', st.onMq);

    const root = E('div', 'wv-root');
    root.dataset.layout = st.config.layout;
    const content = E('div', 'wv-content');
    root.append(content);
    container.append(root);
    st.root = root;
    st.content = content;
    st.built = true;
    applyThemeVars();
    setScaleVars(1);

    ingestHistory(d.history, st.snapshot);
    appendSnapshot(st.snapshot);

    if (typeof ResizeObserver !== 'undefined') {
      st.ro = new ResizeObserver(() => handleResize());
      st.ro.observe(root);
    }
    if (!st.preview) {
      document.addEventListener('pointerdown', onDocPointerDown, true);
      document.addEventListener('keydown', onDocKeyDown, true);
    }
    rebuildView();
  }

  function setConfig(next) {
    const cfg = withDefaults(next);
    const sameShape = st.root ? configSignature(st.config) === configSignature(cfg) : false;
    st.config = cfg;
    if (!st.root) return;
    if (!sameShape) { rebuildView(); return; }
    applyThemeVars();
    syncScale(true);
    updateAll();
  }

  function setSnapshot(next) {
    if (!next || typeof next !== 'object') return;
    st.snapshot = next;
    if (!st.root) return;
    appendSnapshot(next);
    updateAll();
  }

  function setAi(next) {
    st.ai = next && typeof next === 'object' ? next : {};
    if (!st.root) return;
    updateAll();
    if (!st.preview) {
      // Il grafico giornaliero DeepSeek compare/scompare con i dati: ricalcola lo spazio
      // extra (e la scala) e ridisegna sul nuovo formato.
      syncScale(true);
      updateAll();
    }
  }

  function setLanguage(lang) {
    const l = lang === 'en' ? 'en' : 'it';
    if (l === st.language) return;
    st.language = l;
    setLocale(l);
    if (st.root) rebuildView();
  }

  function setAiRefreshing(flag) {
    st.aiRefreshing = !!flag;
    if (st.refreshBtn) {
      st.refreshBtn.classList.toggle('is-refreshing', st.aiRefreshing);
      st.refreshBtn.setAttribute('aria-busy', st.aiRefreshing ? 'true' : 'false');
    }
  }

  // Altezza naturale completa del pannello (px CSS) a fit = 1, per "Adatta altezza".
  function getRequiredHeight() {
    if (!st.root || !st.content) return 0;
    const root = st.root;
    const prevFit = st.fit;
    const prevExtra = st.extra || 0;
    const innerW = Math.max(1, root.clientWidth - 24);
    setScaleVars(1, innerW, 0);
    const cs = getComputedStyle(root);
    // offsetHeight non risente di transform applicati dall'Hub (palco in fit, miniature).
    const h = st.content.offsetHeight
      + (parseFloat(cs.paddingTop) || 0) + (parseFloat(cs.paddingBottom) || 0)
      + (parseFloat(cs.borderTopWidth) || 0) + (parseFloat(cs.borderBottomWidth) || 0);
    setScaleVars(prevFit, innerW, prevExtra);
    return Math.ceil(h);
  }

  function closePopups() {
    closePopup(false);
  }

  function destroy() {
    if (st.ro) { try { st.ro.disconnect(); } catch { /* */ } st.ro = null; }
    if (st.mql && st.onMq) {
      if (st.mql.removeEventListener) st.mql.removeEventListener('change', st.onMq);
      st.mql = null;
      st.onMq = null;
    }
    document.removeEventListener('pointerdown', onDocPointerDown, true);
    document.removeEventListener('keydown', onDocKeyDown, true);
    closePopup(false);
    if (st.root && st.root.parentNode) st.root.parentNode.removeChild(st.root);
    st.root = null;
    st.content = null;
    st.container = null;
    st.built = false;
    st.charts = [];
    st.updaters = [];
    st.daily = null;
    st.refreshBtn = null;
    st.raw = emptyRaw();
    st.snapshot = {};
    st.ai = {};
  }

  return {
    mount,
    setConfig,
    setSnapshot,
    setAi,
    setLanguage,
    getRequiredHeight,
    destroy,
    // extra (non richiesti dal contratto, usati da widget.js)
    getRoot: () => st.root,
    setAiRefreshing,
    closePopups,
  };
}
