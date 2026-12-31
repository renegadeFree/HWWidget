// ============================================================================
// HWWidget · Hub di controllo — «Banco di misura»
// hub.js · UI locale, nessuna risorsa remota, nessun dato finto.
// ============================================================================

import {
  setLocale, fmtRate, fmtLinkRate, fmtMemory, fmtPercent, fmtTemperature,
  fmtGigahertz, fmtClock, esc, clamp,
} from './shared/format.js';
import { drawSpark } from './shared/charts.js';
import { createWidgetView } from './shared/widget-renderer.js';
import {
  effectiveCornerRadius,
  normalizeCornerProfile,
  normalizeGlobalCorner,
  isCleanCorner,
  dwmCornerRadius,
  normalizeWidgetCorner,
  CORNER_MAX,
} from './shared/corners.js';

/* ----------------------------------------------------------------------------
 * 1. Bridge Tauri
 * -------------------------------------------------------------------------- */
const { invoke } = window.__TAURI__?.core ?? {};
const { listen } = window.__TAURI__?.event ?? {};
const HAS_BRIDGE = typeof invoke === 'function' && typeof listen === 'function';

/* ----------------------------------------------------------------------------
 * 2. Costanti, glifi, palette
 * -------------------------------------------------------------------------- */
const APP_TITLE = 'HWWidget';
const MAX_WIDGETS = 32;
const AI_PROVIDERS = ['deepseek', 'openai', 'anthropic'];
const HISTORY_KEEP_MS = 600000;

// Glifi Segoe Fluent Icons (verificati sul font SegoeIcons.ttf; fallback: Segoe MDL2 Assets).
const ICONS = {
  home: '\uE80F', settings: '\uE713', add: '\uE710', edit: '\uE70F', delete: '\uE74D', refresh: '\uE72C',
  warn: '\uE7BA', check: '\uE73E', close: '\uE711', down: '\uE70D', up: '\uE70E', left: '\uE76B', right: '\uE76C',
  lock: '\uE72E', eye: '\uE890', eyeOff: '\uED1A', copy: '\uE8C8', external: '\uE8A7', folder: '\uE838', folderOpen: '\uE8B7',
  play: '\uE768', pause: '\uE769', power: '\uE7E8', minimize: '\uE921', x: '\uE8BB',
  info: '\uE946', error: '\uE783', ok: '\uE930', sync: '\uE895', clock: '\uE823',
  globe: '\uE774', ethernet: '\uE839', network: '\uE968', cpu: '\uE950', gpu: '\uE7FC', ram: '\uE964',
  upload: '\uE898', download: '\uE896', bolt: '\uE945', pin: '\uE718', unpin: '\uE77A', keyboard: '\uE765',
  shield: '\uEA18', key: '\uE8D7', robot: '\uE99A', robot2: '\uE9D2', list: '\uE8FD', palette: '\uE790',
  sun: '\uE706', moon: '\uE708', sliders: '\uE9E9', fullscreen: '\uE740', chart: '\uE9F9', help: '\uE9CE',
  wrench: '\uE90F', undo: '\uE7A7', grid: '\uE80A', monitor: '\uE7F4', devices: '\uE772',
};
const SPINNER = '<span class="spinner" aria-hidden="true"></span>';

// Colori delle metriche (fedeltà widget; §2.2 del design).
const PALETTE = {
  cpu: { dark: '#A78BFA', light: '#6B4AE8' },
  gpu: { dark: '#FFB84D', light: '#D17A00' },
  gpuVram: { dark: '#8FA6C6', light: '#5B7294' },
  gpuWatt: { dark: '#FF8A65', light: '#E05A1E' },
  ram: { dark: '#4FD1C5', light: '#008F86' },
  netDown: { dark: '#4CC2FF', light: '#0A84FF' },
  netUp: { dark: '#6CCB5F', light: '#28A745' },
  diskRead: { dark: '#4CC2FF', light: '#0A84FF' },
  diskWrite: { dark: '#FF8A65', light: '#E05A1E' },
  ds: { dark: '#4D6BFE', light: '#3B55D9' },
};
const METRIC_DEFAULT_KEY = { cpu: 'cpu', gpu: 'gpu', ram: 'ram', disk: 'diskRead', net: 'netDown', ds: 'ds' };

// Swatch selezionabili (Colori metriche e Accento).
const SWATCHES = [
  { hex: '#4CC2FF', it: 'Blu', en: 'Blue' },
  { hex: '#5CD66E', it: 'Verde', en: 'Green' },
  { hex: '#FFB84D', it: 'Ambra', en: 'Amber' },
  { hex: '#FF5B5B', it: 'Rosso', en: 'Red' },
  { hex: '#A78BFA', it: 'Viola', en: 'Violet' },
  { hex: '#4FD1C5', it: 'Turchese', en: 'Turquoise' },
  { hex: '#FF7AC6', it: 'Rosa', en: 'Pink' },
  { hex: '#B0B6BF', it: 'Grigio', en: 'Grey' },
];
const DEFAULT_APPEARANCE = { theme: 'dark', accent: '#4CC2FF', defaultBackdrop: 'blur', defaultPanelOpacity: 0.45, uiScale: 1, reduceMotion: false, widgetCornerRadius: -1 };
const DEFAULT_PREFS = {
  language: 'it', aiRefreshMinutes: 15, autoUpdate: true, autostart: false,
  hudHotkey: 'Ctrl+Alt+H', reduceMotion: false, theme: 'dark', accent: '#4CC2FF',
  uiScale: 1, defaultBackdrop: 'blur', defaultPanelOpacity: 0.45,
  ...DEFAULT_APPEARANCE,
};
const DEFAULT_SECRETS = {
  deepseekApiKey: false, deepseekUsageToken: false, openaiAdminKey: false,
  anthropicAdminKey: false, readable: true, error: '',
};

const ELEMENT_KEYS = ['net', 'cpu', 'gpu', 'ram', 'disk', 'ai', 'ds'];
const DEFAULT_ROW_ORDER = ['net', 'cpu', 'gpu', 'ram', 'disk', 'ai', 'ds'];
const DEFAULT_PANEL_ORDER = ['cpu', 'gpu', 'ram', 'disk', 'net', 'ai', 'ds'];
const ELEMENT_META = {
  net: { name: ['Rete', 'Network'], icon: 'network' },
  cpu: { name: ['CPU', 'CPU'], icon: 'cpu' },
  gpu: { name: ['GPU', 'GPU'], icon: 'gpu' },
  ram: { name: ['RAM', 'RAM'], icon: 'ram' },
  disk: { name: ['Disco', 'Disk'], icon: 'disk' },
  ai: { name: ['AI', 'AI'], icon: 'ai' },
  ds: { name: ['DeepSeek', 'DeepSeek'], icon: 'ds' },
};
const LAYOUTS = [
  { value: 'rows', name: ['Righe', 'Rows'], mono: ['RIGHE', 'ROWS'] },
  { value: 'cards', name: ['Card', 'Cards'], mono: ['CARD', 'CARDS'] },
  { value: 'tiles', name: ['Tessere', 'Tiles'], mono: ['TESSERE', 'TILES'] },
  { value: 'panel', name: ['Pannello', 'Panel'], mono: ['PANNELLO', 'PANEL'] },
  { value: 'panelgraph', name: ['Pannello + grafici', 'Panel + graphs'], mono: ['PANNELLO + GRAFICI', 'PANEL + GRAPHS'] },
];
const BACKDROPS = [
  { value: 'blur', name: ['Acrylic sfocato', 'Blurred acrylic'] },
  { value: 'mica', name: ['Mica', 'Mica'] },
  { value: 'micaalt', name: ['Mica Alt', 'Mica Alt'] },
  { value: 'acrylic', name: ['Acrylic DWM', 'Acrylic DWM'] },
  { value: 'none', name: ['Pannello pieno', 'Solid panel'] },
];
const THEME_OPTIONS = [
  { value: 'system', name: ['Come Windows', 'Follow Windows'] },
  { value: 'dark', name: ['Scuro', 'Dark'] },
  { value: 'light', name: ['Chiaro', 'Light'] },
];
const GRAPH_STYLES = [
  { value: 'area', name: ['Area', 'Area'] },
  { value: 'line', name: ['Linea', 'Line'] },
  { value: 'bars', name: ['Barre', 'Bars'] },
  { value: 'step', name: ['Scalini', 'Step'] },
];
const GRAPH_SECONDS_OPTIONS = [30, 60, 120, 180, 300, 600];
const GRAPH_INTERVAL_OPTIONS = [0.5, 1, 2];
const AI_INTERVAL_OPTIONS = [5, 15, 60, 180];

// Catalogo dei preset (stessi 8 preset del backend; descrizioni UI IT/EN).
const PRESETS = [
  { key: 'tutto', group: 'combo', label: 'TUTTO', recommended: true, layout: 'rows', elements: ['net', 'cpu', 'gpu', 'ram', 'disk'], width: 360, height: 170,
    desc: ['CPU, GPU, RAM, disco e rete in un unico pannello.', 'CPU, GPU, RAM, disk and network in one compact panel.'] },
  { key: 'cpugpu', group: 'combo', label: 'CPU+GPU', layout: 'cards', elements: ['cpu', 'gpu'], width: 360, height: 300,
    desc: ['Due schede con i dati principali.', 'Two cards with the key readings.'] },
  { key: 'cpu', group: 'sensors', label: 'CPU', layout: 'tiles', elements: ['cpu'], width: 360, height: 260,
    desc: ['Utilizzo e frequenza della CPU.', 'CPU usage and clock speed.'] },
  { key: 'gpu', group: 'sensors', label: 'GPU', layout: 'tiles', elements: ['gpu'], width: 360, height: 260,
    desc: ['Utilizzo, temperatura e VRAM della scheda video.', 'Graphics usage, temperature and VRAM.'] },
  { key: 'ram', group: 'sensors', label: 'RAM', layout: 'tiles', elements: ['ram'], width: 360, height: 260,
    desc: ['Memoria utilizzata e frequenza.', 'Used memory and speed.'] },
  { key: 'net', group: 'sensors', label: 'RETE', layout: 'rows', elements: ['net'], width: 360, height: 170,
    desc: ['Upload e download dell’adattatore attivo.', 'Upload and download of the active adapter.'] },
  { key: 'ai', group: 'ai', label: 'AI', layout: 'panelgraph', elements: ['ai'], width: 360, height: 420,
    desc: ['Budget rimasto, budget consumato e token totali di DeepSeek, ChatGPT e Claude (solo numeri).', 'Remaining and spent budget plus total tokens for DeepSeek, ChatGPT and Claude (numbers only).'] },
  { key: 'ds', group: 'ai', label: 'DEEPSEEK', layout: 'panelgraph', elements: ['ds'], width: 360, height: 420,
    desc: ['Saldo, spesa di oggi e del mese, token e cache hit per modello, con grafico giornaliero.', 'Balance, today and monthly spend, tokens and cache hit per model, with a daily chart.'] },
];
const ADD_FILTERS = [
  { value: 'all', name: ['Tutti', 'All'] },
  { value: 'combo', name: ['Combinati', 'Combined'] },
  { value: 'sensors', name: ['Sensori', 'Sensors'] },
  { value: 'ai', name: ['AI', 'AI'] },
];
const PROVIDER_LABELS = { deepseek: 'DeepSeek', openai: 'ChatGPT', anthropic: 'Anthropic' };
const PROVIDER_SEG_LABELS = { deepseek: 'DeepSeek', openai: 'OpenAI', anthropic: 'Anthropic' };
const PROVIDER_CURRENCY = { deepseek: '¥', openai: '$', anthropic: '$' };

/* ----------------------------------------------------------------------------
 * 3. Dizionario IT/EN (voci principali; i messaggi del backend restano in IT)
 * -------------------------------------------------------------------------- */
const STR = {};
function t(key, vars = {}) {
  const row = STR[key];
  const lang = (typeof state !== 'undefined' && state.prefs && state.prefs.language === 'en') ? 1 : 0;
  let s = row ? (row[lang] ?? row[0]) : key;
  if (typeof s === 'function') s = s(vars);
  return String(s).replace(/\{(\w+)\}/g, (_, k) => (vars[k] !== undefined && vars[k] !== null ? String(vars[k]) : ''));
}
function langIndex() {
  return (typeof state !== 'undefined' && state.prefs && state.prefs.language === 'en') ? 1 : 0;
}
function L(it, en) { return langIndex() === 1 ? en : it; }
function LAYOUT(value) { return LAYOUTS.find((x) => x.value === value) || LAYOUTS[0]; }

Object.assign(STR, {
  'common.cancel': ['Annulla', 'Cancel'],
  'common.close': ['Chiudi', 'Close'],
  'common.save': ['Salva', 'Save'],
  'common.edit': ['Modifica', 'Edit'],
  'common.open': ['Apri', 'Open'],
  'common.retry': ['Riprova', 'Retry'],
  'common.apply': ['Applica', 'Apply'],
  'common.copy': ['Copia', 'Copy'],
  'common.hidden': ['Nascosto', 'Hidden'],
  'common.topmost': ['In primo piano', 'Always on top'],
  'common.element': ['elemento', 'element'],
  'common.elements': ['elementi', 'elements'],
  'common.widget': ['widget', 'widget'],
  'common.widgets': ['widget', 'widgets'],
  'common.unknownError': ['Errore imprevisto.', 'Unexpected error.'],
  'common.closeDialog': ['Chiudi', 'Close'],

  'nav.label': ['Sezioni', 'Sections'],
  'nav.plancia': ['Plancia', 'Overview'],
  'nav.widget': ['Widget', 'Widget'],
  'nav.add': ['Aggiungi', 'Add'],
  'nav.aspect': ['Aspetto', 'Appearance'],
  'nav.ai': ['AI & provider', 'AI & providers'],
  'nav.settings': ['Impostazioni', 'Settings'],
  'nav.tip.plancia': ['Plancia · Ctrl+1', 'Overview · Ctrl+1'],
  'nav.tip.widget': ['Widget · Ctrl+2', 'Widget · Ctrl+2'],
  'nav.tip.add': ['Aggiungi widget · Ctrl+3', 'Add widget · Ctrl+3'],
  'nav.tip.aspect': ['Aspetto · Ctrl+4', 'Appearance · Ctrl+4'],
  'nav.tip.ai': ['AI & provider · Ctrl+5', 'AI & providers · Ctrl+5'],
  'nav.tip.settings': ['Impostazioni · Ctrl+6', 'Settings · Ctrl+6'],
  'rail.engine': ['Motore attivo', 'Engine running'],
  'rail.enginePaused': ['Motore in pausa', 'Engine paused'],
  'rail.engineStale': ['Motore senza dati', 'Engine stale'],
  'rail.engineDown': ['Motore non disponibile', 'Engine unavailable'],
  'rail.engineTip': ['Motore attivo · v{version} · Hub aperto da {uptime}', 'Engine running · v{version} · Hub open for {uptime}'],
  'rail.engineTipPaused': ['Motore attivo · v{version} · letture in pausa', 'Engine running · v{version} · readings paused'],
  'rail.engineTipStale': ['Motore attivo · v{version} · nessun dato da {sec}s', 'Engine running · v{version} · no data for {sec}s'],

  'top.telemetry': ['Telemetria di sistema', 'System telemetry'],
  'metrics.cpu': ['CPU', 'CPU'],
  'metrics.gpu': ['GPU', 'GPU'],
  'metrics.ram': ['RAM', 'RAM'],
  'metrics.net': ['Rete', 'Network'],
  'win.group': ['Finestra', 'Window'],
  'win.min': ['Minimizza', 'Minimize'],
  'win.hide': ['Chiudi nel tray: i widget restano attivi', 'Close to tray: widgets stay active'],
  'win.quit': ['Esci da HWWidget…', 'Quit HWWidget…'],
  'status.live': ['Live · 1 s', 'Live · 1 s'],
  'status.paused': ['In pausa', 'Paused'],
  'status.stale': ['Dati non aggiornati da {sec}s', 'Data stale for {sec}s'],
  'status.idle': ['In attesa…', 'Waiting…'],
  'pause.on': ['Metti in pausa le letture (Ctrl+P)', 'Pause readings (Ctrl+P)'],
  'pause.off': ['Riprendi le letture (Ctrl+P)', 'Resume readings (Ctrl+P)'],
  'pause.onShort': ['Pausa', 'Pause'],
  'pause.offShort': ['Riprendi', 'Resume'],
  'pause.pausedToast': ['Letture in pausa: i valori restano congelati.', 'Readings paused: values are frozen.'],
  'pause.resumedToast': ['Letture riprese.', 'Readings resumed.'],

  'save.saved': ['Salvato ✓', 'Saved ✓'],
  'save.saving': ['Salvataggio…', 'Saving…'],
  'save.error': ['Salvataggio non riuscito', 'Save failed'],
  'toast.region': ['Notifiche', 'Notifications'],

  'theme.system': ['Sistema', 'System'],
  'theme.dark': ['Scuro', 'Dark'],
  'theme.light': ['Chiaro', 'Light'],
  'theme.followWindows': ['Come Windows', 'Follow Windows'],
  'backdrop.blur': ['Acrylic sfocato', 'Blurred acrylic'],
  'backdrop.mica': ['Mica', 'Mica'],
  'backdrop.micaalt': ['Mica Alt', 'Mica Alt'],
  'backdrop.acrylic': ['Acrylic DWM', 'Acrylic DWM'],
  'backdrop.none': ['Pannello pieno', 'Solid panel'],
  'layout.rows': ['Righe', 'Rows'],
  'layout.cards': ['Card', 'Cards'],
  'layout.tiles': ['Tessere', 'Tiles'],
  'layout.panel': ['Pannello', 'Panel'],
  'layout.panelgraph': ['Pannello + grafici', 'Panel + graphs'],

  'toast.winError': ['Operazione sulla finestra non riuscita: {msg}', 'Window action failed: {msg}'],
  'toast.prefsError': ['Preferenze non salvate: {msg}', 'Preferences not saved: {msg}'],
  'toast.widgetSaveError': ['Widget non salvato: {msg}', 'Widget not saved: {msg}'],
  'toast.bootstrapWarn': ['Avviso all’avvio: {msg}', 'Startup warning: {msg}'],

  'boot.loading': ['Caricamento dello stato…', 'Loading state…'],
  'boot.noBridgeTitle': ['Ambiente Tauri non disponibile', 'Tauri environment unavailable'],
  'boot.noBridgeBody': ['Questo Hub va aperto dall’app HWWidget: il bridge Tauri (invoke/listen) non è presente.', 'Open this Hub from the HWWidget app: the Tauri bridge (invoke/listen) is missing.'],
  'boot.errorTitle': ['Hub non avviato', 'Hub failed to start'],
  'boot.errorBody': ['Non è stato possibile leggere lo stato iniziale: {msg}', 'Could not read the initial state: {msg}'],
  'boot.retry': ['Riprova', 'Retry'],
  'boot.notFoundTitle': ['Widget non trovato', 'Widget not found'],
  'boot.notFoundBody': ['Il widget richiesto non esiste più o è stato eliminato. Torna alla Plancia per sceglierne un altro.', 'The requested widget no longer exists or was deleted. Go back to the Overview to pick another one.'],
  'boot.notFoundAction': ['Torna alla Plancia', 'Back to Overview'],
});

/* ----------------------------------------------------------------------------
 * 4. Stato locale
 * -------------------------------------------------------------------------- */
const bridgeState = { eventsBound: false };
const dirty = new Map();          // id -> { timer, seq, saving }
const prefsQueue = { timer: null, seq: 0, waiters: [] };
const segActions = new Map();     // nome segmented -> handler
let pageCleanups = [];
let popoverState = null;
const tipState = { timer: null, target: null, visible: false };
let watchdogTimer = null;
let sampleState = { switchOn: true, seg: 'b' };

const state = {
  ready: false,
  version: '',
  paths: {},
  widgets: [],
  prefs: clone(DEFAULT_PREFS),
  secrets: { ...DEFAULT_SECRETS },
  legacyKeysAvailable: false,
  snapshot: null,
  history: emptyHistory(),
  ai: {},
  warnings: [],
  hudActive: false,
  autostart: false,
  updatesEnabled: true,
  update: null,
  route: { name: 'plancia' },
  selectedId: null,
  paused: false,
  lastMetricsAt: 0,
  bootAt: Date.now(),
  aiRefreshing: false,
  aiBusy: false,
  aiBusyKind: '',
  lastProvider: 'deepseek',
  addFilter: 'all',
  creatingKey: null,
  planciaFit: false,
  editorFit: true,
  stageScale: 1,
  stageWidgetId: null,
  stageView: null,
  editorStageId: null,
  editorStageView: null,
  addPreviews: [],
  sampleView: null,
  sampleConfig: null,
  cornerProfile: { radius: 8, smallRadius: 4, source: 'windows' },
  prefsSave: 'saved',
  widgetSave: new Map(),       // id -> 'saved' | 'saving' | 'error'
  openSections: new Map(),     // widgetId -> Set(section)
  addCreated: new Map(),       // presetKey -> timestamp fine evidenziazione
};

/* ----------------------------------------------------------------------------
 * 5. Utility
 * -------------------------------------------------------------------------- */
const $ = (sel, root = document) => root.querySelector(sel);
const $$ = (sel, root = document) => Array.from(root.querySelectorAll(sel));

function clone(v) {
  if (v === undefined) return undefined;
  try { return JSON.parse(JSON.stringify(v)); } catch { return v; }
}

function icon(name, cls = '') {
  const ch = ICONS[name] || '';
  return `<span class="ic${cls ? ' ' + cls : ''}" aria-hidden="true">${ch}</span>`;
}

function errText(err) {
  if (err == null) return t('common.unknownError');
  if (typeof err === 'string') return err;
  if (err instanceof Error) return err.message || String(err);
  if (typeof err === 'object' && typeof err.message === 'string') return err.message;
  try { return JSON.stringify(err); } catch { return String(err); }
}

function setText(el, text) {
  if (el && el.textContent !== text) el.textContent = text;
}

function langTag() { return langIndex() === 1 ? 'en-US' : 'it-IT'; }
function fmtNum(v, digits = 0) {
  const n = Number.isFinite(Number(v)) ? Number(v) : 0;
  return new Intl.NumberFormat(langTag(), { minimumFractionDigits: digits, maximumFractionDigits: digits }).format(n);
}
function fmtScale(v, digits = 2) { return `${fmtNum(v, digits)}×`; }

function parseUtcMs(iso) {
  if (!iso) return 0;
  const ms = Date.parse(iso);
  return Number.isFinite(ms) ? ms : 0;
}
function fmtClockIso(iso) {
  const ms = parseUtcMs(iso);
  return ms ? fmtClock(new Date(ms)) : '';
}
function fmtUptime(ms) {
  const mins = Math.max(0, Math.floor(ms / 60000));
  if (mins < 60) return `${mins} min`;
  return `${Math.floor(mins / 60)} h ${mins % 60} min`;
}

const mqLight = window.matchMedia ? window.matchMedia('(prefers-color-scheme: light)') : null;
function resolvedTheme() {
  const th = state.prefs?.theme || 'dark';
  if (th === 'system') return (mqLight && mqLight.matches) ? 'light' : 'dark';
  return th === 'light' ? 'light' : 'dark';
}
function metricColor(key) {
  const entry = PALETTE[key] || PALETTE.cpu;
  return entry[resolvedTheme() === 'light' ? 'light' : 'dark'];
}
function cssVar(name) {
  return getComputedStyle(document.documentElement).getPropertyValue(name).trim() || '#4CC2FF';
}
function channelColor(elKey) {
  if (!elKey) return cssVar('--accent');
  if (elKey === 'ai' || elKey === 'ds') return cssVar('--accent');
  return metricColor(METRIC_DEFAULT_KEY[elKey] || elKey);
}

function displayName(w) {
  if (!w) return '';
  const chosen = String(w.name || '').trim();
  if (chosen) return chosen;
  const visible = elementsOf(w);
  if (!visible.length) return 'VUOTO';
  const all = ['net', 'cpu', 'gpu', 'ram', 'disk'].every((k) => visible.includes(k)) && !visible.includes('ai') && !visible.includes('ds');
  if (all) return 'TUTTO';
  const labels = { cpu: 'CPU', gpu: 'GPU', ram: 'RAM', disk: 'DISCO', net: 'RETE', ai: 'AI', ds: 'DEEPSEEK' };
  return visible.map((k) => labels[k] || k.toUpperCase()).join('+');
}

/* ----------------------------------------------------------------------------
 * 6. Preferenze, tema, lingua
 * -------------------------------------------------------------------------- */
function normalizePrefs(p) {
  const d = clone(DEFAULT_PREFS);
  const src = p && typeof p === 'object' ? p : {};
  for (const k of Object.keys(d)) {
    if (src[k] !== undefined && src[k] !== null) d[k] = src[k];
  }
  d.language = d.language === 'en' ? 'en' : 'it';
  d.aiRefreshMinutes = AI_INTERVAL_OPTIONS.includes(Number(d.aiRefreshMinutes)) ? Number(d.aiRefreshMinutes) : 15;
  d.theme = ['system', 'dark', 'light'].includes(d.theme) ? d.theme : 'dark';
  d.accent = /^#[0-9a-fA-F]{6}$/.test(String(d.accent || '')) ? String(d.accent).toUpperCase() : '#4CC2FF';
  d.uiScale = [0.9, 1, 1.1, 1.25].includes(Number(d.uiScale)) ? Number(d.uiScale) : 1;
  d.defaultBackdrop = ['blur', 'mica', 'micaalt', 'acrylic', 'none'].includes(d.defaultBackdrop) ? d.defaultBackdrop : 'blur';
  d.defaultPanelOpacity = clamp(Number.isFinite(Number(d.defaultPanelOpacity)) ? Number(d.defaultPanelOpacity) : 0.45, 0.3, 1);
  d.widgetCornerRadius = normalizeGlobalCorner(d.widgetCornerRadius);
  d.reduceMotion = !!d.reduceMotion;
  d.autoUpdate = d.autoUpdate !== false;
  d.autostart = !!d.autostart;
  d.hudHotkey = String(d.hudHotkey || 'Ctrl+Alt+H');
  return d;
}
function prefsEqual(a, b) { return JSON.stringify(normalizePrefs(a)) === JSON.stringify(normalizePrefs(b)); }

function applyPrefs() {
  const p = state.prefs;
  const root = document.documentElement;
  root.dataset.theme = resolvedTheme();
  root.dataset.reduceMotion = p.reduceMotion ? 'true' : 'false';
  root.style.setProperty('--accent', p.accent || '#4CC2FF');
  root.style.setProperty('--ui-scale', String(Number(p.uiScale) || 1));
  // Le etichette della rotaia restano compatte (11 px) anche con il testo UI ingrandito,
  // così "Impostazioni" non si spezza a metà parola negli 80 px della rotaia.
  root.style.setProperty('--rail-label-scale', String(Math.min(1, 1 / (Number(p.uiScale) || 1))));
  root.lang = p.language === 'en' ? 'en' : 'it';
  setLocale(p.language);
  applyStaticI18n();
}

function applyStaticI18n() {
  $$('[data-i18n]').forEach((el) => { setText(el, t(el.dataset.i18n)); });
  $$('[data-i18n-tip]').forEach((el) => { el.dataset.tip = t(el.dataset.i18nTip); });
  $$('[data-i18n-aria]').forEach((el) => { el.setAttribute('aria-label', t(el.dataset.i18nAria)); });
  updateRailTargets();
  if (state.ready) {
    if (state.route.name !== 'widget' || state.route.missing) {
      const el = $('#topPage');
      if (el) el.textContent = topPageLabel(state.route);
    }
    syncPauseUI();
    updateLiveStatus();
  }
}

function updateRailTargets() {
  const map = { plancia: 'plancia', widget: 'widget', aggiungi: 'add', aspetto: 'aspect', ai: 'ai', impostazioni: 'settings' };
  $$('.rail-item').forEach((a) => {
    const nav = a.dataset.nav;
    const key = map[nav] || nav;
    a.dataset.tip = t('nav.tip.' + key);
    a.setAttribute('aria-label', t('nav.' + key));
  });
  const w = selectedWidget();
  const rw = $('#railWidget');
  if (rw) rw.setAttribute('href', w ? `#/widget/${encodeURIComponent(w.id)}` : '#/aggiungi');
  const ra = $('#railAi');
  if (ra) ra.setAttribute('href', `#/ai/${state.lastProvider || 'deepseek'}`);
}

function syncPauseUI() {
  const paused = state.paused;
  const btn = $('#btnPause');
  if (btn) {
    setText($('#pauseIcon'), paused ? ICONS.play : ICONS.pause);
    const tip = paused ? t('pause.off') : t('pause.on');
    btn.dataset.tip = tip;
    btn.setAttribute('aria-label', tip);
    btn.setAttribute('aria-pressed', String(paused));
  }
  const pb = $('[data-action="plancia-pause"]');
  if (pb) {
    pb.setAttribute('aria-pressed', String(paused));
    const ico = pb.querySelector('.ic');
    if (ico) setText(ico, paused ? ICONS.play : ICONS.pause);
    const lbl = pb.querySelector('.pause-label');
    if (lbl) setText(lbl, paused ? t('pause.offShort') : t('pause.onShort'));
  }
}

function renderSaveState(el, status) {
  if (!el) return;
  el.classList.remove('is-saved', 'is-saving', 'is-error');
  el.classList.add(status === 'error' ? 'is-error' : status === 'saving' ? 'is-saving' : 'is-saved');
  if (status === 'saving') el.innerHTML = `${SPINNER}<span>${esc(t('save.saving'))}</span>`;
  else if (status === 'error') el.innerHTML = `${icon('warn')}<span>${esc(t('save.error'))}</span>`;
  else el.innerHTML = `<span>${esc(t('save.saved'))}</span>`;
  el.setAttribute('aria-live', 'polite');
}
function setPrefsSaveState(status) {
  state.prefsSave = status;
  $$('[data-prefs-save]').forEach((el) => renderSaveState(el, status));
}
function saveStateHtml() {
  return `<span class="save-state" data-prefs-save role="status"></span>`;
}
function hydrateSaveStates(root = document) {
  $$('[data-prefs-save]', root).forEach((el) => renderSaveState(el, state.prefsSave || 'saved'));
  $$('[data-widget-save-id]', root).forEach((el) => renderSaveState(el, state.widgetSave.get(el.dataset.widgetSaveId) || 'saved'));
}
function cssEscape(value) {
  if (window.CSS && typeof window.CSS.escape === 'function') return window.CSS.escape(String(value));
  return String(value).replace(/["\\]/g, '\\$&');
}
function setWidgetSaveState(id, status) {
  state.widgetSave.set(id, status);
  $$(`[data-widget-save-id="${cssEscape(id)}"]`).forEach((el) => renderSaveState(el, status));
}
function widgetSaveStateHtml(id) {
  return `<span class="save-state" data-widget-save-id="${esc(id)}" role="status"></span>`;
}

/* ----------------------------------------------------------------------------
 * 7. Dati: widget, preset, AI, metriche
 * -------------------------------------------------------------------------- */
function emptyHistory() {
  const o = {};
  for (const k of ['cpu', 'gpuUsage', 'gpuTemp', 'gpuVram', 'gpuPower', 'ram', 'diskRead', 'diskWrite', 'netDown', 'netUp']) o[k] = [];
  return o;
}
function normalizeHistory(h) {
  const out = emptyHistory();
  if (!h || typeof h !== 'object') return out;
  for (const k of Object.keys(out)) {
    const arr = Array.isArray(h[k]) ? h[k] : [];
    out[k] = arr
      .filter((p) => p && Number.isFinite(Number(p.v)))
      .map((p) => ({ t: Number(p.t) || 0, v: Number(p.v) }))
      .slice(-1200);
  }
  return out;
}
function normalizeSecrets(s) {
  const out = { ...DEFAULT_SECRETS };
  if (s && typeof s === 'object') {
    for (const k of Object.keys(out)) {
      if (k === 'error') out[k] = typeof s[k] === 'string' ? s[k] : '';
      else if (k === 'readable') out[k] = s[k] !== false;
      else out[k] = !!s[k];
    }
  }
  return out;
}

function widgetById(id) {
  return state.widgets.find((w) => w.id === id) || null;
}
function selectedWidget() {
  return (state.selectedId && widgetById(state.selectedId)) || state.widgets[0] || null;
}
function persistSelected() {
  try { if (state.selectedId) localStorage.setItem('hwwidget.hub.selected', state.selectedId); } catch { /* */ }
}
function restoreSelected() {
  let saved = null;
  try { saved = localStorage.getItem('hwwidget.hub.selected'); } catch { /* */ }
  if (saved && widgetById(saved)) { state.selectedId = saved; return; }
  const open = state.widgets.find((w) => !w.closed);
  state.selectedId = (open || state.widgets[0] || {}).id || null;
}
function pickSelected(id) {
  const w = widgetById(id);
  if (!w) return;
  state.selectedId = w.id;
  persistSelected();
  updateRailTargets();
}

function isPanelLayout(layout) { return layout === 'panel' || layout === 'panelgraph'; }
function elementVisible(cfg, key) {
  switch (key) {
    case 'net': return !!cfg.showNetwork;
    case 'cpu': return !!cfg.showCpu;
    case 'gpu': return !!cfg.showGpu;
    case 'ram': return !!cfg.showRam;
    case 'disk': return !!cfg.showDisk;
    case 'ai': return !!cfg.showAi;
    case 'ds': return !!cfg.showDeepSeek;
    default: return false;
  }
}
function setElementVisible(cfg, key, on) {
  switch (key) {
    case 'net': cfg.showNetwork = on; break;
    case 'cpu': cfg.showCpu = on; break;
    case 'gpu': cfg.showGpu = on; break;
    case 'ram': cfg.showRam = on; break;
    case 'disk': cfg.showDisk = on; break;
    case 'ai': cfg.showAi = on; break;
    case 'ds': cfg.showDeepSeek = on; break;
    default: break;
  }
}
/** Ordine completo e coerente (tutte le 7 chiavi) per l'editor. */
function fullOrder(cfg) {
  const base = (Array.isArray(cfg.order) && cfg.order.length ? cfg.order : (isPanelLayout(cfg.layout) ? DEFAULT_PANEL_ORDER : DEFAULT_ROW_ORDER))
    .filter((k) => ELEMENT_KEYS.includes(k));
  const seen = new Set();
  const out = [];
  for (const k of [...base, ...ELEMENT_KEYS]) { if (!seen.has(k)) { seen.add(k); out.push(k); } }
  return out;
}
/** Elementi visibili nell'ordine effettivo (stessa logica del backend). */
function elementsOf(cfg) {
  const visible = ELEMENT_KEYS.filter((k) => elementVisible(cfg, k));
  const basis = (Array.isArray(cfg.order) && cfg.order.length) ? cfg.order : (isPanelLayout(cfg.layout) ? DEFAULT_PANEL_ORDER : DEFAULT_ROW_ORDER);
  const ordered = [];
  for (const k of basis) { if (visible.includes(k) && !ordered.includes(k)) ordered.push(k); }
  for (const k of visible) { if (!ordered.includes(k)) ordered.push(k); }
  return ordered;
}
function primaryElement(cfg) {
  return elementsOf(cfg)[0] || null;
}

function configForPreset(preset, prefs = state.prefs) {
  return {
    schema: 2, id: 'preview-' + preset.key, name: preset.label,
    hasPosition: false, monitor: null, offsetX: 0, offsetY: 0,
    width: preset.width, height: preset.height,
    showNetwork: preset.elements.includes('net'), showCpu: preset.elements.includes('cpu'),
    showGpu: preset.elements.includes('gpu'), showRam: preset.elements.includes('ram'),
    showDisk: preset.elements.includes('disk'), showAi: preset.elements.includes('ai'),
    showDeepSeek: preset.elements.includes('ds'), showSecondary: true, showTitle: false,
    aiProviders: ['deepseek', 'openai', 'anthropic'], aiBudgets: {},
    order: isPanelLayout(preset.layout) ? [...DEFAULT_PANEL_ORDER] : [...DEFAULT_ROW_ORDER],
    layout: preset.layout, graphStyle: 'area', theme: 'system',
    backdrop: prefs?.defaultBackdrop || 'blur',
    panelOpacity: typeof prefs?.defaultPanelOpacity === 'number' ? prefs.defaultPanelOpacity : 0.45,
    textScale: 1, rowScale: 1, uiScale: 1, colors: {},
    graphWidthScale: 1, graphHeightScale: 1, graphSeconds: 60, intervalSeconds: 1,
    topmost: true, keepOnDesktop: false, locked: false, clickThrough: false, closed: false, softwareRender: true,
  };
}

function previewData() {
  return {
    snapshot: state.snapshot || {},
    history: state.history,
    ai: state.ai || {},
    language: state.prefs.language === 'en' ? 'en' : 'it',
  };
}

/* Provider AI: stato sintetico per righe e strip. */
function providerConfigured(key) {
  const s = state.secrets || {};
  if (key === 'deepseek') return !!(s.deepseekApiKey || s.deepseekUsageToken);
  if (key === 'openai') return !!s.openaiAdminKey;
  return !!s.anthropicAdminKey;
}
function classifyAiMessage(msg) {
  const text = String(msg || '').trim();
  if (!text) return 'none';
  if (/serve (la|il) |token di utilizzo mancante|troppo corto/i.test(text)) return 'warn';
  if (/errore|non valido|non valida|scadut|scaduta|negat|rifiut|401|403|429|limite|fallit|impossibile|non disponibile|mancante|non riuscit|coincide|timeout|troppe richieste|HTTP \d{3}/i.test(text)) return 'danger';
  return 'ok';
}
function aiMessagesFor(key) {
  const ai = state.ai || {};
  const label = key === 'deepseek' ? 'DeepSeek' : key === 'openai' ? 'OpenAI' : 'Anthropic';
  const parts = String(ai.status || '').split(' · ').map((s) => s.trim()).filter(Boolean);
  const out = [];
  if (key === 'deepseek' && ai.deep && ai.deep.status) out.push(String(ai.deep.status));
  for (const p of parts) {
    if (new RegExp('^' + label + '\\b', 'i').test(p)) out.push(p);
  }
  return [...new Set(out)];
}
function providerState(key) {
  const configured = providerConfigured(key);
  if (!configured) return { configured: false, level: 'neutral', short: t('ai.stateNotConfigured'), detail: '', color: 'var(--text-dis)' };
  if (state.aiRefreshing) return { configured: true, level: 'warn', short: L('Aggiornamento…', 'Refreshing…'), detail: '', color: 'var(--warn)' };
  const ai = state.ai || {};
  const msgs = aiMessagesFor(key);
  const msg = msgs.join(' · ');
  // DeepSeek: l'uso mostrato è dell'ultima lettura riuscita (l'ultimo tentativo è
  // fallito, es. timeout): stato "dati non aggiornati" con il motivo e l'ora dell'ultimo dato.
  const stale = key === 'deepseek' && !!(ai.deep && ai.deep.usageStale);
  if (stale) {
    return {
      configured: true,
      level: 'warn',
      short: t('ai.stateStale', { time: fmtClockIso(ai.deep.usageFetchedUtc) || '—' }),
      detail: msg || String(ai.status || ''),
      color: 'var(--warn)',
    };
  }
  if (msg) {
    const kind = classifyAiMessage(msg);
    if (kind === 'warn') return { configured: true, level: 'warn', short: t('ai.statePartial'), detail: msg, color: 'var(--warn)' };
    if (kind === 'danger') {
      // DeepSeek: token valido (uso letto) ma saldo non letto (es. chiave API errata).
      const onlyBalance = key === 'deepseek' && ai.deep && ai.deep.usageOk
        && msgs.length > 0 && msgs.every((m) => /^DeepSeek saldo/i.test(m));
      if (onlyBalance) return { configured: true, level: 'warn', short: t('ai.stateBalanceError'), detail: msg, color: 'var(--warn)' };
      const tokenIssue = /token/i.test(msg) && /non valido|non valida|scadut|coincide|mancante/i.test(msg);
      return { configured: true, level: 'danger', short: tokenIssue ? t('ai.stateTokenInvalid') : t('ai.stateError'), detail: msg, color: 'var(--danger)' };
    }
  }
  const fetched = key === 'deepseek' ? (ai.deep?.fetchedUtc || ai.fetchedUtc) : ai.fetchedUtc;
  if (fetched) return { configured: true, level: 'ok', short: t('ai.stateActiveAt', { time: fmtClockIso(fetched) || '—' }), detail: msg, color: 'var(--ok)' };
  return { configured: true, level: 'warn', short: t('ai.stateWaiting'), detail: msg, color: 'var(--warn)' };
}
function lastReadIso() {
  const ai = state.ai || {};
  return ai.fetchedUtc || ai.deep?.fetchedUtc || '';
}
function nextRefreshMs() {
  const last = parseUtcMs(lastReadIso());
  if (!last) return 0;
  return last + (Number(state.prefs.aiRefreshMinutes) || 15) * 60000;
}

/* ----------------------------------------------------------------------------
 * 8. Toast
 * -------------------------------------------------------------------------- */
function showToast(message, opts = {}) {
  const kind = ['ok', 'warn', 'error', 'info'].includes(opts.kind) ? opts.kind : 'info';
  const root = $('#toastRoot');
  if (!root) return null;
  while (root.children.length >= 3) root.firstElementChild.remove();
  const el = document.createElement('div');
  el.className = 'toast toast-' + kind;
  el.setAttribute('role', kind === 'error' ? 'alert' : 'status');
  const iconName = kind === 'ok' ? 'ok' : kind === 'warn' ? 'warn' : kind === 'error' ? 'error' : 'info';
  el.innerHTML = `<span class="ic" aria-hidden="true">${ICONS[iconName]}</span><span class="toast-msg"></span><span class="toast-actions"></span>`;
  el.querySelector('.toast-msg').textContent = String(message ?? '');
  const actions = el.querySelector('.toast-actions');
  let timer = null;
  const dismiss = () => {
    if (!el.isConnected || el.dataset.leaving) return;
    el.dataset.leaving = '1';
    clearTimeout(timer);
    el.classList.add('is-leaving');
    setTimeout(() => el.remove(), 170);
  };
  if (opts.action && opts.action.label) {
    const b = document.createElement('button');
    b.type = 'button';
    b.className = 'toast-action';
    b.textContent = opts.action.label;
    b.addEventListener('click', () => {
      dismiss();
      try { opts.action.onClick?.(); } catch (err) { console.warn(err); }
    });
    actions.append(b);
  }
  const closeBtn = document.createElement('button');
  closeBtn.type = 'button';
  closeBtn.className = 'icon-btn toast-close';
  closeBtn.setAttribute('aria-label', t('common.close'));
  closeBtn.innerHTML = `<span class="ic" aria-hidden="true">${ICONS.close}</span>`;
  closeBtn.addEventListener('click', dismiss);
  actions.append(closeBtn);
  root.append(el);
  const ms = opts.duration ?? (kind === 'error' ? 6000 : 4000);
  const arm = () => { clearTimeout(timer); timer = setTimeout(dismiss, ms); };
  arm();
  el.addEventListener('mouseenter', () => clearTimeout(timer));
  el.addEventListener('mouseleave', arm);
  el.addEventListener('focusin', () => clearTimeout(timer));
  el.addEventListener('focusout', (e) => { if (!el.contains(e.relatedTarget)) arm(); });
  return el;
}

/* ----------------------------------------------------------------------------
 * 9. Modali (focus trap, Esc, ripristino focus)
 * -------------------------------------------------------------------------- */
function isModalOpen() {
  const root = $('#modalRoot');
  return !!(root && root.querySelector('.modal-scrim:not(.is-leaving)'));
}

function openDialog({ title, bodyHtml = '', actions = [], iconName = null, iconClass = '', wide = false, onMount = null }) {
  return new Promise((resolve) => {
    const root = $('#modalRoot');
    if (!root) { resolve(null); return; }
    const prevFocus = document.activeElement;
    const scrim = document.createElement('div');
    scrim.className = 'modal-scrim';
    const modal = document.createElement('div');
    modal.className = 'modal' + (wide ? ' modal-wide' : '');
    modal.setAttribute('role', 'dialog');
    modal.setAttribute('aria-modal', 'true');
    modal.tabIndex = -1;
    const titleId = 'dlg-' + Math.random().toString(36).slice(2, 9);
    modal.setAttribute('aria-labelledby', titleId);
    scrim.append(modal);
    root.append(scrim);
    modal.innerHTML = `
      <div class="modal-head">
        ${iconName ? `<span class="ic modal-ico ${iconClass}" aria-hidden="true">${ICONS[iconName] || ''}</span>` : ''}
        <h2 class="modal-title" id="${titleId}"></h2>
      </div>
      <div class="modal-body"></div>
      <div class="modal-actions"></div>`;
    modal.querySelector('.modal-title').textContent = title;
    modal.querySelector('.modal-body').innerHTML = bodyHtml;
    const actionsEl = modal.querySelector('.modal-actions');
    let done = false;
    let initialEl = null;
    const close = (value) => {
      if (done) return;
      done = true;
      document.removeEventListener('keydown', onKey, true);
      scrim.classList.add('is-leaving');
      setTimeout(() => scrim.remove(), 140);
      if (prevFocus && prevFocus.isConnected && typeof prevFocus.focus === 'function') {
        try { prevFocus.focus({ preventScroll: true }); } catch { /* */ }
      }
      resolve(value);
    };
    function onKey(e) {
      if (e.key === 'Escape') { e.preventDefault(); e.stopPropagation(); close(null); return; }
      if (e.key === 'Tab') {
        const focusables = $$('button:not(:disabled), [href], input:not(:disabled), select:not(:disabled), textarea:not(:disabled), [tabindex]:not([tabindex="-1"])', modal)
          .filter((el) => el.offsetParent !== null || el === document.activeElement);
        if (!focusables.length) { e.preventDefault(); modal.focus(); return; }
        const first = focusables[0];
        const last = focusables[focusables.length - 1];
        if (e.shiftKey) {
          if (document.activeElement === first || !modal.contains(document.activeElement)) { e.preventDefault(); last.focus(); }
        } else if (document.activeElement === last || !modal.contains(document.activeElement)) {
          e.preventDefault(); first.focus();
        }
      }
    }
    for (const action of actions) {
      const b = document.createElement('button');
      b.type = 'button';
      const kind = action.kind || 'secondary';
      b.className = 'btn btn-' + kind;
      b.textContent = action.label;
      b.addEventListener('click', () => close(action.value === undefined ? null : action.value));
      actionsEl.append(b);
      if (action.initial) initialEl = b;
    }
    if (typeof onMount === 'function') onMount(modal, close);
    scrim.addEventListener('pointerdown', (e) => { if (e.target === scrim) close(null); });
    document.addEventListener('keydown', onKey, true);
    requestAnimationFrame(() => {
      const target = initialEl || modal.querySelector('.modal-actions .btn:last-child') || modal.querySelector('button, input, [href]') || modal;
      try { target.focus({ preventScroll: true }); } catch { /* */ }
    });
  });
}

async function confirmAction({ title, messageHtml, confirmLabel, cancelLabel, danger = false, iconName = null }) {
  const res = await openDialog({
    title,
    bodyHtml: `<p class="modal-text">${messageHtml}</p>`,
    iconName: iconName || (danger ? 'warn' : 'info'),
    iconClass: danger ? 'is-danger' : '',
    actions: [
      { label: cancelLabel || t('common.cancel'), value: null, kind: 'secondary', initial: true },
      { label: confirmLabel, value: 'ok', kind: danger ? 'danger' : 'primary' },
    ],
  });
  return res === 'ok';
}

/* ----------------------------------------------------------------------------
 * 10. Tooltip (delay 500 ms, aria-describedby, posizione fissa)
 * -------------------------------------------------------------------------- */
function hideTip() {
  clearTimeout(tipState.timer);
  tipState.timer = null;
  tipState.visible = false;
  const tip = $('#tooltip');
  if (tip) { tip.classList.remove('is-visible'); tip.setAttribute('aria-hidden', 'true'); }
  if (tipState.target) {
    try { tipState.target.removeAttribute('aria-describedby'); } catch { /* */ }
  }
  tipState.target = null;
}
function scheduleTip(el, delay = 500) {
  if (!el || !el.dataset || !el.dataset.tip) return;
  if (tipState.target === el && (tipState.visible || tipState.timer)) return;
  clearTimeout(tipState.timer);
  tipState.target = el;
  tipState.timer = setTimeout(() => showTip(el), delay);
}
function showTip(el) {
  const tip = $('#tooltip');
  if (!tip || !el || !el.isConnected || !el.dataset.tip) return;
  tip.textContent = el.dataset.tip;
  tip.setAttribute('aria-hidden', 'false');
  tip.classList.add('is-visible');
  el.setAttribute('aria-describedby', 'tooltip');
  const r = el.getBoundingClientRect();
  const tw = tip.offsetWidth;
  const th = tip.offsetHeight;
  let left = r.left + r.width / 2 - tw / 2;
  left = clamp(left, 8, Math.max(8, window.innerWidth - tw - 8));
  let top = r.top - th - 8;
  if (top < 6) top = r.bottom + 8;
  if (top + th > window.innerHeight - 6) top = Math.max(6, r.top - th - 8);
  tip.style.left = Math.round(left) + 'px';
  tip.style.top = Math.round(top) + 'px';
  tipState.visible = true;
}
function initTooltipLayer() {
  const tip = $('#tooltip');
  if (!tip) return;
  document.addEventListener('pointerover', (e) => {
    const el = e.target.closest ? e.target.closest('[data-tip]') : null;
    if (!el) return;
    if (e.pointerType === 'touch') return;
    scheduleTip(el, 500);
  });
  document.addEventListener('pointerout', (e) => {
    const el = e.target.closest ? e.target.closest('[data-tip]') : null;
    if (!el) return;
    const to = e.relatedTarget;
    if (to && el.contains(to)) return;
    if (tipState.target === el) hideTip();
  });
  document.addEventListener('focusin', (e) => {
    const el = e.target.closest ? e.target.closest('[data-tip]') : null;
    if (el) scheduleTip(el, 450);
  });
  document.addEventListener('focusout', (e) => {
    const el = e.target.closest ? e.target.closest('[data-tip]') : null;
    if (el && tipState.target === el) hideTip();
  });
  window.addEventListener('scroll', () => { if (tipState.visible || tipState.target) hideTip(); }, true);
  window.addEventListener('resize', () => { if (tipState.visible || tipState.target) hideTip(); });
}

/* ----------------------------------------------------------------------------
 * 11. Segmented (role=radiogroup, thumb, frecce)
 * -------------------------------------------------------------------------- */
function segHtml({ name, label, options, value, cls = '', block = false, compact = false }) {
  const cur = String(value);
  const opts = options.map((o) => {
    const v = String(o.value);
    const checked = v === cur;
    return `<button type="button" class="seg-opt" role="radio" aria-checked="${checked}" tabindex="${checked ? '0' : '-1'}" data-value="${esc(v)}"${o.disabled ? ' disabled' : ''}>${o.icon ? icon(o.icon) : ''}${esc(o.label)}</button>`;
  }).join('');
  return `<div class="seg${block ? ' seg-block' : ''}${compact ? ' seg-compact' : ''}${cls ? ' ' + cls : ''}" role="radiogroup" aria-label="${esc(label)}" data-seg="${esc(name)}"><span class="seg-thumb" aria-hidden="true"></span>${opts}</div>`;
}
function updateSegThumb(seg) {
  if (!seg) return;
  const checked = seg.querySelector('.seg-opt[aria-checked="true"]');
  const thumb = seg.querySelector('.seg-thumb');
  if (!checked || !thumb) return;
  const w = checked.offsetWidth;
  if (!w) return;
  seg.style.setProperty('--thumb-x', checked.offsetLeft + 'px');
  seg.style.setProperty('--thumb-w', w + 'px');
}
function updateAllSegThumbs(root = document) {
  $$('.seg', root).forEach(updateSegThumb);
}
function syncSeg(seg, value) {
  if (!seg) return;
  const cur = String(value);
  $$('.seg-opt', seg).forEach((o) => {
    const on = o.dataset.value === cur;
    o.setAttribute('aria-checked', String(on));
    o.tabIndex = on ? 0 : -1;
  });
  updateSegThumb(seg);
}
function bindSeg(name, fn) { segActions.set(name, fn); }
function handleSegSelection(seg, opt) {
  const fn = segActions.get(seg.dataset.seg);
  if (!fn) return;
  fn(opt.dataset.value, seg, opt);
}
function initSegThumbs(root = document) {
  requestAnimationFrame(() => {
    updateAllSegThumbs(root);
    requestAnimationFrame(() => updateAllSegThumbs(root));
  });
}

/* ----------------------------------------------------------------------------
 * 12. Popover palette colori
 * -------------------------------------------------------------------------- */
function closePopover(restoreFocus = false) {
  if (!popoverState) return;
  const { el, anchor, cleanup } = popoverState;
  popoverState = null;
  try { cleanup?.(); } catch { /* */ }
  if (el && el.parentNode) {
    el.classList.add('is-leaving');
    setTimeout(() => el.remove(), 120);
  }
  if (restoreFocus && anchor && anchor.isConnected) {
    try { anchor.focus({ preventScroll: true }); } catch { /* */ }
  }
}

function openColorPopover(anchor, elKey) {
  const w = currentEditorWidget();
  if (!w || !anchor) return;
  closePopover(false);
  const root = $('#popoverRoot');
  const raw = w.colors && w.colors[elKey] ? String(w.colors[elKey]) : 'auto';
  const isAuto = !raw || raw === 'auto';
  const elName = (ELEMENT_META[elKey]?.name || [elKey, elKey])[langIndex()];
  const pop = document.createElement('div');
  pop.className = 'popover';
  pop.setAttribute('role', 'dialog');
  pop.setAttribute('aria-label', t('editor.colorPopTitle', { name: elName }));
  const swatchButtons = SWATCHES.map((s) => {
    const selected = !isAuto && raw.toUpperCase() === s.hex;
    const nm = langIndex() === 1 ? s.en : s.it;
    return `<button type="button" class="swatch" data-swatch="${s.hex}" style="--sw:${s.hex}" aria-label="${esc(nm)} ${s.hex}" aria-pressed="${selected}" title="${esc(nm)} ${s.hex}">${selected ? icon('check') : ''}</button>`;
  }).join('');
  const customHex = !isAuto && !SWATCHES.some((s) => s.hex === raw.toUpperCase()) ? raw.toUpperCase() : '';
  pop.innerHTML = `
    <div class="pop-title">${esc(t('editor.colorPopTitle', { name: elName }))} <span>${isAuto ? esc(t('editor.colorAuto')) : esc(raw.toUpperCase())}</span></div>
    <div class="swatch-grid">${swatchButtons}</div>
    <button type="button" class="pop-auto" data-swatch="auto" aria-pressed="${isAuto}"><span class="auto-dot" aria-hidden="true"></span><span class="auto-label">${esc(t('editor.colorAuto'))}</span>${isAuto ? icon('check') : ''}</button>
    <div class="pop-hex">
      <input class="input mono" id="popHex" type="text" maxlength="7" placeholder="#RRGGBB" spellcheck="false" autocomplete="off" aria-label="${esc(t('editor.colorCustomLabel'))}" value="${esc(customHex)}">
      <button type="button" class="btn btn-secondary" id="popHexApply">${esc(t('common.apply'))}</button>
    </div>
    <div class="field-error pop-err" id="popHexErr" hidden>${icon('warn')}<span></span></div>
    <p class="pop-note">${esc(elKey === 'net' || elKey === 'ds' ? t('editor.colorNoteDefault') : t('editor.colorNoteAuto'))}</p>`;
  root.append(pop);
  const rect = anchor.getBoundingClientRect();
  const pw = pop.offsetWidth;
  const ph = pop.offsetHeight;
  let left = rect.right - pw;
  left = clamp(left, 8, Math.max(8, window.innerWidth - pw - 8));
  let top = rect.bottom + 6;
  if (top + ph > window.innerHeight - 8) top = Math.max(8, rect.top - ph - 6);
  pop.style.left = Math.round(left) + 'px';
  pop.style.top = Math.round(top) + 'px';

  const hexInput = $('#popHex', pop);
  const hexErr = $('#popHexErr', pop);
  const showHexError = (msg) => {
    if (!msg) { hexErr.hidden = true; hexInput.classList.remove('is-invalid'); hexInput.removeAttribute('aria-invalid'); return; }
    hexErr.hidden = false;
    hexErr.querySelector('span').textContent = msg;
    hexInput.classList.add('is-invalid');
    hexInput.setAttribute('aria-invalid', 'true');
  };
  const applyColor = (value) => {
    const inner = currentEditorWidget();
    if (!inner) return;
    if (!inner.colors || typeof inner.colors !== 'object') inner.colors = {};
    inner.colors[elKey] = value === 'auto' ? 'auto' : value.toUpperCase();
    queueWidgetSave(inner.id);
    onEditorConfigChanged({ preview: true });
    updateColorRow(elKey);
    closePopover(true);
  };
  pop.addEventListener('click', (e) => {
    const sw = e.target.closest('[data-swatch]');
    if (sw) applyColor(sw.dataset.swatch);
  });
  const tryApplyHex = () => {
    let v = String(hexInput.value || '').trim();
    if (v && !v.startsWith('#')) v = '#' + v;
    if (!/^#[0-9a-fA-F]{6}$/.test(v)) {
      showHexError(t('editor.colorInvalid'));
      hexInput.focus();
      return;
    }
    applyColor(v.toUpperCase());
  };
  $('#popHexApply', pop).addEventListener('click', tryApplyHex);
  hexInput.addEventListener('keydown', (e) => {
    if (e.key === 'Enter') { e.preventDefault(); tryApplyHex(); }
  });
  hexInput.addEventListener('input', () => showHexError(null));
  const onDocPointer = (e) => { if (!pop.contains(e.target) && e.target !== anchor && !anchor.contains(e.target)) closePopover(true); };
  const onScroll = () => closePopover(false);
  const onResize = () => closePopover(false);
  document.addEventListener('pointerdown', onDocPointer, true);
  window.addEventListener('scroll', onScroll, true);
  window.addEventListener('resize', onResize);
  popoverState = {
    el: pop,
    anchor,
    cleanup: () => {
      document.removeEventListener('pointerdown', onDocPointer, true);
      window.removeEventListener('scroll', onScroll, true);
      window.removeEventListener('resize', onResize);
    },
  };
  requestAnimationFrame(() => {
    const target = pop.querySelector('.swatch[aria-pressed="true"]') || pop.querySelector('.pop-auto') || hexInput;
    try { target.focus({ preventScroll: true }); } catch { /* */ }
  });
}

/* ----------------------------------------------------------------------------
 * 13. Editor widget: salvataggio con debounce (120 ms)
 * -------------------------------------------------------------------------- */
function currentEditorWidget() {
  if (state.route.name !== 'widget' || state.route.missing) return null;
  return widgetById(state.route.id);
}
function queueWidgetSave(id, { immediate = false } = {}) {
  const entry = dirty.get(id) || { timer: null, seq: 0, saving: false };
  dirty.set(id, entry);
  entry.seq += 1;
  clearTimeout(entry.timer);
  entry.timer = null;
  setWidgetSaveState(id, 'saving');
  const run = () => {
    entry.timer = null;
    const w = widgetById(id);
    if (!w) return;
    const seq = entry.seq;
    const payload = clone(w);
    entry.saving = true;
    invoke('update_widget', { config: payload }).then((saved) => {
      entry.saving = false;
      if (!saved || typeof saved !== 'object') return;
      if (seq === entry.seq) {
        applySavedWidget(id, saved);
        if (currentEditorWidget()?.id === id) updateWidgetSaveIndicators();
        setWidgetSaveState(id, 'saved');
        if (state.route.name === 'ai') updateAiBudgetUI();
      }
    }).catch((err) => {
      entry.saving = false;
      if (seq === entry.seq) {
        setWidgetSaveState(id, 'error');
        showToast(t('toast.widgetSaveError', { msg: errText(err) }), { kind: 'error' });
      }
    });
  };
  if (immediate) run();
  else entry.timer = setTimeout(run, 120);
}
function applySavedWidget(id, saved) {
  const idx = state.widgets.findIndex((w) => w.id === id);
  if (idx >= 0) state.widgets[idx] = saved;
}
function updateWidgetLocal(id, mutate, { immediate = false, preview = true } = {}) {
  const w = widgetById(id);
  if (!w) return null;
  mutate(w);
  queueWidgetSave(id, { immediate });
  if (preview && currentEditorWidget()?.id === id) onEditorConfigChanged({ preview: true });
  return w;
}
/** Aggiorna la UI dell'editor dopo una modifica locale alla config. */
function onEditorConfigChanged({ preview = true, crossfade = false, layoutChanged = false } = {}) {
  const w = currentEditorWidget();
  if (!w) return;
  updateEditorChrome(w, { layoutChanged });
  if (preview) applyEditorPreviewConfig(w, { crossfade, layoutChanged });
  updateStageSummary();
}

/* ----------------------------------------------------------------------------
 * 14. Routing e shell
 * -------------------------------------------------------------------------- */
function parseHash() {
  const raw = String(location.hash || '').replace(/^#\/?/, '');
  const parts = raw.split('/').filter(Boolean).map((s) => { try { return decodeURIComponent(s); } catch { return s; } });
  if (!parts.length) return { name: 'plancia' };
  switch (parts[0]) {
    case 'plancia': return { name: 'plancia' };
    case 'widget': return { name: 'widget', id: parts[1] || null };
    case 'aggiungi': return { name: 'aggiungi' };
    case 'aspetto': return { name: 'aspetto' };
    case 'ai': return { name: 'ai', provider: AI_PROVIDERS.includes(parts[1]) ? parts[1] : 'deepseek' };
    case 'impostazioni': return { name: 'impostazioni' };
    default: return { name: 'plancia' };
  }
}
function navigate(hash) {
  if (!hash) return;
  if (location.hash === hash) { onRoute(); return; }
  location.hash = hash;
}
function railTarget(num) {
  switch (num) {
    case 1: return '#/plancia';
    case 2: { const w = selectedWidget(); return w ? `#/widget/${encodeURIComponent(w.id)}` : '#/aggiungi'; }
    case 3: return '#/aggiungi';
    case 4: return '#/aspetto';
    case 5: return `#/ai/${state.lastProvider || 'deepseek'}`;
    case 6: return '#/impostazioni';
    default: return '#/plancia';
  }
}
function openWidget(id) {
  const w = widgetById(id);
  if (!w) { showToast(t('boot.notFoundBody'), { kind: 'warn' }); return; }
  pickSelected(id);
  navigate(`#/widget/${encodeURIComponent(id)}`);
}

function onRoute() {
  if (!state.ready) return;
  const rawHash = location.hash || '';
  let route = parseHash();
  if (route.name === 'widget') {
    let id = route.id;
    if (!id) {
      const w = selectedWidget();
      if (w) id = w.id;
    }
    if (!id) {
      history.replaceState(null, '', '#/aggiungi');
      route = { name: 'aggiungi' };
    } else {
      const w = widgetById(id);
      if (!w) {
        const want = `#/widget/${encodeURIComponent(id)}`;
        if (rawHash !== want) history.replaceState(null, '', want);
        state.route = { name: 'widget', id, missing: true };
        renderPage({ animate: true });
        return;
      }
      state.selectedId = w.id;
      persistSelected();
      route = { name: 'widget', id: w.id };
      const want = `#/widget/${encodeURIComponent(w.id)}`;
      if (rawHash !== want) history.replaceState(null, '', want);
    }
  } else if (route.name === 'ai') {
    state.lastProvider = route.provider;
    const want = `#/ai/${route.provider}`;
    if (rawHash !== want) history.replaceState(null, '', want);
  } else {
    const want = `#/${route.name}`;
    if (rawHash !== want) history.replaceState(null, '', want);
  }
  state.route = route;
  closePopover();
  hideTip();
  renderPage({ animate: true });
}

function topPageLabel(route) {
  switch (route.name) {
    case 'widget': return route.missing ? t('nav.widget') : (displayName(widgetById(route.id)) || t('nav.widget'));
    case 'aggiungi': return t('nav.add');
    case 'aspetto': return t('nav.aspect');
    case 'ai': return t('nav.ai');
    case 'impostazioni': return t('nav.settings');
    default: return t('nav.plancia');
  }
}
function updateShell(route) {
  const activeNav = route.name === 'widget' ? 'widget' : route.name;
  $$('.rail-item').forEach((a) => {
    const on = a.dataset.nav === activeNav;
    a.classList.toggle('is-active', on);
    if (on) a.setAttribute('aria-current', 'page'); else a.removeAttribute('aria-current');
  });
  updateRailTargets();
  const label = topPageLabel(route);
  setText($('#topPage'), label);
  document.title = `${label} · ${APP_TITLE}`;
}

function addCleanup(fn) { if (typeof fn === 'function') pageCleanups.push(fn); }
function cleanupPage() {
  for (const fn of pageCleanups.splice(0)) {
    try { fn(); } catch (err) { console.warn('cleanup', err); }
  }
}

function renderPage({ animate = true, keepScroll = false } = {}) {
  const main = $('#main');
  const prevScroll = main ? main.scrollTop : 0;
  cleanupPage();
  closePopover();
  hideTip();
  segActions.clear();
  const route = state.route;
  updateShell(route);
  let html = '';
  let init = null;
  switch (route.name) {
    case 'plancia': html = renderPlancia(); init = initPlancia; break;
    case 'widget':
      if (route.missing) { html = renderWidgetMissing(route.id); init = null; }
      else { html = renderEditor(route.id); init = initEditor; }
      break;
    case 'aggiungi': html = renderAggiungi(); init = initAggiungi; break;
    case 'aspetto': html = renderAspetto(); init = initAspetto; break;
    case 'ai': html = renderAiPage(route.provider || 'deepseek'); init = initAiPage; break;
    case 'impostazioni': html = renderImpostazioni(); init = initImpostazioni; break;
    default: html = renderPlancia(); init = initPlancia; break;
  }
  const view = $('#view');
  if (!view) return;
  view.innerHTML = html;
  const page = view.querySelector('.page');
  if (page && !animate) page.classList.add('no-enter');
  if (main) main.scrollTop = keepScroll ? prevScroll : 0;
  hydrateSaveStates(view);
  if (typeof init === 'function') init();
  updateLiveStatus();
  syncPauseUI();
}

function showLoading() {
  const view = $('#view');
  if (view) view.innerHTML = `<div class="page no-enter"><div class="skeleton">${esc(t('boot.loading'))}</div></div>`;
}
function renderFatal(title, body, { retry = false } = {}) {
  cleanupPage();
  const view = $('#view');
  if (!view) return;
  view.innerHTML = `<div class="page no-enter"><div class="fatal"><div class="fatal-inner">
    <span class="ic" aria-hidden="true">${ICONS.warn}</span>
    <div class="fatal-title"></div>
    <div class="fatal-body"></div>
    <div class="fatal-actions">${retry ? `<button type="button" class="btn btn-primary" data-action="retry-boot">${icon('refresh')}${esc(t('boot.retry'))}</button>` : ''}</div>
  </div></div></div>`;
  view.querySelector('.fatal-title').textContent = title;
  view.querySelector('.fatal-body').textContent = body;
  setText($('#topPage'), APP_TITLE);
}
function renderWidgetMissing(id) {
  return `<div class="page no-enter"><div class="fatal"><div class="fatal-inner">
    <span class="ic" aria-hidden="true">${ICONS.warn}</span>
    <div class="fatal-title">${esc(t('boot.notFoundTitle'))}</div>
    <div class="fatal-body">${esc(t('boot.notFoundBody'))}</div>
    <div class="fatal-actions"><a class="btn btn-primary" href="#/plancia">${esc(t('boot.notFoundAction'))}</a></div>
  </div></div></div>`;
}

/* ----------------------------------------------------------------------------
 * 15. Stato live: metriche, pausa, stale, watchdog
 * -------------------------------------------------------------------------- */
function seriesForElement(key) {
  switch (key) {
    case 'cpu': return state.history.cpu;
    case 'gpu': return state.history.gpuUsage;
    case 'ram': return state.history.ram;
    case 'net': return state.history.netDown;
    case 'disk': return state.history.diskRead;
    default: return null;
  }
}
function appendHistory(snapshot) {
  if (!snapshot || typeof snapshot !== 'object') return;
  const tMs = parseUtcMs(snapshot.capturedUtc) || Date.now();
  const map = {
    cpu: snapshot.cpu?.usagePercent,
    gpuUsage: snapshot.gpu?.usagePercent,
    gpuTemp: snapshot.gpu?.temperatureC,
    gpuVram: snapshot.gpu?.vramUsedGb,
    gpuPower: snapshot.gpu?.powerW,
    ram: snapshot.ram?.usagePercent,
    diskRead: snapshot.disk?.readBytesPerSecond,
    diskWrite: snapshot.disk?.writeBytesPerSecond,
    netDown: snapshot.network?.downBytesPerSecond,
    netUp: snapshot.network?.upBytesPerSecond,
  };
  for (const [k, raw] of Object.entries(map)) {
    const arr = state.history[k] || (state.history[k] = []);
    const v = Number.isFinite(Number(raw)) ? Number(raw) : 0;
    const last = arr[arr.length - 1];
    if (!last || tMs > last.t) arr.push({ t: tMs, v });
    else if (tMs === last.t) last.v = v;
    const cutoff = tMs - HISTORY_KEEP_MS;
    while (arr.length && arr[0].t < cutoff) arr.shift();
    if (arr.length > 1200) arr.splice(0, arr.length - 1200);
  }
}

function updateTelemetry() {
  const s = state.snapshot;
  setText($('#ttCpu'), s && s.cpu ? fmtPercent(s.cpu.usagePercent) : '—');
  setText($('#ttGpu'), s && s.gpu ? (s.gpu.available ? fmtPercent(s.gpu.usagePercent) : 'n/d') : '—');
  setText($('#ttRam'), s && s.ram ? fmtPercent(s.ram.usagePercent) : '—');
  setText($('#ttNet'), s && s.network ? `↓ ${fmtRate(s.network.downBytesPerSecond)} ↑ ${fmtRate(s.network.upBytesPerSecond)}` : '—');
}

function updateLiveStatus() {
  if (!state.ready) return;
  const now = performance.now();
  let status = 'live';
  if (state.paused) status = 'paused';
  else if (!document.hidden && state.lastMetricsAt && (now - state.lastMetricsAt) > 3000) status = 'stale';
  const staleSec = Math.max(1, Math.floor((now - state.lastMetricsAt) / 1000));
  const topStatus = $('#topStatus');
  if (topStatus) topStatus.dataset.state = status;
  let label = t('status.live');
  if (status === 'paused') label = t('status.paused');
  else if (status === 'stale') label = t('status.stale', { sec: staleSec });
  setText($('#topStatusText'), label);
  const foot = $('#railFoot');
  if (foot) {
    foot.dataset.state = status;
    const ver = state.version ? state.version.replace(/^v/, '') : '—';
    const tip = status === 'paused'
      ? t('rail.engineTipPaused', { version: ver })
      : status === 'stale'
        ? t('rail.engineTipStale', { version: ver, sec: staleSec })
        : t('rail.engineTip', { version: ver, uptime: fmtUptime(Date.now() - state.bootAt) });
    foot.dataset.tip = tip;
    foot.setAttribute('aria-label', tip);
  }
}

function refreshLiveUI() {
  updateTelemetry();
  switch (state.route.name) {
    case 'plancia':
      updateReadouts();
      drawChannelSparks();
      if (state.stageView) { try { state.stageView.setSnapshot(state.snapshot || {}); } catch (err) { console.warn(err); } }
      updateStageSummary();
      break;
    case 'widget':
      if (state.editorStageView) { try { state.editorStageView.setSnapshot(state.snapshot || {}); } catch (err) { console.warn(err); } }
      updateStageSummary();
      break;
    case 'aggiungi':
      for (const p of state.addPreviews) { try { p.view.setSnapshot(state.snapshot || {}); } catch { /* */ } }
      break;
    case 'aspetto':
      if (state.sampleView) { try { state.sampleView.setSnapshot(state.snapshot || {}); } catch { /* */ } }
      break;
    default: break;
  }
}

function remountPreviewsForPage() {
  switch (state.route.name) {
    case 'plancia':
      remountStageView();
      break;
    case 'widget':
      if (state.route.missing) return;
      remountStageView();
      break;
    case 'aggiungi': remountAddPreviews(); break;
    case 'aspetto': remountSamplePreview(); break;
    default: break;
  }
}

function togglePause() {
  if (!state.ready) return;
  state.paused = !state.paused;
  syncPauseUI();
  if (!state.paused) {
    remountPreviewsForPage();
    refreshLiveUI();
    updateLiveStatus();
    showToast(t('pause.resumedToast'), { kind: 'info', duration: 2200 });
  } else {
    updateLiveStatus();
    showToast(t('pause.pausedToast'), { kind: 'info', duration: 2200 });
  }
}

function onMetricsEvent(payload) {
  if (!payload || typeof payload !== 'object') return;
  appendHistory(payload);
  state.snapshot = payload;
  state.lastMetricsAt = performance.now();
  if (state.paused) { updateLiveStatus(); return; }
  if (!state.ready) return;
  refreshLiveUI();
  updateLiveStatus();
  scheduleStageRelayout();
}

function startWatchdog() {
  if (watchdogTimer) clearInterval(watchdogTimer);
  watchdogTimer = setInterval(() => {
    if (!state.ready) return;
    updateLiveStatus();
  }, 500);
}

/* ----------------------------------------------------------------------------
 * 16. Eventi Tauri e bootstrap
 * -------------------------------------------------------------------------- */
async function registerEvents() {
  if (bridgeState.eventsBound) return;
  bridgeState.eventsBound = true;
  const subs = [
    ['metrics', (p) => onMetricsEvent(p)],
    ['ai-updated', (p) => onAiUpdated(p)],
    ['ai-refreshing', (p) => onAiRefreshing(!!p)],
    ['widgets-changed', (p) => onWidgetsChanged(p)],
    ['widget-config', (p) => onWidgetConfig(p)],
    ['preferences-changed', (p) => onPreferencesChanged(p)],
    ['corner-profile-changed', (p) => onCornerProfileChanged(p)],
    ['secrets-changed', (p) => onSecretsChanged(p)],
    ['update-status', (p) => onUpdateStatus(p)],
    ['toast', (p) => { if (p && p.message) showToast(String(p.message), { kind: p.kind || 'info' }); }],
  ];
  await Promise.all(subs.map(async ([name, fn]) => {
    try {
      await listen(name, (event) => {
        try { fn(event && typeof event === 'object' && 'payload' in event ? event.payload : event); }
        catch (err) { console.warn('evento ' + name, err); }
      });
    } catch (err) {
      console.warn('listen ' + name, err);
    }
  }));
}

function applyBootstrap(data) {
  const d = data && typeof data === 'object' ? data : {};
  state.version = String(d.version || '');
  state.paths = d.paths && typeof d.paths === 'object' ? d.paths : {};
  state.widgets = Array.isArray(d.widgets) ? d.widgets : [];
  state.prefs = normalizePrefs(d.prefs);
  state.secrets = normalizeSecrets(d.secrets);
  state.legacyKeysAvailable = !!d.legacyKeysAvailable;
  state.snapshot = d.snapshot && typeof d.snapshot === 'object' ? d.snapshot : null;
  state.history = normalizeHistory(d.history);
  state.ai = d.ai && typeof d.ai === 'object' ? d.ai : {};
  state.warnings = Array.isArray(d.warnings) ? d.warnings : [];
  state.hudActive = !!d.hudActive;
  state.autostart = !!d.autostart;
  state.updatesEnabled = d.updatesEnabled !== false;
  state.update = normalizeUpdate(d.update);
  state.cornerProfile = normalizeCornerProfile(d.cornerProfile);
  state.prefs.autostart = state.autostart;
  restoreSelected();
  setText($('#railVersion'), state.version ? `v${state.version}` : 'v—');
  applyPrefs();
  updateTelemetry();
}

async function boot() {
  if (!HAS_BRIDGE) {
    renderFatal(t('boot.noBridgeTitle'), t('boot.noBridgeBody'));
    return;
  }
  showLoading();
  if (!state.ready) state.bootAt = Date.now();
  try {
    const data = await invoke('bootstrap');
    applyBootstrap(data);
    await registerEvents();
    state.ready = true;
    state.lastMetricsAt = performance.now();
    startWatchdog();
    onRoute();
    updateLiveStatus();
    syncPauseUI();
    if (state.warnings.length) {
      showToast(t('toast.bootstrapWarn', { msg: state.warnings[0] }), { kind: 'warn', duration: 6000 });
    }
  } catch (err) {
    console.error('bootstrap', err);
    renderFatal(t('boot.errorTitle'), t('boot.errorBody', { msg: errText(err) }), { retry: true });
  }
}

/* ============================================================================
 * 17. Plancia
 * ========================================================================== */
Object.assign(STR, {
  'plancia.title': ['Plancia', 'Overview'],
  'plancia.subtitle': ['Letture di sistema e widget attivi, in tempo reale.', 'System readings and active widgets, live.'],
  'plancia.newWidget': ['Nuovo widget', 'New widget'],
  'plancia.pause': ['Pausa', 'Pause'],
  'plancia.resume': ['Riprendi', 'Resume'],
  'plancia.readouts': ['Letture di sistema', 'System readings'],
  'plancia.stage': ['Palco', 'Stage'],
  'plancia.noSelectionChip': ['Nessun widget', 'No widget'],
  'plancia.previewTag': ['Anteprima', 'Preview'],
  'plancia.fit': ['Adatta', 'Fit'],
  'plancia.fitTip': ['Scala l’anteprima per rientrare nel palco', 'Scale the preview to fit the stage'],
  'plancia.oneToOne': ['100%', '100%'],
  'plancia.openTip': ['Porta il widget in primo piano', 'Bring the widget to the front'],
  'plancia.openEdit': ['Apri e modifica', 'Open and edit'],
  'plancia.channels': ['Canali', 'Channels'],
  'plancia.channelsCount': ['{n} {w} · {v} visibili', '{n} {w} · {v} visible'],
  'plancia.manage': ['Gestisci', 'Manage'],
  'plancia.selectWidget': ['Seleziona il widget {name}', 'Select widget {name}'],
  'plancia.toggleWidget': ['Mostra o nascondi il widget {name}', 'Show or hide widget {name}'],
  'plancia.editWidget': ['Modifica il widget {name}', 'Edit widget {name}'],
  'plancia.channelsEmptyTitle': ['Nessun widget', 'No widgets'],
  'plancia.channelsEmptyBody': ['Crea un modulo dal catalogo per vederlo qui come canale.', 'Create a module from the catalog to see it here as a channel.'],
  'plancia.providers': ['Provider AI', 'AI providers'],
  'plancia.providersSub': ['Stato letture', 'Reading status'],
  'plancia.configureProviders': ['Configura provider', 'Configure providers'],
  'plancia.emptyTitle': ['Nessun widget attivo', 'No active widgets'],
  'plancia.emptyBody': ['Crea un widget dai moduli predefiniti oppure riapri quelli chiusi: il palco mostrerà l’anteprima viva.', 'Create a widget from the presets or reopen closed ones: the stage will show a live preview.'],
  'plancia.emptyCreate': ['Crea un widget', 'Create a widget'],
  'plancia.emptyReopen': ['Riapri widget chiusi', 'Reopen closed widgets'],
  'plancia.elementsLabel': ['Elementi', 'Elements'],
  'plancia.themeLabel': ['Tema', 'Theme'],
  'plancia.materialLabel': ['Materiale', 'Material'],
  'plancia.stageSummary': ['Anteprima del widget {name}: {text}', 'Preview of widget {name}: {text}'],
  'plancia.srEmpty': ['Nessun widget da mostrare.', 'No widget to show.'],
  'plancia.closedTitle': ['Widget chiusi', 'Closed widgets'],
  'plancia.closedBody': ['Scegli un widget da riaprire. Le configurazioni restano salvate.', 'Pick a widget to reopen. Configurations stay saved.'],
  'plancia.reopen': ['Riapri', 'Reopen'],
  'plancia.noClosed': ['Nessun widget chiuso.', 'No closed widgets.'],
  'toast.widgetToggleError': ['Impossibile cambiare la visibilità: {msg}', 'Could not change visibility: {msg}'],
  'toast.widgetFront': ['Widget “{name}” portato in primo piano.', 'Widget “{name}” brought to the front.'],
  'toast.frontError': ['Impossibile portare in primo piano: {msg}', 'Could not bring to front: {msg}'],
  'toast.widgetClosed': ['Widget “{name}” chiuso.', 'Widget “{name}” closed.'],
  'toast.widgetReopened': ['Widget “{name}” riaperto.', 'Widget “{name}” reopened.'],
  'toast.reopenError': ['Impossibile riaprire il widget: {msg}', 'Could not reopen widget: {msg}'],
  'preview.missingTitle': ['Anteprima non disponibile', 'Preview unavailable'],
  'preview.missingBody': ['Il renderer dei widget non è disponibile in questa build.', 'The widget renderer is not available in this build.'],
});

function layoutPictogram(layout) {
  const s = 'fill="none" stroke="currentColor" stroke-width="1.3" stroke-linecap="round" stroke-linejoin="round"';
  switch (layout) {
    case 'rows':
      return `<svg class="pict" viewBox="0 0 28 20" aria-hidden="true"><rect x="2.5" y="2.5" width="23" height="15" rx="2.2" ${s}/><path d="M6 6.6h5M14 6.6h8M6 10h5M14 10h8M6 13.4h5M14 13.4h8" ${s}/></svg>`;
    case 'cards':
      return `<svg class="pict" viewBox="0 0 28 20" aria-hidden="true"><rect x="3.5" y="2.5" width="21" height="6.6" rx="1.8" ${s}/><rect x="3.5" y="11" width="21" height="6.6" rx="1.8" ${s}/><path d="M6.5 5.8h6M18 5.8h3M6.5 14.3h8M18 14.3h3" ${s}/></svg>`;
    case 'tiles':
      return `<svg class="pict" viewBox="0 0 28 20" aria-hidden="true"><rect x="3" y="3" width="10" height="6" rx="1.5" ${s}/><rect x="15" y="3" width="10" height="6" rx="1.5" ${s}/><rect x="3" y="11" width="10" height="6" rx="1.5" ${s}/><rect x="15" y="11" width="10" height="6" rx="1.5" ${s}/></svg>`;
    case 'panel':
      return `<svg class="pict" viewBox="0 0 28 20" aria-hidden="true"><path d="M3 5h22" ${s}/><rect x="3" y="8" width="6" height="3.2" rx="1.1" ${s}/><rect x="12" y="8" width="13" height="3.2" rx="1.1" ${s}/><rect x="3" y="13.5" width="6" height="3.2" rx="1.1" ${s}/><rect x="12" y="13.5" width="13" height="3.2" rx="1.1" ${s}/></svg>`;
    case 'panelgraph':
    default:
      return `<svg class="pict" viewBox="0 0 28 20" aria-hidden="true"><path d="M3 4.5h22" ${s}/><path d="M3 8h6M12 8h13M3 11h4" ${s}/><path d="M3 17l5-2.6 5 2 5-3.6 7 1.8" ${s}/></svg>`;
  }
}
function elIconHtml(key) {
  if (key === 'disk') {
    return `<svg viewBox="0 0 16 16" aria-hidden="true"><rect x="2" y="3.5" width="12" height="9" rx="1.6"/><path d="M2 9.2h12"/><circle cx="11.4" cy="10.8" r=".75" fill="currentColor" stroke="none"/></svg>`;
  }
  const map = { net: 'network', cpu: 'cpu', gpu: 'gpu', ram: 'ram', ai: 'ai', ds: 'ds' };
  return icon(map[key] || 'monitor');
}

function themeLabel(theme) {
  if (theme === 'dark') return t('theme.dark');
  if (theme === 'light') return t('theme.light');
  return t('theme.followWindows');
}
function backdropLabel(v) {
  const found = BACKDROPS.find((b) => b.value === v) || BACKDROPS[0];
  return found.name[langIndex()];
}
function layoutLabel(v) { return LAYOUT(v).name[langIndex()]; }
function layoutMono(v) { return LAYOUT(v).mono[langIndex()]; }
function themeSegLabel(v) {
  if (v === 'system') return t('theme.followWindows');
  if (v === 'dark') return t('theme.dark');
  return t('theme.light');
}

/* ---- Letture ---- */
function readoutCellHtml(key) {
  const color = key === 'net' ? metricColor('netDown') : metricColor(key);
  const label = key === 'cpu' ? 'CPU' : key === 'gpu' ? 'GPU' : key === 'ram' ? 'RAM' : t('metrics.net');
  return `<div class="readout" data-readout="${key}">
    <div class="ro-label"><span class="ro-dot" aria-hidden="true" style="--ro-color:${color}"></span>${esc(label)}</div>
    <canvas class="ro-spark" id="ro${key[0].toUpperCase() + key.slice(1)}Spark" width="72" height="28" aria-hidden="true"></canvas>
    <div class="ro-value mono" id="ro${key[0].toUpperCase() + key.slice(1)}Val">—</div>
    <div class="ro-sub" id="ro${key[0].toUpperCase() + key.slice(1)}Sub">—</div>
  </div>`;
}
function readoutsHtml() {
  return `<div class="readouts" role="group" aria-label="${esc(t('plancia.readouts'))}">${['cpu', 'gpu', 'ram', 'net'].map(readoutCellHtml).join('')}</div>`;
}
function updateReadouts() {
  const s = state.snapshot;
  if (!s) return;
  const cpu = s.cpu || {};
  const gpu = s.gpu || {};
  const ram = s.ram || {};
  const net = s.network || {};
  setText($('#roCpuVal'), fmtPercent(cpu.usagePercent));
  const cores = Array.isArray(cpu.cores) ? cpu.cores.length : 0;
  setText($('#roCpuSub'), [fmtGigahertz(cpu.currentMhz), cores ? `${cores} ${L('core', 'cores')}` : ''].filter(Boolean).join(' · '));
  setText($('#roGpuVal'), gpu.available ? fmtPercent(gpu.usagePercent) : 'n/d');
  setText($('#roGpuSub'), gpu.available ? [fmtTemperature(gpu.temperatureC), fmtMemory(gpu.vramUsedGb, gpu.vramTotalGb)].join(' · ') : L('Scheda non rilevata', 'GPU not detected'));
  setText($('#roRamVal'), fmtPercent(ram.usagePercent));
  setText($('#roRamSub'), [fmtMemory(ram.usedGb, ram.totalGb), ram.speedText || ''].filter(Boolean).join(' · '));
  setText($('#roNetVal'), `↓ ${fmtRate(net.downBytesPerSecond)}`);
  setText($('#roNetSub'), `↑ ${fmtRate(net.upBytesPerSecond)} · ${fmtLinkRate(net.linkBitsPerSecond)}`);
  drawReadoutSparks();
}
function drawReadoutSparks() {
  const gpuOk = !!(state.snapshot && state.snapshot.gpu && state.snapshot.gpu.available);
  const defs = [
    ['roCpuSpark', 'cpu', metricColor('cpu'), true],
    ['roGpuSpark', 'gpuUsage', metricColor('gpu'), true],
    ['roRamSpark', 'ram', metricColor('ram'), true],
    ['roNetSpark', 'netDown', metricColor('netDown'), false],
  ];
  for (const [id, key, color, percent] of defs) {
    const cv = $('#' + id);
    if (!cv) continue;
    let series = state.history[key] || [];
    if (key === 'gpuUsage' && !gpuOk) series = [];
    try {
      drawSpark(cv, series, {
        color, style: 'area', seconds: 60, percent, fallbackMax: 1024,
        lineWidth: 1.4, padTop: 4, padBottom: 3, baseline: false, endDot: true, fill: true,
      });
    } catch (err) { console.warn('spark', err); }
  }
}

/* ---- Canali ---- */
function channelSparkDraw(canvas, w) {
  const primary = primaryElement(w);
  const color = channelColor(primary);
  if (primary === 'ai' || primary === 'ds') {
    const days = state.ai && state.ai.deep && Array.isArray(state.ai.deep.days) ? state.ai.deep.days : [];
    const pts = days.filter((d) => d && Number.isFinite(Number(d.tokens))).map((d) => ({ v: Number(d.tokens) }));
    try {
      drawSpark(canvas, pts, { color, style: 'bars', baseline: true, endDot: false, lineWidth: 1, padTop: 2, padBottom: 2 });
    } catch { /* */ }
    return;
  }
  const series = primary ? (seriesForElement(primary) || []) : [];
  try {
    drawSpark(canvas, series, {
      color, style: 'area', seconds: 60, percent: primary === 'cpu' || primary === 'gpu' || primary === 'ram',
      fallbackMax: 1024, lineWidth: 1.3, padTop: 3, padBottom: 2, baseline: false, endDot: false, fill: true,
    });
  } catch { /* */ }
}
function drawChannelSparks() {
  $$('canvas[data-channel-spark]').forEach((cv) => {
    const w = widgetById(cv.dataset.channelSpark);
    if (w) channelSparkDraw(cv, w);
  });
}

function channelsHtml(widgets, selectedId) {
  if (!widgets.length) {
    return `<div class="empty">
      <span class="ic" aria-hidden="true">${ICONS.list}</span>
      <div class="empty-title">${esc(t('plancia.channelsEmptyTitle'))}</div>
      <p class="empty-body">${esc(t('plancia.channelsEmptyBody'))}</p>
      <div class="empty-actions"><a class="btn btn-primary btn-sm" href="#/aggiungi">${icon('add')}${esc(t('plancia.newWidget'))}</a></div>
    </div>`;
  }
  return widgets.map((w) => {
    const selected = w.id === selectedId;
    const primary = primaryElement(w);
    const color = channelColor(primary);
    const n = elementsOf(w).length;
    const meta = `${layoutLabel(w.layout)} · ${n} ${n === 1 ? t('common.element') : t('common.elements')}`;
    const name = displayName(w);
    return `<div class="channel${selected ? ' is-selected' : ''}${w.closed ? ' is-hidden' : ''}" data-channel-id="${esc(w.id)}" role="listitem">
      <button type="button" class="channel-main" data-action="select-widget" data-id="${esc(w.id)}" aria-pressed="${selected}" aria-label="${esc(t('plancia.selectWidget', { name }))}">
        <span class="led channel-led" aria-hidden="true" style="--led:${color}"></span>
        <span class="channel-text">
          <span class="channel-name-row">
            <span class="channel-name">${esc(name)}</span>
            ${!w.closed && w.topmost ? `<span class="chip chip-xs">${icon('pin')}${esc(t('common.topmost'))}</span>` : ''}
            ${w.closed ? `<span class="chip chip-xs chip-warn">${esc(t('common.hidden'))}</span>` : ''}
          </span>
          <span class="channel-meta">${esc(meta)}</span>
        </span>
        <canvas class="channel-spark" width="72" height="24" data-channel-spark="${esc(w.id)}" aria-hidden="true"></canvas>
      </button>
      <button type="button" class="switch channel-switch" role="switch" aria-checked="${!w.closed}" aria-label="${esc(t('plancia.toggleWidget', { name }))}" data-action="toggle-widget" data-id="${esc(w.id)}" data-tip="${esc(w.closed ? t('plancia.toggleWidget', { name }) : t('plancia.toggleWidget', { name }))}"></button>
      <button type="button" class="icon-btn channel-edit" data-action="open-widget" data-id="${esc(w.id)}" aria-label="${esc(t('plancia.editWidget', { name }))}" data-tip="${esc(t('common.edit'))}">${icon('edit')}</button>
    </div>`;
  }).join('');
}

/* ---- Provider AI (righe) ---- */
function providerRowsHtml() {
  return ['deepseek', 'openai', 'anthropic'].map((key) => {
    const st = providerState(key);
    return `<a class="provider-row" href="#/ai/${key}" data-level="${st.level}" title="${esc(st.detail || st.short)}">
      <span class="led" aria-hidden="true" style="--led:${st.color}"></span>
      <span class="provider-name">${esc(PROVIDER_LABELS[key])}</span>
      <span class="provider-state">${esc(st.short)}</span>
      ${icon('right', 'provider-arrow')}
    </a>`;
  }).join('');
}

/* ---- Stage: markup, mount, layout ---- */
function stageMetaFromConfig(w) {
  const n = elementsOf(w).length;
  return `${t('plancia.elementsLabel')}: ${n} · ${t('plancia.themeLabel')}: ${themeLabel(w.theme)} · ${t('plancia.materialLabel')}: ${backdropLabel(w.backdrop)}`;
}
function planciaStageHtml(w) {
  if (!w) {
    const closed = state.widgets.filter((x) => x.closed);
    return `<div class="stage-head">
        <div class="stage-id"><h2 class="stage-name">${esc(t('plancia.stage'))}</h2><span class="chip chip-mono">${esc(t('plancia.noSelectionChip'))}</span></div>
      </div>
      <div class="pozzetto pozzetto-empty">
        <div class="empty">
          <span class="ic" aria-hidden="true">${ICONS.monitor}</span>
          <div class="empty-title">${esc(t('plancia.emptyTitle'))}</div>
          <p class="empty-body">${esc(t('plancia.emptyBody'))}</p>
          <div class="empty-actions">
            <a class="btn btn-primary" href="#/aggiungi">${icon('add')}${esc(t('plancia.emptyCreate'))}</a>
            ${closed.length ? `<button type="button" class="btn btn-ghost" data-action="open-closed-modal">${icon('refresh')}${esc(t('plancia.emptyReopen'))}</button>` : ''}
          </div>
        </div>
      </div>`;
  }
  const name = displayName(w);
  return `<div class="stage-head">
      <div class="stage-id">
        <h2 class="stage-name" title="${esc(name)}">${esc(name)}</h2>
        <span class="chip chip-mono">${esc(layoutLabel(w.layout))}</span>
        ${w.closed ? `<span class="chip chip-warn">${icon('eyeOff')}${esc(t('common.hidden'))}</span>` : w.topmost ? `<span class="chip">${icon('pin')}${esc(t('common.topmost'))}</span>` : ''}
      </div>
      <div class="stage-actions">
        <button type="button" class="btn btn-ghost btn-sm" data-action="plancia-fit" aria-pressed="${state.planciaFit}" data-tip="${esc(t('plancia.fitTip'))}">${icon('fullscreen')}<span>${esc(state.planciaFit ? t('plancia.oneToOne') : t('plancia.fit'))}</span></button>
        <button type="button" class="btn btn-ghost btn-sm" data-action="open-widget" data-id="${esc(w.id)}" data-tip="${esc(t('common.edit'))}">${icon('edit')}${esc(t('common.edit'))}</button>
        <button type="button" class="btn btn-secondary btn-sm" data-action="front-widget" data-id="${esc(w.id)}" data-tip="${esc(t('plancia.openTip'))}">${icon('external')}${esc(t('common.open'))}</button>
      </div>
    </div>
    <div class="pozzetto" id="stagePozzetto">
      <span class="tick tl" aria-hidden="true"></span><span class="tick tr" aria-hidden="true"></span><span class="tick bl" aria-hidden="true"></span><span class="tick br" aria-hidden="true"></span>
      <div class="bench-tag" id="stageTag"></div>
      <div class="pozzetto-scroll" id="stageScroll">
        <div class="stage-fitbox" id="stageFitbox"><div class="stage-widget" id="stageWidget" aria-hidden="true"></div></div>
      </div>
      <div class="pozzetto-mask" aria-hidden="true"></div>
    </div>
    <p class="sr-only" id="stageSr"></p>
    <div class="stage-foot">
      <span class="stage-meta" id="stageMeta">${esc(stageMetaFromConfig(w))}</span>
      <a class="link-btn" href="#/widget/${encodeURIComponent(w.id)}">${esc(t('plancia.openEdit'))}${icon('right')}</a>
    </div>`;
}

function activeStageWidget() {
  if (state.route.name === 'widget') {
    if (state.route.missing) return null;
    return widgetById(state.route.id);
  }
  return selectedWidget();
}
function activeStageView() {
  return state.route.name === 'widget' ? state.editorStageView : state.stageView;
}
function activeStageFit() {
  return state.route.name === 'widget' ? state.editorFit : state.planciaFit;
}
function stageTagText(w, k, fit) {
  const base = `${t('plancia.previewTag')} · ${displayName(w)} · ${Math.round(Number(w.width) || 360)}×${Math.round(Number(w.height) || 170)}`;
  if (fit && k < 0.995) return `${base} · ${Math.round(k * 100)}%`;
  return base;
}
function previewFallbackHtml() {
  return `<div class="preview-missing"><span class="ic" aria-hidden="true">${ICONS.monitor}</span><strong>${esc(t('preview.missingTitle'))}</strong><span>${esc(t('preview.missingBody'))}</span></div>`;
}
function createPreviewView() {
  try {
    return createWidgetView({
      preview: true,
      onRefreshAi: () => { try { invoke('refresh_ai').catch(() => {}); } catch { /* */ } },
    });
  } catch (err) {
    console.warn('createWidgetView', err);
    return null;
  }
}
function mountStageViewFor(w) {
  const el = $('#stageWidget');
  if (!el || !w) return;
  el.innerHTML = '';
  el.style.width = Math.max(1, Number(w.width) || 360) + 'px';
  el.style.transform = '';
  const view = createPreviewView();
  if (!view) {
    el.innerHTML = previewFallbackHtml();
    state.stageScale = 1;
    updateStageTagOnly(w, 1, false);
    return;
  }
  try {
    view.mount(el, { config: clone(w), ...previewData() });
  } catch (err) {
    console.warn('mount stage', err);
    el.innerHTML = previewFallbackHtml();
    try { view.destroy(); } catch { /* */ }
    return;
  }
  applyCornerToView(view, w);
  if (state.route.name === 'widget') { state.editorStageView = view; state.editorStageId = w.id; }
  else { state.stageView = view; state.stageWidgetId = w.id; }
  el.dataset.mountedId = w.id;
  attachStageObservers();
  relayoutStage();
}
function destroyPlanciaStageView() {
  if (state.stageView) { try { state.stageView.destroy(); } catch { /* */ } }
  state.stageView = null;
  state.stageWidgetId = null;
}
function destroyEditorStageView() {
  if (state.editorStageView) { try { state.editorStageView.destroy(); } catch { /* */ } }
  state.editorStageView = null;
  state.editorStageId = null;
}
function destroyStageView() {
  destroyPlanciaStageView();
  destroyEditorStageView();
  detachStageObservers();
}
function remountStageView() {
  const w = activeStageWidget();
  const el = $('#stageWidget');
  if (!w || !el) return;
  if (state.route.name === 'widget') destroyEditorStageView();
  else destroyPlanciaStageView();
  el.innerHTML = '';
  mountStageViewFor(w);
}
function mountPlanciaStage(w) {
  destroyPlanciaStageView();
  if (!w) return;
  mountStageViewFor(w);
}
function mountEditorStage(w) {
  destroyEditorStageView();
  if (!w) return;
  mountStageViewFor(w);
}

let stageRO = null;
let stageRaf = 0;
function attachStageObservers() {
  detachStageObservers();
  if (typeof ResizeObserver === 'undefined') return;
  stageRO = new ResizeObserver(() => scheduleStageRelayout());
  const poz = $('#stagePozzetto');
  const widgetEl = $('#stageWidget');
  if (poz) stageRO.observe(poz);
  if (widgetEl) stageRO.observe(widgetEl);
}
function detachStageObservers() {
  if (stageRO) { try { stageRO.disconnect(); } catch { /* */ } stageRO = null; }
}
function scheduleStageRelayout() {
  if (stageRaf) return;
  stageRaf = requestAnimationFrame(() => {
    stageRaf = 0;
    relayoutStage();
  });
}
function updateStageTagOnly(w, k, fit) {
  setText($('#stageTag'), stageTagText(w, k, fit));
  setText($('#stageZoom'), fit && k < 0.995 ? `${Math.round(k * 100)}%` : '1:1');
}
function relayoutStage() {
  const poz = $('#stagePozzetto');
  const scroll = $('#stageScroll');
  const fitbox = $('#stageFitbox');
  const widgetEl = $('#stageWidget');
  const w = activeStageWidget();
  const view = activeStageView();
  if (!poz || !scroll || !fitbox || !widgetEl || !w || !view) return;
  const fit = activeStageFit();
  const wpx = Math.max(1, Number(w.width) || 360);
  let naturalH = 0;
  try { naturalH = Math.ceil(Number(view.getRequiredHeight?.()) || 0); } catch { naturalH = 0; }
  if (!Number.isFinite(naturalH) || naturalH <= 0) naturalH = Math.max(1, Math.round(Number(w.height) || 170));
  const availW = Math.max(40, scroll.clientWidth - 32);
  const availH = Math.max(40, scroll.clientHeight - 34 - 16);
  widgetEl.style.width = wpx + 'px';
  if (fit) {
    let k = Math.min(1, availW / wpx, availH / naturalH);
    if (!Number.isFinite(k) || k <= 0) k = 1;
    k = clamp(Math.round(k * 100) / 100, 0.2, 1);
    widgetEl.style.transform = `scale(${k})`;
    widgetEl.style.transformOrigin = 'top left';
    fitbox.style.width = Math.round(wpx * k) + 'px';
    fitbox.style.height = Math.round(naturalH * k) + 'px';
    poz.classList.add('is-fit');
    poz.classList.remove('is-overflow');
    state.stageScale = k;
    updateStageTagOnly(w, k, true);
  } else {
    widgetEl.style.transform = '';
    widgetEl.style.transformOrigin = '';
    fitbox.style.width = wpx + 'px';
    fitbox.style.height = 'auto';
    poz.classList.remove('is-fit');
    state.stageScale = 1;
    updateStageTagOnly(w, 1, false);
    requestAnimationFrame(() => {
      if (state.paused && state.route.name === 'plancia') { /* il layout resta valido */ }
      if (!scroll.isConnected) return;
      const overflowV = scroll.scrollHeight > scroll.clientHeight + 2;
      poz.classList.toggle('is-overflow', overflowV);
    });
  }
  updateStageSummary();
}
function stageSummaryText(w) {
  if (!w) return '';
  const s = state.snapshot || {};
  const parts = [];
  for (const key of elementsOf(w)) {
    if (key === 'cpu') parts.push(`CPU ${fmtPercent(s.cpu?.usagePercent)}`);
    else if (key === 'gpu') parts.push(s.gpu?.available ? `GPU ${fmtPercent(s.gpu.usagePercent)}` : 'GPU n/d');
    else if (key === 'ram') parts.push(`RAM ${fmtPercent(s.ram?.usagePercent)}`);
    else if (key === 'net') parts.push(`${L('Rete', 'Network')} ↓ ${fmtRate(s.network?.downBytesPerSecond)} ↑ ${fmtRate(s.network?.upBytesPerSecond)}`);
    else if (key === 'disk') parts.push(`${L('Disco', 'Disk')} ${fmtRate(s.disk?.readBytesPerSecond)}`);
    else if (key === 'ds') parts.push(`DeepSeek ${state.ai?.deepseekBalance || L('saldo n/d', 'balance n/a')}`);
    else if (key === 'ai') parts.push(`AI ${state.ai?.deepseekSpent ? L('speso', 'spent') + ' ' + state.ai.deepseekSpent : L('dati non disponibili', 'data unavailable')}`);
  }
  const text = parts.join(', ');
  return text ? t('plancia.stageSummary', { name: displayName(w), text }) : t('plancia.stageSummary', { name: displayName(w), text: t('plancia.srEmpty') });
}
function updateStageSummary() {
  const el = $('#stageSr');
  if (!el) return;
  const w = activeStageWidget();
  setText(el, w ? stageSummaryText(w) : t('plancia.srEmpty'));
}

/* ---- Refresh Plancia ---- */
let planciaRefreshTimer = null;
function schedulePlanciaRefresh() {
  clearTimeout(planciaRefreshTimer);
  planciaRefreshTimer = setTimeout(() => {
    planciaRefreshTimer = null;
    if (state.route.name === 'plancia') refreshPlancia();
  }, 30);
}
function captureListFocus(container) {
  const a = document.activeElement;
  if (!a || !container.contains(a)) return null;
  return {
    action: a.dataset?.action || '',
    id: a.dataset?.id || '',
    channel: a.closest('[data-channel-id]')?.dataset.channelId || '',
  };
}
function restoreListFocus(container, info) {
  if (!info) return;
  let sel = null;
  if (info.action) sel = container.querySelector(`[data-action="${cssEscape(info.action)}"][data-id="${cssEscape(info.id)}"]`);
  if (!sel && info.channel) sel = container.querySelector(`[data-channel-id="${cssEscape(info.channel)}"] .channel-main`);
  if (sel && typeof sel.focus === 'function') {
    requestAnimationFrame(() => { try { sel.focus({ preventScroll: true }); } catch { /* */ } });
  }
}
function refreshPlancia() {
  if (state.route.name !== 'plancia') return;
  const body = $('#channelsBody');
  if (!body) return;
  const widgets = state.widgets;
  if (state.selectedId && !widgetById(state.selectedId)) {
    const open = widgets.find((w) => !w.closed);
    state.selectedId = (open || widgets[0] || {}).id || null;
    persistSelected();
  }
  const sel = selectedWidget();
  const focusInfo = captureListFocus(body);
  const countEl = $('#channelsCount');
  if (countEl) setText(countEl, t('plancia.channelsCount', { n: widgets.length, v: widgets.filter((x) => !x.closed).length, w: widgets.length === 1 ? t('common.widget') : t('common.widgets') }));
  body.innerHTML = channelsHtml(widgets, state.selectedId);
  body.classList.toggle('channels-empty', widgets.length === 0);
  restoreListFocus(body, focusInfo);
  const pl = $('#providerList');
  if (pl) pl.innerHTML = providerRowsHtml();
  const host = $('#stageHost');
  if (host) {
    destroyPlanciaStageView();
    host.innerHTML = planciaStageHtml(sel);
    if (sel) mountPlanciaStage(sel);
    else updateStageSummary();
  }
  drawChannelSparks();
  updateShell(state.route);
}

function selectWidget(id) {
  const w = widgetById(id);
  if (!w || state.selectedId === id) return;
  pickSelected(id);
  if (state.route.name !== 'plancia') return;
  $$('.channel').forEach((ch) => {
    const on = ch.dataset.channelId === id;
    ch.classList.toggle('is-selected', on);
    const btn = ch.querySelector('.channel-main');
    if (btn) btn.setAttribute('aria-pressed', String(on));
  });
  const host = $('#stageHost');
  if (!host) return;
  destroyPlanciaStageView();
  host.innerHTML = planciaStageHtml(w);
  mountPlanciaStage(w);
  const poz = $('#stagePozzetto');
  if (poz) {
    poz.classList.add('is-swapping');
    setTimeout(() => { try { poz.classList.remove('is-swapping'); } catch { /* */ } }, 180);
  }
  updateStageSummary();
}

function updatePlanciaFitButton() {
  const btn = $('[data-action="plancia-fit"]');
  if (!btn) return;
  btn.setAttribute('aria-pressed', String(state.planciaFit));
  btn.innerHTML = `${icon('fullscreen')}<span>${esc(state.planciaFit ? t('plancia.oneToOne') : t('plancia.fit'))}</span>`;
}

function toggleStageFit() {
  if (state.route.name === 'widget') {
    state.editorFit = !state.editorFit;
    const seg = $('.fit-seg');
    if (seg) syncSeg(seg, state.editorFit ? 'fit' : '100');
    relayoutStage();
    return;
  }
  state.planciaFit = !state.planciaFit;
  updatePlanciaFitButton();
  relayoutStage();
}

async function toggleWidgetVisibility(id) {
  const w = widgetById(id);
  if (!w) return;
  const wantClosed = !w.closed;
  w.closed = wantClosed;
  refreshPlancia();
  try {
    if (wantClosed) {
      await invoke('close_widget', { id });
    } else {
      const saved = await invoke('reopen_widget', { id });
      if (saved && typeof saved === 'object') applySavedWidget(id, saved);
    }
    schedulePlanciaRefresh();
  } catch (err) {
    const cur = widgetById(id);
    if (cur) cur.closed = !wantClosed;
    refreshPlancia();
    showToast(t('toast.widgetToggleError', { msg: errText(err) }), { kind: 'error' });
  }
}

async function bringFront(id) {
  try {
    const saved = await invoke('bring_widget_front', { id });
    if (saved && typeof saved === 'object') applySavedWidget(id, saved);
    if (state.route.name === 'plancia') refreshPlancia();
    else if (currentEditorWidget()?.id === id) {
      const w = widgetById(id);
      if (w) { updateEditorChrome(w); }
    }
    showToast(t('toast.widgetFront', { name: displayName(widgetById(id)) }), { kind: 'ok', duration: 2800 });
  } catch (err) {
    showToast(t('toast.frontError', { msg: errText(err) }), { kind: 'error' });
  }
}

async function reopenWidgetAction(id) {
  const w = widgetById(id);
  if (!w) return;
  try {
    const saved = await invoke('reopen_widget', { id });
    if (saved && typeof saved === 'object') applySavedWidget(id, saved);
    else w.closed = false;
    refreshCurrentAfterWidgetsChange({ focusId: id });
    showToast(t('toast.widgetReopened', { name: displayName(widgetById(id)) }), { kind: 'ok', duration: 2800 });
  } catch (err) {
    showToast(t('toast.reopenError', { msg: errText(err) }), { kind: 'error' });
  }
}

function openClosedWidgetsModal() {
  const closed = state.widgets.filter((w) => w.closed);
  if (!closed.length) { showToast(t('plancia.noClosed'), { kind: 'info' }); return; }
  const body = `<p>${esc(t('plancia.closedBody'))}</p>
    <ul class="modal-list">
      ${closed.map((w) => `<li><span class="grow">${esc(displayName(w))}</span><span class="chip chip-mono">${esc(layoutMono(w.layout))}</span><button type="button" class="btn btn-secondary btn-sm" data-closed-id="${esc(w.id)}">${icon('refresh')}${esc(t('plancia.reopen'))}</button></li>`).join('')}
    </ul>`;
  openDialog({
    title: t('plancia.closedTitle'),
    bodyHtml: body,
    iconName: 'monitor',
    actions: [{ label: t('common.close'), value: null, kind: 'secondary', initial: true }],
    onMount: (modal, close) => {
      $$('[data-closed-id]', modal).forEach((b) => {
        b.addEventListener('click', () => { const id = b.dataset.closedId; close(null); reopenWidgetAction(id); });
      });
    },
  });
}

function renderPlancia() {
  const widgets = state.widgets;
  const visible = widgets.filter((w) => !w.closed).length;
  return `<div class="page plancia">
    <header class="page-head">
      <div class="page-head-text">
        <h1 class="page-title">${esc(t('plancia.title'))}</h1>
        <p class="page-sub">${esc(t('plancia.subtitle'))}</p>
      </div>
      <div class="page-actions">
        <button type="button" class="btn btn-secondary" data-action="plancia-pause" aria-pressed="${state.paused}">${icon(state.paused ? 'play' : 'pause')}<span class="pause-label">${esc(state.paused ? t('pause.offShort') : t('pause.onShort'))}</span></button>
        <a class="btn btn-primary" href="#/aggiungi">${icon('add')}${esc(t('plancia.newWidget'))}</a>
      </div>
    </header>
    ${readoutsHtml()}
    <div class="plancia-grid">
      <section class="panel stage-panel" aria-label="${esc(t('plancia.stage'))}">
        <div id="stageHost">${planciaStageHtml(selectedWidget())}</div>
      </section>
      <div class="plancia-side">
        <section class="panel channels-panel" aria-label="${esc(t('plancia.channels'))}">
          <div class="panel-head">
            <h2 class="panel-title">${esc(t('plancia.channels'))}</h2>
            <span class="panel-sub" id="channelsCount">${esc(t('plancia.channelsCount', { n: widgets.length, v: visible, w: widgets.length === 1 ? t('common.widget') : t('common.widgets') }))}</span>
            <a class="btn btn-ghost btn-sm channel-manage" href="#/aggiungi">${icon('add')}${esc(t('plancia.manage'))}</a>
          </div>
          <div class="channels-body${widgets.length ? '' : ' channels-empty'}" id="channelsBody" role="list">${channelsHtml(widgets, state.selectedId)}</div>
        </section>
        <section class="panel providers-panel" aria-label="${esc(t('plancia.providers'))}">
          <div class="panel-head">
            <h2 class="panel-title">${esc(t('plancia.providers'))}</h2>
            <span class="panel-sub">${esc(t('plancia.providersSub'))}</span>
          </div>
          <div class="provider-list" id="providerList">${providerRowsHtml()}</div>
          <div class="provider-foot"><a class="link-btn" href="#/ai/${esc(state.lastProvider || 'deepseek')}">${esc(t('plancia.configureProviders'))}${icon('right')}</a></div>
        </section>
      </div>
    </div>
  </div>`;
}

function initPlancia() {
  const sel = selectedWidget();
  if (sel) mountPlanciaStage(sel);
  else { attachStageObservers(); updateStageSummary(); }
  updateReadouts();
  drawChannelSparks();
  requestAnimationFrame(() => { drawChannelSparks(); updateStageSummary(); });
  addCleanup(() => { destroyPlanciaStageView(); detachStageObservers(); });
}

/* Gestione eventi widget (comune a tutte le pagine) */
function refreshCurrentAfterWidgetsChange({ focusId = null } = {}) {
  switch (state.route.name) {
    case 'plancia':
      schedulePlanciaRefresh();
      break;
    case 'widget': {
      const cur = currentEditorWidget();
      if (!cur) { navigate('#/plancia'); break; }
      updateEditorChrome(cur);
      break;
    }
    case 'aggiungi':
      refreshAddLimitUI();
      break;
    case 'impostazioni':
      refreshSettingsMaintenance({ stealFocus: !!focusId });
      break;
    case 'ai':
      updateAiBudgetUI();
      refreshAiDynamic();
      break;
    default: break;
  }
}

/* ============================================================================
 * 18. Editor widget
 * ========================================================================== */
Object.assign(STR, {
  'editor.crumb': ['Widget', 'Widget'],
  'editor.nameLabel': ['Nome del widget', 'Widget name'],
  'editor.chipTopmost': ['In primo piano', 'Always on top'],
  'editor.chipVisible': ['Visibile', 'Visible'],
  'editor.chipHidden': ['Nascosto', 'Hidden'],
  'editor.bringFront': ['Porta in primo piano', 'Bring to front'],
  'editor.fitHeight': ['Adatta altezza', 'Fit height'],
  'editor.layoutsLabel': ['Layout del widget', 'Widget layout'],
  'editor.themeLabel': ['Tema del widget', 'Widget theme'],
  'editor.fitLabel': ['Scala anteprima', 'Preview scale'],
  'editor.fitOption': ['Adatta', 'Fit'],
  'editor.fit100': ['100%', '100%'],
  'editor.properties': ['Proprietà', 'Properties'],
  'editor.sec.composizione': ['Composizione', 'Composition'],
  'editor.sec.elementi': ['Elementi visibili', 'Visible elements'],
  'editor.sec.colori': ['Colori metriche', 'Metric colours'],
  'editor.sec.grafici': ['Grafici', 'Graphs'],
  'editor.sec.dimensioni': ['Dimensioni e scala', 'Size & scale'],
  'editor.sec.comportamento': ['Comportamento', 'Behaviour'],
  'editor.comp.name': ['Nome', 'Name'],
  'editor.comp.theme': ['Tema', 'Theme'],
  'editor.comp.backdrop': ['Materiale', 'Material'],
  'editor.comp.backdropHelp': ['Materiale del pannello per questo widget. “Pannello pieno” ignora la trasparenza di Windows.', 'Panel material for this widget. “Solid panel” ignores Windows transparency.'],
  'editor.comp.opacity': ['Opacità pannello', 'Panel opacity'],
  'editor.comp.opacityHelp': ['0% = pannello trasparente, 100% = pieno.', '0% = transparent panel, 100% = solid.'],
  'editor.el.hint': ['Trascina le righe o usa le frecce per cambiare l’ordine; lo switch mostra o nasconde l’elemento. Almeno uno resta visibile.', 'Drag rows or use the arrows to reorder; the switch shows or hides the element. At least one stays visible.'],
  'editor.el.visible': ['Visibili', 'Visible'],
  'editor.el.hidden': ['Nascosti', 'Hidden'],
  'editor.el.noneHidden': ['Nessun elemento nascosto.', 'No hidden elements.'],
  'editor.el.moveUp': ['Sposta {name} su', 'Move {name} up'],
  'editor.el.moveDown': ['Sposta {name} giù', 'Move {name} down'],
  'editor.el.toggle': ['Mostra o nascondi {name}', 'Show or hide {name}'],
  'editor.el.reset': ['Ripristina ordine', 'Reset order'],
  'editor.el.moved': ['“{name}” spostato in posizione {pos} di {total}.', '“{name}” moved to position {pos} of {total}.'],
  'editor.el.nowVisible': ['“{name}” mostrato.', '“{name}” shown.'],
  'editor.el.nowHidden': ['“{name}” nascosto.', '“{name}” hidden.'],
  'editor.el.orderReset': ['Ordine degli elementi ripristinato.', 'Element order reset.'],
  'editor.el.atLeastOne': ['Almeno un elemento deve restare visibile.', 'At least one element must stay visible.'],
  'editor.colorPopTitle': ['Colore {name}', 'Colour {name}'],
  'editor.colorAuto': ['Automatico', 'Automatic'],
  'editor.colorBtn': ['Colore {name}: {value} — apri palette', 'Colour {name}: {value} — open palette'],
  'editor.colorCustomLabel': ['Colore personalizzato in esadecimale', 'Custom hex colour'],
  'editor.colorInvalid': ['Hex non valido: usa #RRGGBB (es. #4CC2FF).', 'Invalid hex: use #RRGGBB (e.g. #4CC2FF).'],
  'editor.colorNoteAuto': ['Automatico: verde, ambra o rosso in base al valore (barre e valori dei pannelli); i grafici usano il colore predefinito della metrica.', 'Automatic: green, amber or red by value (panel bars and values); graphs use the metric’s default colour.'],
  'editor.colorNoteDefault': ['Automatico: colore predefinito della metrica (nessuna soglia).', 'Automatic: metric default colour (no threshold).'],
  'editor.colorSectionNote': ['I colori personalizzati valgono per valori, barre e grafici del widget. Non cambiano il colore di accento del Hub.', 'Custom colours apply to the widget’s values, bars and graphs. They do not change the Hub accent colour.'],
  'editor.graph.style': ['Stile', 'Style'],
  'editor.graph.duration': ['Durata', 'Duration'],
  'editor.graph.update': ['Aggiornamento', 'Refresh'],
  'editor.graph.width': ['Larghezza grafici', 'Graph width'],
  'editor.graph.height': ['Altezza grafici', 'Graph height'],
  'editor.graph.scaleNote': ['1,00× è la proporzione predefinita; i grafici si adattano allo spazio disponibile.', '1.00× is the default proportion; graphs adapt to the available space.'],
  'editor.size.width': ['Larghezza', 'Width'],
  'editor.size.height': ['Altezza', 'Height'],
  'editor.size.widthErr': ['Larghezza non valida: tra 140 e 4000 px.', 'Invalid width: between 140 and 4000 px.'],
  'editor.size.heightErr': ['Altezza non valida: tra 70 e 2000 px.', 'Invalid height: between 70 and 2000 px.'],
  'editor.size.dimsHelp': ['Dimensioni della finestra del widget in pixel. La scala generale ridimensiona l’intero contenuto.', 'Widget window size in pixels. Overall scale resizes the whole content.'],
  'editor.size.fit': ['Adatta altezza', 'Fit height'],
  'editor.size.fitHelp': ['Misura il contenuto e imposta l’altezza della finestra (e dell’anteprima).', 'Measures the content and sets the window (and preview) height.'],
  'editor.size.uiScale': ['Scala generale', 'Overall scale'],
  'editor.size.textScale': ['Dimensione testo', 'Text size'],
  'editor.size.rowScale': ['Altezza elementi', 'Row height'],
  'editor.beh.topmost': ['Sempre in primo piano', 'Always on top'],
  'editor.beh.topmostHelp': ['Il widget resta sopra le altre finestre.', 'The widget stays above other windows.'],
  'editor.beh.keepOnDesktop': ['Tieni sul desktop', 'Keep on desktop'],
  'editor.beh.keepOnDesktopHelp': ['Resta visibile anche quando mostri il desktop.', 'Stays visible when you show the desktop.'],
  'editor.beh.locked': ['Blocca posizione', 'Lock position'],
  'editor.beh.lockedHelp': ['Impedisce di spostare o ridimensionare la finestra.', 'Prevents moving or resizing the window.'],
  'editor.beh.clickThrough': ['HUD: clic attraverso', 'HUD: click-through'],
  'editor.beh.clickThroughHelp': ['I clic passano al contenuto sottostante. Premi {hotkey} per uscire dalla modalità HUD.', 'Clicks pass through to what is underneath. Press {hotkey} to leave HUD mode.'],
  'editor.beh.softwareRender': ['Rendering CPU', 'CPU rendering'],
  'editor.beh.softwareRenderHelp': ['Usa il rendering software per ridurre l’uso della GPU (overlay FPS NVIDIA).', 'Uses software rendering to reduce GPU load (NVIDIA FPS overlay).'],
  'editor.beh.showSecondary': ['Metriche estese', 'Extended metrics'],
  'editor.beh.showSecondaryHelp': ['Nella riga del titolo, allineate a destra (dopo la ⓘ): frequenza e watt (CPU, GPU), temperatura e RPM (disco), GB (RAM), link (rete); in Righe/Card/Tessere le stesse voci sono nelle righe. Come il monitor di Argus.', 'In the title row, right-aligned (after the ⓘ): frequency and watts (CPU, GPU), temperature and RPM (disk), GB (RAM), link (net); in Rows/Cards/Tiles the same readings are in the rows. Like the Argus monitor.'],
  'editor.beh.monitor': ['Monitor', 'Monitor'],
  'editor.beh.monitorHelp': ['Il widget si apre sul monitor principale; la posizione si regola trascinando la finestra.', 'The widget opens on the primary monitor; drag the window to reposition it.'],
  'editor.beh.monitorMain': ['Principale', 'Primary'],
  'editor.beh.corner': ['Angoli arrotondati', 'Rounded corners'],
  'editor.beh.cornerGlobal': ['Come il globale ({radius} px)', 'Same as global ({radius} px)'],
  'editor.beh.cornerGlobalHelp': ['Segue Hub → Aspetto e la stondatura rilevata ({detected}). Spegnilo per scegliere un raggio solo per questo widget.', 'Follows Hub → Appearance and the detected rounding ({detected}). Turn it off to choose a radius for this widget only.'],
  'editor.beh.cornerRadius': ['Raggio angoli', 'Corner radius'],
  'editor.beh.cornerHelp': ['0 = squadrato, {small} = piccolo, {big} = arrotondato: il bordo combacia con il vetro di Windows. Il raggio della finestra lo decide Windhawk/Windows; altri valori arrotondano solo il pannello.', '0 = square, {small} = small, {big} = rounded: the border matches the Windows glass. The window radius is decided by Windhawk/Windows; other values only round the panel.'],
  'editor.beh.cornerWarn': ['A {value} px il pannello si arrotonda a {value} px, ma il vetro resta a {dwm} px: per un bordo pulito usa {big}, {small} o 0 px.', 'At {value} px the panel rounds to {value} px, but the glass stays at {dwm} px: for a clean border use {big}, {small} or 0 px.'],
  'editor.foot.close': ['Chiudi widget', 'Close widget'],
  'editor.foot.reopen': ['Riapri widget', 'Reopen widget'],
  'editor.foot.closeNote': ['La configurazione resta salvata: potrai riaprirlo da Impostazioni → Manutenzione o dalla Plancia.', 'The configuration stays saved: reopen it from Settings → Maintenance or from the Overview.'],
  'editor.foot.reopenNote': ['Il widget è nascosto. Riaprilo per mostrarlo di nuovo sul desktop.', 'The widget is hidden. Reopen it to show it on the desktop again.'],
  'editor.foot.duplicate': ['Duplica', 'Duplicate'],
  'editor.closeTitle': ['Chiudere il widget “{name}”?', 'Close widget “{name}”?'],
  'editor.closeBody': ['La configurazione resta salvata e potrai riaprirlo in qualsiasi momento da Impostazioni → Manutenzione o dalla Plancia.', 'The configuration stays saved and you can reopen it anytime from Settings → Maintenance or the Overview.'],
  'editor.closeConfirm': ['Chiudi widget', 'Close widget'],
  'editor.closeError': ['Impossibile chiudere il widget: {msg}', 'Could not close the widget: {msg}'],
  'editor.fitHeightToast': ['Altezza adattata al contenuto.', 'Height fitted to content.'],
  'editor.fitHeightError': ['Impossibile adattare l’altezza: {msg}', 'Could not fit height: {msg}'],
  'editor.duplicated': ['Widget duplicato: “{name}”.', 'Widget duplicated: “{name}”.'],
  'editor.duplicateError': ['Impossibile duplicare il widget: {msg}', 'Could not duplicate the widget: {msg}'],
  'editor.titleSaved': ['Nome aggiornato.', 'Name updated.'],
});

function derivedName(w) {
  return displayName({ ...w, name: '' });
}
function pctOf(value, min, max) {
  const v = Number(value);
  const p = ((v - min) / (max - min)) * 100;
  return clamp(Number.isFinite(p) ? p : 0, 0, 100);
}
function selectHtml({ id, value, options, attrs = '' }) {
  return `<div class="select-wrap"><select class="select" id="${esc(id)}" ${attrs}>${options.map((o) => `<option value="${esc(String(o.value))}"${String(o.value) === String(value) ? ' selected' : ''}>${esc(o.label)}</option>`).join('')}</select>${icon('down', 'select-chevron')}</div>`;
}
function sliderFieldHtml({ id, label, min, max, step, value, display, ariaLabel }) {
  const v = Number(value);
  return `<div class="slider-field">
    <div class="slider-field-head"><label for="${esc(id)}">${esc(label)}</label><span class="slider-val mono" id="${esc(id)}Val">${esc(display)}</span></div>
    <input class="slider" id="${esc(id)}" type="range" min="${min}" max="${max}" step="${step}" value="${v}" style="--val:${pctOf(v, min, max)}%" aria-label="${esc(ariaLabel || label)}">
  </div>`;
}

function getOpenSections(id) {
  if (!state.openSections.has(id)) state.openSections.set(id, new Set(['composizione', 'elementi']));
  return state.openSections.get(id);
}

function editorChipsHtml(w) {
  if (w.closed) return `<span class="chip chip-warn">${icon('eyeOff')}${esc(t('editor.chipHidden'))}</span>`;
  if (w.topmost) return `<span class="chip">${icon('pin')}${esc(t('editor.chipTopmost'))}</span>`;
  return `<span class="chip">${icon('eye')}${esc(t('editor.chipVisible'))}</span>`;
}

function composeBodyHtml(w) {
  const opacityPct = Math.round(clamp(Number(w.panelOpacity ?? 0.45), 0, 1) * 100);
  return `
    <div class="field">
      <label class="field-label" for="edName">${esc(t('editor.comp.name'))}</label>
      <input class="input" id="edName" type="text" maxlength="64" value="${esc(w.name || '')}" placeholder="${esc(derivedName(w))}" spellcheck="false" autocomplete="off">
    </div>
    <div class="field">
      <span class="field-label">${esc(t('editor.comp.theme'))}</span>
      ${segHtml({ name: 'editor-theme', label: t('editor.comp.theme'), options: THEME_OPTIONS.map((o) => ({ value: o.value, label: themeSegLabel(o.value) })), value: w.theme, block: true, compact: true })}
    </div>
    <div class="field">
      <label class="field-label" for="edBackdrop">${esc(t('editor.comp.backdrop'))}</label>
      ${selectHtml({ id: 'edBackdrop', value: w.backdrop || 'blur', options: BACKDROPS.map((b) => ({ value: b.value, label: b.name[langIndex()] })) })}
      <p class="field-help">${esc(t('editor.comp.backdropHelp'))}</p>
    </div>
    <div class="field">
      <div class="slider-field-head"><label for="edOpacity">${esc(t('editor.comp.opacity'))}</label><span class="slider-val mono" id="edOpacityVal">${opacityPct}%</span></div>
      <input class="slider" id="edOpacity" type="range" min="0" max="100" step="1" value="${opacityPct}" style="--val:${opacityPct}%" aria-label="${esc(t('editor.comp.opacity'))}">
      <p class="field-help">${esc(t('editor.comp.opacityHelp'))}</p>
    </div>`;
}

function elRowHtml(key, { visible, idx, total }) {
  const meta = (ELEMENT_META[key]?.name || [key, key])[langIndex()];
  const grip = `<svg viewBox="0 0 10 16" aria-hidden="true"><circle cx="3" cy="3" r="1.1"/><circle cx="7" cy="3" r="1.1"/><circle cx="3" cy="8" r="1.1"/><circle cx="7" cy="8" r="1.1"/><circle cx="3" cy="13" r="1.1"/><circle cx="7" cy="13" r="1.1"/></svg>`;
  return `<div class="el-row${visible ? '' : ' is-hidden-row'}" data-el-row="${key}" data-el-group="${visible ? 'visible' : 'hidden'}"${visible ? ' draggable="true"' : ''}>
    ${visible ? `<span class="el-grip" aria-hidden="true">${grip}</span>` : `<span class="el-grip is-empty" aria-hidden="true"></span>`}
    <span class="el-ico" aria-hidden="true">${elIconHtml(key)}</span>
    <span class="el-name">${esc(meta)}</span>
    <span class="el-actions">
      ${visible ? `<button type="button" class="icon-btn" data-action="el-move" data-el="${key}" data-dir="-1" aria-label="${esc(t('editor.el.moveUp', { name: meta }))}" data-tip="${esc(t('editor.el.moveUp', { name: meta }))}"${idx === 0 ? ' disabled' : ''}>${icon('up')}</button>
      <button type="button" class="icon-btn" data-action="el-move" data-el="${key}" data-dir="1" aria-label="${esc(t('editor.el.moveDown', { name: meta }))}" data-tip="${esc(t('editor.el.moveDown', { name: meta }))}"${idx === total - 1 ? ' disabled' : ''}>${icon('down')}</button>` : ''}
      <button type="button" class="switch" role="switch" aria-checked="${visible}" aria-label="${esc(t('editor.el.toggle', { name: meta }))}" data-action="el-toggle" data-el="${key}"></button>
    </span>
  </div>`;
}
function elementsBodyHtml(w) {
  const order = fullOrder(w);
  const visible = order.filter((k) => elementVisible(w, k));
  const hidden = order.filter((k) => !elementVisible(w, k));
  return `<p class="acc-note">${esc(t('editor.el.hint'))}</p>
    <div class="el-group">
      <div class="group-label"><span>${esc(t('editor.el.visible'))}</span><span class="count">(${visible.length})</span></div>
      <div class="el-list" id="elListVisible">${visible.map((k, i) => elRowHtml(k, { visible: true, idx: i, total: visible.length })).join('')}</div>
    </div>
    <div class="el-group">
      <div class="group-label"><span>${esc(t('editor.el.hidden'))}</span><span class="count">(${hidden.length})</span></div>
      ${hidden.length ? `<div class="el-list" id="elListHidden">${hidden.map((k, i) => elRowHtml(k, { visible: false, idx: i, total: hidden.length })).join('')}</div>` : `<div class="acc-note">${esc(t('editor.el.noneHidden'))}</div>`}
    </div>
    <button type="button" class="btn btn-ghost btn-sm el-reset" data-action="el-reset">${icon('undo')}${esc(t('editor.el.reset'))}</button>
    <p class="sr-only" id="elsLive" aria-live="polite"></p>`;
}
function elementsSectionHtml(w) {
  return `<div id="elementsBody">${elementsBodyHtml(w)}</div>`;
}

function colorRowHtml(w, key) {
  const raw = w.colors && w.colors[key] ? String(w.colors[key]) : 'auto';
  const isAuto = !raw || raw === 'auto';
  const sw = isAuto ? metricColor(METRIC_DEFAULT_KEY[key] || 'cpu') : raw;
  const name = (ELEMENT_META[key]?.name || [key, key])[langIndex()];
  const label = t('editor.colorBtn', { name, value: isAuto ? t('editor.colorAuto') : raw.toUpperCase() });
  return `<div class="color-row" data-color-row="${key}">
    <span class="color-label"><span class="color-dot" aria-hidden="true" style="--dot:${sw}"></span>${esc(name)}</span>
    <button type="button" class="color-btn${isAuto ? ' is-auto' : ''}" data-action="color-open" data-el="${key}" aria-haspopup="dialog" aria-label="${esc(label)}"><span class="color-swatch" aria-hidden="true" style="--sw:${sw}"></span><span class="color-text ${isAuto ? 'is-auto' : 'is-hex'}">${esc(isAuto ? t('editor.colorAuto') : raw.toUpperCase())}</span></button>
  </div>`;
}
function colorSectionHtml(w) {
  return `<div class="color-rows">${['cpu', 'gpu', 'ram', 'disk', 'net', 'ds'].map((k) => colorRowHtml(w, k)).join('')}</div>
    <p class="acc-note">${esc(t('editor.colorSectionNote'))}</p>`;
}

function graphsSectionHtml(w) {
  const secOpts = GRAPH_SECONDS_OPTIONS.map((s) => ({ value: s, label: s < 60 ? `${s} s` : `${s / 60} min` }));
  const intOpts = GRAPH_INTERVAL_OPTIONS.map((s) => ({ value: s, label: s < 1 ? L('0,5 s', '0.5 s') : `${s} s` }));
  return `
    <div class="field">
      <span class="field-label">${esc(t('editor.graph.style'))}</span>
      ${segHtml({ name: 'editor-graphstyle', label: t('editor.graph.style'), options: GRAPH_STYLES.map((o) => ({ value: o.value, label: o.name[langIndex()] })), value: w.graphStyle || 'area', block: true, compact: true })}
    </div>
    <div class="field">
      <label class="field-label" for="edGraphSeconds">${esc(t('editor.graph.duration'))}</label>
      ${selectHtml({ id: 'edGraphSeconds', value: w.graphSeconds ?? 60, options: secOpts })}
    </div>
    <div class="field">
      <label class="field-label" for="edInterval">${esc(t('editor.graph.update'))}</label>
      ${selectHtml({ id: 'edInterval', value: w.intervalSeconds ?? 1, options: intOpts })}
    </div>
    ${sliderFieldHtml({ id: 'edGraphW', label: t('editor.graph.width'), min: 0.3, max: 4, step: 0.05, value: w.graphWidthScale ?? 1, display: fmtScale(w.graphWidthScale ?? 1) })}
    ${sliderFieldHtml({ id: 'edGraphH', label: t('editor.graph.height'), min: 0.4, max: 3, step: 0.05, value: w.graphHeightScale ?? 1, display: fmtScale(w.graphHeightScale ?? 1) })}
    <p class="acc-note">${esc(t('editor.graph.scaleNote'))}</p>`;
}

function sizeSectionHtml(w) {
  return `
    <div class="dims-row">
      <div class="dims-field">
        <label for="edWidth">${esc(t('editor.size.width'))} (px)</label>
        <input class="input" id="edWidth" type="number" min="140" max="4000" step="10" value="${Math.round(Number(w.width) || 360)}" inputmode="numeric">
      </div>
      <div class="dims-field">
        <label for="edHeight">${esc(t('editor.size.height'))} (px)</label>
        <input class="input" id="edHeight" type="number" min="70" max="2000" step="10" value="${Math.round(Number(w.height) || 170)}" inputmode="numeric">
      </div>
    </div>
    <div class="field-error" id="edWidthErr" hidden>${icon('warn')}<span>${esc(t('editor.size.widthErr'))}</span></div>
    <div class="field-error" id="edHeightErr" hidden>${icon('warn')}<span>${esc(t('editor.size.heightErr'))}</span></div>
    <p class="acc-note">${esc(t('editor.size.dimsHelp'))}</p>
    <div class="field">
      <button type="button" class="btn btn-secondary btn-sm" data-action="widget-fit" style="align-self:flex-start">${icon('fullscreen')}${esc(t('editor.size.fit'))}</button>
      <p class="field-help">${esc(t('editor.size.fitHelp'))}</p>
    </div>
    ${sliderFieldHtml({ id: 'edUiScale', label: t('editor.size.uiScale'), min: 0.5, max: 2.5, step: 0.05, value: w.uiScale ?? 1, display: fmtScale(w.uiScale ?? 1) })}
    ${sliderFieldHtml({ id: 'edTextScale', label: t('editor.size.textScale'), min: 0.6, max: 2.2, step: 0.05, value: w.textScale ?? 1, display: fmtScale(w.textScale ?? 1) })}
    ${sliderFieldHtml({ id: 'edRowScale', label: t('editor.size.rowScale'), min: 0.6, max: 3, step: 0.05, value: w.rowScale ?? 1, display: fmtScale(w.rowScale ?? 1) })}`;
}

function switchRowHtml(key, checked, label, help) {
  return `<label class="switch-row">
    <span class="switch-text"><span class="switch-label">${esc(label)}</span><span class="switch-help">${esc(help)}</span></span>
    <button type="button" class="switch" role="switch" aria-checked="${checked}" data-action="beh-toggle" data-key="${key}" aria-label="${esc(label)}"></button>
  </label>`;
}

/* Angoli: helper condivisi tra editor widget e Aspetto (stessa regola del backend). */
function cornerProfileNow() {
  return normalizeCornerProfile(state.cornerProfile);
}
function cornerSourceName(profile) {
  return normalizeCornerProfile(profile).source === 'windhawk' ? 'Windhawk' : 'Windows';
}
function cornerDetectedShort(profile) {
  const p = normalizeCornerProfile(profile);
  return `${cornerSourceName(p)} · ${p.radius} px`;
}
function cornerDetectedText(profile) {
  const p = normalizeCornerProfile(profile);
  return t('corners.detected', { source: cornerSourceName(p), radius: p.radius, small: p.smallRadius });
}
function cornerGlobalEffective() {
  return Math.round(effectiveCornerRadius(null, state.prefs.widgetCornerRadius, cornerProfileNow()));
}
function cornerOwnValue(w) {
  return normalizeWidgetCorner(w ? w.cornerRadius : null);
}
function cornerWarnText(value, profile) {
  const p = normalizeCornerProfile(profile);
  const v = Math.round(Number(value));
  return t('corners.warn', {
    value: v,
    big: Math.round(p.radius),
    small: Math.round(p.smallRadius),
    dwm: Math.round(dwmCornerRadius(v, p)),
  });
}
function cornerEditorHtml(w) {
  const profile = cornerProfileNow();
  const own = cornerOwnValue(w);
  const globalEff = cornerGlobalEffective();
  const big = Math.round(profile.radius);
  const small = Math.round(profile.smallRadius);
  const val = own === null ? globalEff : own;
  const clean = own === null || isCleanCorner(val, profile);
  return `<div class="field" id="edCornerField">
    <div class="field-label">${esc(t('editor.beh.corner'))}</div>
    <label class="switch-row">
      <span class="switch-text"><span class="switch-label">${esc(t('editor.beh.cornerGlobal', { radius: globalEff }))}</span><span class="switch-help">${esc(t('editor.beh.cornerGlobalHelp', { detected: cornerDetectedShort(profile) }))}</span></span>
      <button type="button" class="switch" role="switch" aria-checked="${own === null}" data-action="beh-corner-global" aria-label="${esc(t('editor.beh.corner'))}"></button>
    </label>
    <div class="field" id="edCornerCustom"${own === null ? ' hidden' : ''}>
      ${sliderFieldHtml({ id: 'edCornerRadius', label: t('editor.beh.cornerRadius'), min: 0, max: CORNER_MAX, step: 1, value: val, display: `${val} px` })}
      <p class="field-help" id="edCornerHelp">${esc(t('editor.beh.cornerHelp', { big, small }))}</p>
      <p class="field-help" id="edCornerWarn"${clean ? ' hidden' : ''}>${esc(cornerWarnText(val, profile))}</p>
    </div>
  </div>`;
}
function behaviorSectionHtml(w) {
  const hotkey = state.prefs.hudHotkey || 'Ctrl+Alt+H';
  return `
    ${switchRowHtml('topmost', !!w.topmost, t('editor.beh.topmost'), t('editor.beh.topmostHelp'))}
    ${switchRowHtml('keepOnDesktop', !!w.keepOnDesktop, t('editor.beh.keepOnDesktop'), t('editor.beh.keepOnDesktopHelp'))}
    ${switchRowHtml('locked', !!w.locked, t('editor.beh.locked'), t('editor.beh.lockedHelp'))}
    ${switchRowHtml('clickThrough', !!w.clickThrough, t('editor.beh.clickThrough'), t('editor.beh.clickThroughHelp', { hotkey }))}
    ${switchRowHtml('softwareRender', !!w.softwareRender, t('editor.beh.softwareRender'), t('editor.beh.softwareRenderHelp'))}
    ${switchRowHtml('showSecondary', w.showSecondary !== false, t('editor.beh.showSecondary'), t('editor.beh.showSecondaryHelp'))}
    ${cornerEditorHtml(w)}
    <div class="field">
      <div class="info-row"><span class="info-label">${esc(t('editor.beh.monitor'))}</span><span class="info-val mono">${esc(w.monitor || t('editor.beh.monitorMain'))}</span></div>
      <p class="field-help">${esc(t('editor.beh.monitorHelp'))}</p>
    </div>`;
}

function accItemHtml(w, open, id, title, bodyHtml, hint = '') {
  const isOpen = open.has(id);
  return `<section class="acc-item${isOpen ? ' is-open' : ''}" data-acc="${id}">
    <button type="button" class="acc-head" aria-expanded="${isOpen}" aria-controls="acc-body-${id}" data-action="editor-section" data-section="${id}">
      <span class="acc-title">${esc(title)}</span>${hint ? `<span class="acc-hint">${esc(hint)}</span>` : ''}${icon('down', 'acc-chevron')}
    </button>
    <div class="acc-body" id="acc-body-${id}" role="region" aria-label="${esc(title)}"><div class="acc-inner">${bodyHtml}</div></div>
  </section>`;
}
function accordionHtml(w, open) {
  const visCount = elementsOf(w).length;
  return [
    accItemHtml(w, open, 'composizione', t('editor.sec.composizione'), composeBodyHtml(w)),
    accItemHtml(w, open, 'elementi', t('editor.sec.elementi'), elementsSectionHtml(w), `${visCount}/${ELEMENT_KEYS.length}`),
    accItemHtml(w, open, 'colori', t('editor.sec.colori'), colorSectionHtml(w)),
    accItemHtml(w, open, 'grafici', t('editor.sec.grafici'), graphsSectionHtml(w)),
    accItemHtml(w, open, 'dimensioni', t('editor.sec.dimensioni'), sizeSectionHtml(w)),
    accItemHtml(w, open, 'comportamento', t('editor.sec.comportamento'), behaviorSectionHtml(w)),
  ].join('');
}
function editorFootHtml(w) {
  return `<div class="inspector-foot-row">
      <button type="button" class="btn btn-ghost-danger" data-action="widget-close">${icon(w.closed ? 'refresh' : 'x')}${esc(w.closed ? t('editor.foot.reopen') : t('editor.foot.close'))}</button>
      <button type="button" class="btn btn-secondary" data-action="widget-duplicate">${icon('copy')}${esc(t('editor.foot.duplicate'))}</button>
    </div>
    <p class="acc-note">${esc(w.closed ? t('editor.foot.reopenNote') : t('editor.foot.closeNote'))}</p>`;
}

function renderEditor(id) {
  const w = widgetById(id);
  if (!w) return renderWidgetMissing(id);
  const open = getOpenSections(id);
  return `<div class="page editor">
    <header class="page-head editor-head">
      <div class="page-head-text">
        <div class="breadcrumb"><span>${esc(t('editor.crumb'))}</span><span class="bc-sep" aria-hidden="true">/</span><span class="bc-cur" id="editorCrumb">${esc(displayName(w))}</span></div>
        <div class="editor-title-row">
          <input class="title-input" id="editorTitleInput" type="text" maxlength="64" spellcheck="false" autocomplete="off" value="${esc(w.name || '')}" placeholder="${esc(derivedName(w))}" aria-label="${esc(t('editor.nameLabel'))}">
          <div class="editor-chips" id="editorChips">${editorChipsHtml(w)}</div>
        </div>
      </div>
      <div class="page-actions">
        <button type="button" class="btn btn-secondary" data-action="widget-fit">${icon('fullscreen')}${esc(t('editor.fitHeight'))}</button>
        <button type="button" class="btn btn-primary" data-action="widget-front">${icon('pin')}${esc(t('editor.bringFront'))}</button>
      </div>
    </header>
    <div class="editor-grid">
      <section class="panel editor-stage" aria-label="${esc(t('plancia.stage'))}">
        <div class="stage-toolbar">
          <div class="layout-strip" role="radiogroup" aria-label="${esc(t('editor.layoutsLabel'))}">
            ${LAYOUTS.map((l) => `<button type="button" class="layout-key" role="radio" aria-checked="${w.layout === l.value}" tabindex="${w.layout === l.value ? '0' : '-1'}" data-action="editor-layout" data-value="${l.value}" aria-label="${esc(l.name[langIndex()])}">${layoutPictogram(l.value)}<span class="layout-name">${esc(l.name[langIndex()])}</span></button>`).join('')}
          </div>
          <div class="stage-tools">
            ${segHtml({ name: 'editor-theme', label: t('editor.themeLabel'), options: THEME_OPTIONS.map((o) => ({ value: o.value, label: themeSegLabel(o.value) })), value: w.theme, cls: 'theme-seg', compact: true })}
            ${segHtml({ name: 'editor-fit', label: t('editor.fitLabel'), options: [{ value: 'fit', label: t('editor.fitOption') }, { value: '100', label: t('editor.fit100') }], value: state.editorFit ? 'fit' : '100', cls: 'fit-seg', compact: true })}
          </div>
        </div>
        <div class="pozzetto" id="stagePozzetto">
          <span class="tick tl" aria-hidden="true"></span><span class="tick tr" aria-hidden="true"></span><span class="tick bl" aria-hidden="true"></span><span class="tick br" aria-hidden="true"></span>
          <div class="bench-tag" id="stageTag"></div>
          <div class="pozzetto-scroll" id="stageScroll">
            <div class="stage-fitbox" id="stageFitbox"><div class="stage-widget" id="stageWidget" aria-hidden="true"></div></div>
          </div>
          <div class="pozzetto-mask" aria-hidden="true"></div>
        </div>
        <p class="sr-only" id="stageSr"></p>
        <div class="stage-foot">
          <span class="stage-meta" id="stageMeta">${esc(stageMetaFromConfig(w))}</span>
          <span class="stage-meta-right"><span class="stage-zoom" id="stageZoom">${state.editorFit ? t('editor.fitOption') : '1:1'}</span></span>
        </div>
      </section>
      <aside class="editor-side">
        <div class="inspector" id="inspector" aria-label="${esc(t('editor.properties'))}">
          <div class="inspector-head" id="inspectorHead">
            <div class="inspector-title"><span>${esc(t('editor.properties'))}</span><span class="dot-sep" aria-hidden="true">·</span>${widgetSaveStateHtml(id)}</div>
          </div>
          <div class="accordion" id="accordion">${accordionHtml(w, open)}</div>
          <div class="inspector-foot" id="editorFoot" data-closed="${!!w.closed}">${editorFootHtml(w)}</div>
        </div>
      </aside>
    </div>
  </div>`;
}

/* ---- Aggiornamenti UI editor ---- */
function updateEditorChrome(w, { layoutChanged = false } = {}) {
  if (!w) return;
  const chips = $('#editorChips');
  if (chips) chips.innerHTML = editorChipsHtml(w);
  const crumb = $('#editorCrumb');
  if (crumb) setText(crumb, displayName(w));
  const meta = $('#stageMeta');
  if (meta) setText(meta, stageMetaFromConfig(w));
  // Layout strip
  $$('.layout-key').forEach((b) => {
    const on = b.dataset.value === w.layout;
    b.setAttribute('aria-checked', String(on));
    b.tabIndex = on ? 0 : -1;
  });
  // Tema (entrambi i segmented)
  $$('.seg[data-seg="editor-theme"]').forEach((seg) => syncSeg(seg, w.theme));
  const fitSeg = $('.seg[data-seg="editor-fit"]');
  if (fitSeg) syncSeg(fitSeg, state.editorFit ? 'fit' : '100');
  // Titolo / nome
  const ti = $('#editorTitleInput');
  if (ti) {
    if (document.activeElement !== ti && ti.value !== (w.name || '')) ti.value = w.name || '';
    ti.placeholder = derivedName(w);
  }
  const nameInput = $('#edName');
  if (nameInput) {
    if (document.activeElement !== nameInput && nameInput.value !== (w.name || '')) nameInput.value = w.name || '';
    nameInput.placeholder = derivedName(w);
  }
  // Footer solo se cambia lo stato chiuso
  const foot = $('#editorFoot');
  if (foot && foot.dataset.closed !== String(!!w.closed)) {
    foot.dataset.closed = String(!!w.closed);
    foot.innerHTML = editorFootHtml(w);
  }
  // Topbar / rotaia
  if (state.route.name === 'widget' && state.route.id === w.id) {
    const label = displayName(w) || t('nav.widget');
    setText($('#topPage'), label);
    document.title = `${label} · ${APP_TITLE}`;
    updateRailTargets();
  }
  if (layoutChanged) {
    refreshElementsList(null, null);
    const sw = $('#edGraphW');
    if (sw) { /* nulla */ }
  }
}

function applyEditorPreviewConfig(w, { crossfade = false, layoutChanged = false } = {}) {
  const el = $('#stageWidget');
  if (!el || !w) return;
  const view = state.editorStageView;
  if (view && state.editorStageId === w.id) {
    try {
      view.setConfig(clone(w));
    } catch (err) {
      console.warn('setConfig', err);
      remountStageView();
      return;
    }
    applyCornerToView(view, w);
    if (crossfade || layoutChanged) {
      const poz = $('#stagePozzetto');
      if (poz) {
        poz.classList.add('is-swapping');
        setTimeout(() => { try { poz.classList.remove('is-swapping'); } catch { /* */ } }, 180);
      }
    }
    scheduleStageRelayout();
    setTimeout(scheduleStageRelayout, 90);
  } else {
    remountStageView();
  }
}

function updateColorRow(key) {
  const w = currentEditorWidget();
  if (!w) return;
  const row = $(`[data-color-row="${key}"]`);
  if (!row) return;
  const raw = w.colors && w.colors[key] ? String(w.colors[key]) : 'auto';
  const isAuto = !raw || raw === 'auto';
  const sw = isAuto ? metricColor(METRIC_DEFAULT_KEY[key] || 'cpu') : raw;
  const name = (ELEMENT_META[key]?.name || [key, key])[langIndex()];
  const dot = row.querySelector('.color-dot');
  if (dot) dot.style.setProperty('--dot', sw);
  const btn = row.querySelector('.color-btn');
  if (btn) {
    btn.classList.toggle('is-auto', isAuto);
    btn.setAttribute('aria-label', t('editor.colorBtn', { name, value: isAuto ? t('editor.colorAuto') : raw.toUpperCase() }));
  }
  const swEl = row.querySelector('.color-swatch');
  if (swEl) swEl.style.setProperty('--sw', sw);
  const txt = row.querySelector('.color-text');
  if (txt) {
    txt.classList.toggle('is-auto', isAuto);
    txt.classList.toggle('is-hex', !isAuto);
    setText(txt, isAuto ? t('editor.colorAuto') : raw.toUpperCase());
  }
}

function elementsAnnounce(kind, key, pos, total) {
  const name = (ELEMENT_META[key]?.name || [key, key])[langIndex()];
  let msg = '';
  if (kind === 'move') msg = t('editor.el.moved', { name, pos, total });
  else if (kind === 'show') msg = t('editor.el.nowVisible', { name });
  else if (kind === 'hide') msg = t('editor.el.nowHidden', { name });
  else if (kind === 'reset') msg = t('editor.el.orderReset');
  if (!msg) return;
  setTimeout(() => { const live = $('#elsLive'); if (live) live.textContent = msg; }, 30);
}
function refreshElementsList(focusKey = null, focusHint = null, opts = {}) {
  const w = currentEditorWidget();
  const host = $('#elementsBody');
  if (!w || !host) return;
  host.innerHTML = elementsBodyHtml(w);
  // aggiorna hint nell'header della sezione
  const acc = host.closest('.acc-item');
  const hint = acc?.querySelector('.acc-hint');
  if (hint) hint.textContent = `${elementsOf(w).length}/${ELEMENT_KEYS.length}`;
  if (opts.announce) {
    if (opts.announce.kind === 'reset') elementsAnnounce('reset');
    else elementsAnnounce(opts.announce.kind, opts.announce.key, opts.announce.pos, opts.announce.total);
  }
  if (focusKey) {
    requestAnimationFrame(() => {
      let target = null;
      if (focusHint === 'up' || focusHint === 'down') {
        const dir = focusHint === 'up' ? '-1' : '1';
        target = host.querySelector(`[data-action="el-move"][data-el="${cssEscape(focusKey)}"][data-dir="${dir}"]:not(:disabled)`)
          || host.querySelector(`[data-action="el-move"][data-el="${cssEscape(focusKey)}"]:not(:disabled)`);
      }
      if (!target) target = host.querySelector(`[data-action="el-toggle"][data-el="${cssEscape(focusKey)}"]`);
      if (target) { try { target.focus({ preventScroll: true }); } catch { /* */ } }
    });
  }
}

function editorSetLayout(layout) {
  const w = currentEditorWidget();
  if (!w || !LAYOUTS.some((l) => l.value === layout) || w.layout === layout) return;
  if (!Array.isArray(w.order) || !w.order.length) {
    // conserva l'ordine visualizzato prima del cambio, così l'utente non perde l'ordine
    w.order = fullOrder(w);
  }
  w.layout = layout;
  queueWidgetSave(w.id);
  onEditorConfigChanged({ preview: true, crossfade: true, layoutChanged: true });
  if (state.editorFit) scheduleStageRelayout();
}

function editorToggleElement(key) {
  const w = currentEditorWidget();
  if (!w || !ELEMENT_KEYS.includes(key)) return;
  const was = elementVisible(w, key);
  if (was && elementsOf(w).length <= 1) {
    showToast(t('editor.el.atLeastOne'), { kind: 'warn', duration: 2800 });
    refreshElementsList(key, null);
    return;
  }
  const order = fullOrder(w);
  const visible = order.filter((k) => elementVisible(w, k));
  const hidden = order.filter((k) => !elementVisible(w, k));
  setElementVisible(w, key, !was);
  if (!was) {
    visible.push(key);
    const hi = hidden.indexOf(key);
    if (hi >= 0) hidden.splice(hi, 1);
  } else {
    const vi = visible.indexOf(key);
    if (vi >= 0) visible.splice(vi, 1);
    hidden.push(key);
  }
  w.order = [...visible, ...hidden];
  queueWidgetSave(w.id, { immediate: true });
  onEditorConfigChanged({ preview: true });
  refreshElementsList(key, null, { announce: { kind: was ? 'hide' : 'show', key } });
}

function editorMoveElement(key, dir, refocus = true) {
  const w = currentEditorWidget();
  if (!w) return;
  const order = fullOrder(w);
  const visible = order.filter((k) => elementVisible(w, k));
  const hidden = order.filter((k) => !elementVisible(w, k));
  const i = visible.indexOf(key);
  const j = i + dir;
  if (i < 0 || j < 0 || j >= visible.length) return;
  [visible[i], visible[j]] = [visible[j], visible[i]];
  w.order = [...visible, ...hidden];
  queueWidgetSave(w.id, { immediate: true });
  onEditorConfigChanged({ preview: true });
  refreshElementsList(refocus ? key : null, dir < 0 ? 'up' : 'down', { announce: { kind: 'move', key, pos: j + 1, total: visible.length } });
}

function editorResetOrder() {
  const w = currentEditorWidget();
  if (!w) return;
  w.order = isPanelLayout(w.layout) ? [...DEFAULT_PANEL_ORDER] : [...DEFAULT_ROW_ORDER];
  queueWidgetSave(w.id, { immediate: true });
  onEditorConfigChanged({ preview: true });
  refreshElementsList(null, null, { announce: { kind: 'reset' } });
  const btn = $('.el-reset');
  if (btn) { try { btn.focus({ preventScroll: true }); } catch { /* */ } }
}

function editorToggleBehavior(key, el) {
  const w = currentEditorWidget();
  if (!w) return;
  const allowed = ['topmost', 'keepOnDesktop', 'locked', 'clickThrough', 'softwareRender', 'showSecondary'];
  if (!allowed.includes(key)) return;
  w[key] = !w[key];
  if (el) el.setAttribute('aria-checked', String(!!w[key]));
  queueWidgetSave(w.id, { immediate: true });
  onEditorConfigChanged({ preview: true });
}

/** Aggiorna i controlli degli angoli dell'editor (etichette, slider, avviso) senza ridisegnare. */
function refreshCornerEditor() {
  const w = currentEditorWidget();
  if (!w) return;
  const btn = $('[data-action="beh-corner-global"]');
  const custom = $('#edCornerCustom');
  if (!btn || !custom) return;
  const profile = cornerProfileNow();
  const own = cornerOwnValue(w);
  const globalEff = cornerGlobalEffective();
  const row = btn.closest('.switch-row');
  const label = row ? row.querySelector('.switch-label') : null;
  const help = row ? row.querySelector('.switch-help') : null;
  if (label) setText(label, t('editor.beh.cornerGlobal', { radius: globalEff }));
  if (help) setText(help, t('editor.beh.cornerGlobalHelp', { detected: cornerDetectedShort(profile) }));
  btn.setAttribute('aria-checked', String(own === null));
  custom.hidden = own === null;
  const val = own === null ? globalEff : own;
  const big = Math.round(profile.radius);
  const small = Math.round(profile.smallRadius);
  const slider = $('#edCornerRadius');
  if (slider) {
    slider.value = String(val);
    slider.style.setProperty('--val', pctOf(val, 0, CORNER_MAX) + '%');
  }
  setText($('#edCornerRadiusVal'), `${val} px`);
  const chelp = $('#edCornerHelp');
  if (chelp) setText(chelp, t('editor.beh.cornerHelp', { big, small }));
  const warn = $('#edCornerWarn');
  if (warn) {
    const clean = own === null || isCleanCorner(val, profile);
    warn.hidden = clean;
    if (!clean) setText(warn, cornerWarnText(val, profile));
  }
}

/** Interruttore "Come il globale": spento → il widget parte dal raggio globale e
 *  diventa un override; acceso → torna a seguire il globale. */
function editorToggleCornerGlobal(el) {
  const w = currentEditorWidget();
  if (!w) return;
  const own = cornerOwnValue(w);
  const nextGlobal = own !== null;
  w.cornerRadius = nextGlobal ? null : cornerGlobalEffective();
  if (el) el.setAttribute('aria-checked', String(nextGlobal));
  refreshCornerEditor();
  queueWidgetSave(w.id, { immediate: true });
  onEditorConfigChanged({ preview: true });
}

function toggleAccordion(section) {
  const w = currentEditorWidget();
  if (!w) return;
  const open = getOpenSections(w.id);
  const item = $(`.acc-item[data-acc="${cssEscape(section)}"]`);
  if (!item) return;
  const nowOpen = !open.has(section);
  if (nowOpen) open.add(section); else open.delete(section);
  item.classList.toggle('is-open', nowOpen);
  const head = item.querySelector('.acc-head');
  if (head) head.setAttribute('aria-expanded', String(nowOpen));
  if (nowOpen) requestAnimationFrame(() => updateAllSegThumbs(item));
}

function commitEditorName(value, { fromTitle = false } = {}) {
  const w = currentEditorWidget();
  if (!w) return;
  const clean = String(value ?? '').replace(/[\u0000-\u001F\u007F]/g, '').slice(0, 64).trim();
  if (clean === (w.name || '')) {
    updateEditorChrome(w);
    return;
  }
  w.name = clean;
  queueWidgetSave(w.id, { immediate: true });
  if (fromTitle) {
    const ed = $('#edName');
    if (ed && document.activeElement !== ed) ed.value = clean;
  } else {
    const ti = $('#editorTitleInput');
    if (ti) { ti.value = clean; }
  }
  updateEditorChrome(w);
}

async function editorCloseWidget() {
  const w = currentEditorWidget();
  if (!w) return;
  const id = w.id;
  if (w.closed) {
    await reopenWidgetAction(id);
    const cur = widgetById(id);
    if (cur) { updateEditorChrome(cur); applyEditorPreviewConfig(cur, {}); }
    return;
  }
  const ok = await confirmAction({
    title: t('editor.closeTitle', { name: displayName(w) }),
    messageHtml: esc(t('editor.closeBody')),
    confirmLabel: t('editor.closeConfirm'),
    cancelLabel: t('common.cancel'),
    danger: true,
  });
  if (!ok) return;
  try {
    await invoke('close_widget', { id });
    const cur = widgetById(id);
    if (cur) cur.closed = true;
    const c2 = widgetById(id);
    if (c2) { updateEditorChrome(c2); queueMicrotask(() => updateEditorChrome(c2)); }
    showToast(t('toast.widgetClosed', { name: displayName(c2 || w) }), {
      kind: 'info',
      duration: 5000,
      action: { label: t('plancia.reopen'), onClick: () => reopenWidgetAction(id) },
    });
  } catch (err) {
    showToast(t('editor.closeError', { msg: errText(err) }), { kind: 'error' });
  }
}

function closestPresetKey(w) {
  const els = elementsOf(w).slice().sort().join(',');
  const match = PRESETS.find((p) => p.layout === w.layout && p.elements.slice().sort().join(',') === els);
  if (match) return match.key;
  const byEls = PRESETS.find((p) => p.elements.slice().sort().join(',') === els);
  return byEls ? byEls.key : 'tutto';
}

async function duplicateWidget() {
  const w = currentEditorWidget();
  if (!w) return;
  if (state.widgets.length >= MAX_WIDGETS) {
    showToast(t('add.limitReached'), { kind: 'warn' });
    return;
  }
  const old = clone(w);
  const btn = $('[data-action="widget-duplicate"]');
  if (btn) btn.disabled = true;
  let created = null;
  try {
    created = await invoke('create_widget', { presetKey: closestPresetKey(old) });
    if (!created || typeof created !== 'object') throw new Error(t('common.unknownError'));
    const copy = clone(old);
    copy.id = created.id;
    copy.name = `${displayName(old)} ${L('copia', 'copy')}`.slice(0, 64);
    copy.hasPosition = false;
    copy.offsetX = 0;
    copy.offsetY = 0;
    copy.closed = false;
    copy.aiBudgets = clone(old.aiBudgets || {});
    copy.colors = clone(old.colors || {});
    copy.order = clone(old.order || []);
    const saved = await invoke('update_widget', { config: copy });
    if (saved && typeof saved === 'object') applySavedWidget(saved.id, saved);
    pickSelected(copy.id);
    showToast(t('editor.duplicated', { name: displayName(saved || copy) }), {
      kind: 'ok',
      duration: 5000,
      action: { label: t('common.open'), onClick: () => openWidget(copy.id) },
    });
    navigate(`#/widget/${encodeURIComponent(copy.id)}`);
  } catch (err) {
    if (created && created.id) { try { await invoke('delete_widget', { id: created.id }); } catch { /* */ } }
    showToast(t('editor.duplicateError', { msg: errText(err) }), { kind: 'error' });
  } finally {
    if (btn && btn.isConnected) btn.disabled = false;
  }
}

async function fitCurrentWidgetHeight() {
  const w = currentEditorWidget();
  if (!w) return;
  const id = w.id;
  const view = state.editorStageView;
  let req = 0;
  try { req = Math.ceil(Number(view?.getRequiredHeight?.()) || 0); } catch { req = 0; }
  if (!(req > 0)) {
    showToast(t('editor.fitHeightError', { msg: t('common.unknownError') }), { kind: 'error' });
    return;
  }
  const height = clamp(req, 70, 2000);
  const prevHeight = Number(w.height) || 170;
  // Aggiornamento ottimistico: evita che l'eco di resize_widget faccia saltare l'editor.
  w.height = height;
  setWidgetSaveState(id, 'saving');
  const hEl = $('#edHeight');
  if (hEl) hEl.value = String(Math.round(height));
  editHeightError(false);
  onEditorConfigChanged({ preview: true });
  try {
    const saved = await invoke('resize_widget', { id, width: Math.round(Number(w.width) || 360), height });
    if (saved && typeof saved === 'object') applySavedWidget(id, saved);
    const cur = widgetById(id);
    if (cur && currentEditorWidget()?.id === id) {
      const el = $('#edHeight');
      if (el) el.value = String(Math.round(Number(cur.height) || height));
      editHeightError(false);
      onEditorConfigChanged({ preview: true });
    }
    setWidgetSaveState(id, 'saved');
    updateWidgetSaveIndicators();
    try { await invoke('fit_widget', { id }); } catch { /* la finestra widget può non essere aperta */ }
    showToast(t('editor.fitHeightToast'), { kind: 'ok', duration: 2400 });
  } catch (err) {
    const cur = widgetById(id);
    if (cur) cur.height = prevHeight;
    setWidgetSaveState(id, 'error');
    if (hEl) hEl.value = String(Math.round(prevHeight));
    onEditorConfigChanged({ preview: true });
    showToast(t('editor.fitHeightError', { msg: errText(err) }), { kind: 'error' });
  }
}
function editHeightError(show) {
  const el = $('#edHeightErr'); const input = $('#edHeight');
  if (el) el.hidden = !show;
  if (input) { input.classList.toggle('is-invalid', !!show); if (show) input.setAttribute('aria-invalid', 'true'); else input.removeAttribute('aria-invalid'); }
}
function editWidthError(show) {
  const el = $('#edWidthErr'); const input = $('#edWidth');
  if (el) el.hidden = !show;
  if (input) { input.classList.toggle('is-invalid', !!show); if (show) input.setAttribute('aria-invalid', 'true'); else input.removeAttribute('aria-invalid'); }
}
function updateWidgetSaveIndicators() {
  const w = currentEditorWidget();
  if (w) renderWidgetSaveIndicator(w.id);
}
function renderWidgetSaveIndicator(id) {
  const status = state.widgetSave.get(id) || 'saved';
  $$(`[data-widget-save-id="${cssEscape(id)}"]`).forEach((el) => renderSaveState(el, status));
}

function initEditor() {
  const w = currentEditorWidget();
  if (!w) return;
  const id = w.id;
  initSegThumbs();

  // --- Segmented
  bindSeg('editor-theme', (value) => {
    const cur = currentEditorWidget();
    if (!cur || !['system', 'dark', 'light'].includes(value)) return;
    cur.theme = value;
    $$('.seg[data-seg="editor-theme"]').forEach((s) => syncSeg(s, value));
    queueWidgetSave(cur.id);
    onEditorConfigChanged({ preview: true, crossfade: true });
  });
  bindSeg('editor-fit', (value) => {
    state.editorFit = value === 'fit';
    const seg = $('.seg[data-seg="editor-fit"]');
    if (seg) syncSeg(seg, state.editorFit ? 'fit' : '100');
    relayoutStage();
  });
  bindSeg('editor-graphstyle', (value) => {
    const cur = currentEditorWidget();
    if (!cur || !GRAPH_STYLES.some((g) => g.value === value)) return;
    cur.graphStyle = value;
    const seg = $('.seg[data-seg="editor-graphstyle"]');
    if (seg) syncSeg(seg, value);
    queueWidgetSave(cur.id);
    onEditorConfigChanged({ preview: true });
  });

  // --- Nome: titolo e campo Composizione
  const titleInput = $('#editorTitleInput');
  const nameInput = $('#edName');
  let skipTitleBlur = false;
  if (titleInput) {
    titleInput.addEventListener('input', () => {
      const cur = currentEditorWidget();
      if (!cur) return;
      cur.name = titleInput.value.slice(0, 64);
      if (nameInput) nameInput.value = cur.name;
      const crumb = $('#editorCrumb'); if (crumb) setText(crumb, displayName(cur));
      setText($('#topPage'), displayName(cur) || t('nav.widget'));
      document.title = `${displayName(cur) || t('nav.widget')} · ${APP_TITLE}`;
      queueWidgetSave(cur.id);
    });
    titleInput.addEventListener('keydown', (e) => {
      if (e.key === 'Enter') { e.preventDefault(); titleInput.blur(); }
      else if (e.key === 'Escape') { e.preventDefault(); skipTitleBlur = true; titleInput.value = currentEditorWidget()?.name || ''; updateEditorChrome(currentEditorWidget()); titleInput.blur(); }
    });
    titleInput.addEventListener('blur', () => {
      if (skipTitleBlur) { skipTitleBlur = false; return; }
      commitEditorName(titleInput.value, { fromTitle: true });
    });
  }
  if (nameInput) {
    nameInput.addEventListener('input', () => {
      const cur = currentEditorWidget();
      if (!cur) return;
      cur.name = nameInput.value.slice(0, 64);
      const ti = $('#editorTitleInput');
      if (ti && document.activeElement !== ti) ti.value = cur.name;
      const crumb = $('#editorCrumb'); if (crumb) setText(crumb, displayName(cur));
      setText($('#topPage'), displayName(cur) || t('nav.widget'));
      document.title = `${displayName(cur) || t('nav.widget')} · ${APP_TITLE}`;
      queueWidgetSave(cur.id);
    });
    nameInput.addEventListener('blur', () => {
      const cur = currentEditorWidget();
      if (!cur) return;
      const clean = nameInput.value.replace(/[\u0000-\u001F\u007F]/g, '').slice(0, 64).trim();
      nameInput.value = clean;
      commitEditorName(clean, { fromTitle: false });
    });
    nameInput.addEventListener('keydown', (e) => {
      if (e.key === 'Enter') { e.preventDefault(); nameInput.blur(); }
      else if (e.key === 'Escape') { e.preventDefault(); nameInput.value = currentEditorWidget()?.name || ''; nameInput.blur(); }
    });
  }

  // --- Composizione: materiale, opacità
  const backdropSel = $('#edBackdrop');
  if (backdropSel) {
    backdropSel.addEventListener('change', () => {
      const cur = currentEditorWidget();
      if (!cur) return;
      cur.backdrop = backdropSel.value;
      queueWidgetSave(cur.id, { immediate: true });
      onEditorConfigChanged({ preview: true });
    });
  }
  const opacitySlider = $('#edOpacity');
  if (opacitySlider) {
    opacitySlider.addEventListener('input', () => {
      const cur = currentEditorWidget();
      if (!cur) return;
      const pct = clamp(Number(opacitySlider.value) || 0, 0, 100);
      cur.panelOpacity = pct / 100;
      opacitySlider.style.setProperty('--val', pct + '%');
      setText($('#edOpacityVal'), `${Math.round(pct)}%`);
      queueWidgetSave(cur.id);
      onEditorConfigChanged({ preview: true });
    });
  }

  // --- Grafici
  const graphSec = $('#edGraphSeconds');
  if (graphSec) {
    graphSec.addEventListener('change', () => {
      const cur = currentEditorWidget();
      if (!cur) return;
      const v = Number(graphSec.value);
      if (!GRAPH_SECONDS_OPTIONS.includes(v)) return;
      cur.graphSeconds = v;
      queueWidgetSave(cur.id, { immediate: true });
      onEditorConfigChanged({ preview: true });
    });
  }
  const intervalSel = $('#edInterval');
  if (intervalSel) {
    intervalSel.addEventListener('change', () => {
      const cur = currentEditorWidget();
      if (!cur) return;
      const v = Number(intervalSel.value);
      if (!GRAPH_INTERVAL_OPTIONS.includes(v)) return;
      cur.intervalSeconds = v;
      queueWidgetSave(cur.id, { immediate: true });
      onEditorConfigChanged({ preview: true });
    });
  }
  const bindScaleSlider = (inputId, cfgKey, min, max, apply) => {
    const input = $('#' + inputId);
    if (!input) return;
    input.addEventListener('input', () => {
      const cur = currentEditorWidget();
      if (!cur) return;
      const v = clamp(Number(input.value), min, max);
      cur[cfgKey] = Math.round(v * 100) / 100;
      input.style.setProperty('--val', pctOf(v, min, max) + '%');
      setText($('#' + inputId + 'Val'), fmtScale(v));
      queueWidgetSave(cur.id);
      if (apply) apply(cur);
      onEditorConfigChanged({ preview: true });
    });
  };
  bindScaleSlider('edGraphW', 'graphWidthScale', 0.3, 4);
  bindScaleSlider('edGraphH', 'graphHeightScale', 0.4, 3);
  bindScaleSlider('edUiScale', 'uiScale', 0.5, 2.5);
  bindScaleSlider('edTextScale', 'textScale', 0.6, 2.2);
  bindScaleSlider('edRowScale', 'rowScale', 0.6, 3);

  // --- Angoli del widget: slider attivo solo con override (interruttore "Come il globale").
  const cornerSlider = $('#edCornerRadius');
  if (cornerSlider) {
    cornerSlider.addEventListener('input', () => {
      const cur = currentEditorWidget();
      if (!cur) return;
      const v = Math.round(clamp(Number(cornerSlider.value), 0, CORNER_MAX));
      cur.cornerRadius = v;
      refreshCornerEditor();
      queueWidgetSave(cur.id);
      onEditorConfigChanged({ preview: true });
    });
  }

  // --- Dimensioni: width/height con validazione inline
  const bindDim = (inputId, cfgKey, min, max, showErr) => {
    const input = $('#' + inputId);
    if (!input) return;
    const validate = () => {
      const v = Number(input.value);
      const ok = Number.isFinite(v) && v >= min && v <= max;
      showErr(!ok);
      return { ok, v };
    };
    input.addEventListener('input', () => {
      const { ok, v } = validate();
      if (!ok) return;
      const cur = currentEditorWidget();
      if (!cur) return;
      const rounded = Math.round(v);
      if (cur[cfgKey] === rounded) return;
      cur[cfgKey] = rounded;
      queueWidgetSave(cur.id);
      onEditorConfigChanged({ preview: true });
    });
    input.addEventListener('blur', () => {
      let v = Number(input.value);
      const cur = currentEditorWidget();
      if (!cur) return;
      if (!Number.isFinite(v)) v = cfgKey === 'width' ? 360 : 170;
      v = Math.round(clamp(v, min, max));
      input.value = String(v);
      showErr(false);
      if (cur[cfgKey] !== v) {
        cur[cfgKey] = v;
        queueWidgetSave(cur.id, { immediate: true });
        onEditorConfigChanged({ preview: true });
      }
    });
    input.addEventListener('keydown', (e) => { if (e.key === 'Enter') { e.preventDefault(); input.blur(); } });
  };
  bindDim('edWidth', 'width', 140, 4000, editWidthError);
  bindDim('edHeight', 'height', 70, 2000, editHeightError);

  // --- Mount stage
  mountEditorStage(w);
  addCleanup(() => {
    destroyEditorStageView();
    detachStageObservers();
    cleanupDragClasses();
  });
  requestAnimationFrame(() => { relayoutStage(); updateAllSegThumbs(); });
  setTimeout(() => { scheduleStageRelayout(); renderWidgetSaveIndicator(id); }, 60);
  renderWidgetSaveIndicator(id);
  updateStageSummary();
}

/* Drag & drop semplice per l'elenco elementi (delegato, attivo solo se #elListVisible esiste) */
let dragKey = null;
function cleanupDragClasses() {
  $$('.el-row').forEach((r) => r.classList.remove('is-dragging', 'drop-before', 'drop-after'));
}
function onElDragStart(e) {
  const row = e.target.closest ? e.target.closest('[data-el-row]') : null;
  if (!row || row.dataset.elGroup !== 'visible') return;
  dragKey = row.dataset.elRow;
  try {
    e.dataTransfer.effectAllowed = 'move';
    e.dataTransfer.setData('text/plain', dragKey);
  } catch { /* */ }
  row.classList.add('is-dragging');
}
function onElDragOver(e) {
  if (!dragKey) return;
  const list = $('#elListVisible');
  if (!list || !e.target.closest || !e.target.closest('#elListVisible')) return;
  const row = e.target.closest('[data-el-row]');
  e.preventDefault();
  try { e.dataTransfer.dropEffect = 'move'; } catch { /* */ }
  $$('.el-row', list).forEach((r) => r.classList.remove('drop-before', 'drop-after'));
  if (row && row.dataset.elRow !== dragKey) {
    const rect = row.getBoundingClientRect();
    const before = e.clientY < rect.top + rect.height / 2;
    row.classList.add(before ? 'drop-before' : 'drop-after');
  }
}
function onElDrop(e) {
  if (!dragKey) return;
  const list = $('#elListVisible');
  if (!list || !e.target.closest || !e.target.closest('#elListVisible')) return;
  e.preventDefault();
  const row = e.target.closest('[data-el-row]');
  let target = null;
  let before = false;
  if (row && row.dataset.elRow !== dragKey) {
    target = row.dataset.elRow;
    before = row.classList.contains('drop-before') || (!row.classList.contains('drop-after') && (() => { const r = row.getBoundingClientRect(); return e.clientY < r.top + r.height / 2; })());
  }
  const key = dragKey;
  dragKey = null;
  cleanupDragClasses();
  const w = currentEditorWidget();
  if (!w) return;
  const order = fullOrder(w);
  const visible = order.filter((k) => elementVisible(w, k));
  const hidden = order.filter((k) => !elementVisible(w, k));
  const from = visible.indexOf(key);
  if (from < 0) return;
  visible.splice(from, 1);
  let insertAt = visible.length;
  if (target) {
    const ti = visible.indexOf(target);
    if (ti >= 0) insertAt = ti + (before ? 0 : 1);
  }
  if (insertAt === from && target === null) return;
  const beforeOrder = order.join(',');
  visible.splice(clamp(insertAt, 0, visible.length), 0, key);
  const nextOrder = [...visible, ...hidden];
  if (nextOrder.join(',') === beforeOrder) { refreshElementsList(key, null); return; }
  w.order = nextOrder;
  queueWidgetSave(w.id, { immediate: true });
  onEditorConfigChanged({ preview: true });
  refreshElementsList(key, null, { announce: { kind: 'move', key, pos: visible.indexOf(key) + 1, total: visible.length } });
}
function onElDragEnd() {
  dragKey = null;
  cleanupDragClasses();
}

/* ============================================================================
 * 19. Aggiungi widget
 * ========================================================================== */
Object.assign(STR, {
  'add.title': ['Aggiungi widget', 'Add widget'],
  'add.subtitle': ['Moduli pronti all’uso: scegli un preset, poi regola layout, elementi e colori nell’editor.', 'Ready-made modules: pick a preset, then tune layout, elements and colours in the editor.'],
  'add.filterLabel': ['Filtra i moduli', 'Filter modules'],
  'add.count': ['{shown} di {total} moduli', '{shown} of {total} modules'],
  'add.countOne': ['{shown} di {total} modulo', '{shown} of {total} module'],
  'add.create': ['Crea', 'Create'],
  'add.creating': ['Creazione…', 'Creating…'],
  'add.created': ['Creato', 'Created'],
  'add.limitReached': ['Limite widget raggiunto', 'Widget limit reached'],
  'add.limitNote': ['Hai raggiunto il limite di 32 widget: chiudine o eliminali per crearne altri.', 'You reached the 32-widget limit: close or remove some to create more.'],
  'add.error': ['Creazione non riuscita: {msg}', 'Creation failed: {msg}'],
  'add.toastCreated': ['Widget “{name}” creato.', 'Widget “{name}” created.'],
  'add.emptyTitle': ['Nessun modulo in questa categoria', 'No modules in this category'],
  'add.emptyBody': ['Prova un altro filtro oppure mostra tutti i preset disponibili.', 'Try another filter or show all available presets.'],
  'add.showAll': ['Mostra tutti', 'Show all'],
});

function addCountText(shown, total) {
  return t(total === 1 ? 'add.countOne' : 'add.count', { shown, total });
}
function addVisiblePresets() {
  if (state.addFilter === 'all') return PRESETS;
  return PRESETS.filter((p) => p.group === state.addFilter);
}
function presetCardHtml(p, widgetsCount) {
  const atLimit = widgetsCount >= MAX_WIDGETS;
  const layout = layoutMono(p.layout);
  const desc = p.desc[langIndex()];
  return `<article class="preset-card" data-preset-card="${esc(p.key)}">
    <div class="preset-preview" aria-hidden="true">
      <span class="mini-stage-label">${esc(layout)}</span>
      <div class="mini-viewport"><div class="mini-widget" data-mini="${esc(p.key)}"></div></div>
      <div class="mini-mask"></div>
    </div>
    <div class="preset-body">
      <h2 class="preset-title">${esc(p.label)}</h2>
      <p class="preset-desc">${esc(desc)}</p>
    </div>
    <div class="preset-foot">
      <span class="chip chip-mono">${esc(layout)}</span>
      <button type="button" class="btn ${p.recommended ? 'btn-primary' : 'btn-secondary'} btn-sm" data-action="create-preset" data-preset="${esc(p.key)}"${atLimit ? ' disabled' : ''}>${icon('add')}<span>${esc(t('add.create'))}</span></button>
    </div>
    <div class="preset-err" data-preset-err="${esc(p.key)}" hidden></div>
  </article>`;
}
function addGridHtml() {
  const list = addVisiblePresets();
  if (!list.length) {
    return `<div class="add-empty"><div class="empty">
      <span class="ic" aria-hidden="true">${ICONS.grid}</span>
      <div class="empty-title">${esc(t('add.emptyTitle'))}</div>
      <p class="empty-body">${esc(t('add.emptyBody'))}</p>
      <div class="empty-actions"><button type="button" class="btn btn-primary" data-action="add-show-all">${esc(t('add.showAll'))}</button></div>
    </div></div>`;
  }
  return list.map((p) => presetCardHtml(p, state.widgets.length)).join('');
}
function renderAggiungi() {
  const shown = addVisiblePresets().length;
  const total = PRESETS.length;
  const atLimit = state.widgets.length >= MAX_WIDGETS;
  return `<div class="page add-page">
    <header class="page-head">
      <div class="page-head-text">
        <h1 class="page-title">${esc(t('add.title'))}</h1>
        <p class="page-sub">${esc(t('add.subtitle'))}</p>
      </div>
    </header>
    <div class="add-toolbar">
      ${segHtml({ name: 'add-filter', label: t('add.filterLabel'), options: ADD_FILTERS.map((f) => ({ value: f.value, label: f.name[langIndex()] })), value: state.addFilter })}
      <span class="add-count" id="addCount">${esc(addCountText(shown, total))}</span>
      <span class="chip chip-warn add-limit" id="addLimit"${atLimit ? '' : ' hidden'}>${icon('warn')}${esc(t('add.limitReached'))}</span>
    </div>
    <div class="preset-grid" id="presetGrid">${addGridHtml()}</div>
  </div>`;
}

function layoutMiniPreview(entry) {
  const { view, host, config } = entry || {};
  if (!view || !host || !host.isConnected) return;
  const vp = host.closest('.mini-viewport');
  if (!vp) return;
  const availW = Math.max(80, vp.clientWidth - 24);
  const w = Math.max(1, Number(config.width) || 360);
  const k = clamp(Math.min(0.55, availW / w), 0.2, 0.55);
  host.style.width = w + 'px';
  host.style.marginLeft = (-(w * k) / 2) + 'px';
  host.style.transform = `scale(${k})`;
  host.style.transformOrigin = 'top left';
}
function destroyAddPreviews() {
  for (const p of state.addPreviews) {
    if (p.view) { try { p.view.destroy(); } catch { /* */ } }
  }
  state.addPreviews = [];
}
function mountAddPreviews() {
  destroyAddPreviews();
  const cards = $$('[data-preset-card]');
  for (const card of cards) {
    const key = card.dataset.presetCard;
    const preset = PRESETS.find((p) => p.key === key);
    const host = card.querySelector('.mini-widget');
    if (!preset || !host) continue;
    const cfg = configForPreset(preset, state.prefs);
    const view = createPreviewView();
    if (!view) {
      host.innerHTML = `<div class="mini-missing"><span class="ic" aria-hidden="true">${ICONS.monitor}</span><span>${esc(t('preview.missingTitle'))}</span></div>`;
      state.addPreviews.push({ key, view: null, host, config: cfg });
      continue;
    }
    try {
      view.mount(host, { config: clone(cfg), ...previewData() });
    } catch (err) {
      console.warn('mini mount', err);
      host.innerHTML = `<div class="mini-missing"><span class="ic" aria-hidden="true">${ICONS.monitor}</span><span>${esc(t('preview.missingTitle'))}</span></div>`;
      try { view.destroy(); } catch { /* */ }
      state.addPreviews.push({ key, view: null, host, config: cfg });
      continue;
    }
    applyCornerToView(view, cfg);
    const entry = { key, view, host, config: cfg };
    state.addPreviews.push(entry);
  }
  requestAnimationFrame(() => {
    for (const entry of state.addPreviews) layoutMiniPreview(entry);
    requestAnimationFrame(() => { for (const entry of state.addPreviews) layoutMiniPreview(entry); });
  });
}
function relayoutAddPreviews() {
  for (const entry of state.addPreviews) layoutMiniPreview(entry);
}
function remountAddPreviews() {
  mountAddPreviews();
}
function refreshAddLimitUI() {
  const atLimit = state.widgets.length >= MAX_WIDGETS;
  const note = $('#addLimit');
  if (note) note.hidden = !atLimit;
  const busy = !!state.creatingKey;
  $$('[data-action="create-preset"]').forEach((btn) => {
    const ownBusy = btn.dataset.busy === '1';
    const created = btn.dataset.created === '1';
    btn.disabled = atLimit || created || (busy && !ownBusy);
  });
}
function renderAddGrid() {
  const grid = $('#presetGrid');
  if (!grid) return;
  destroyAddPreviews();
  grid.innerHTML = addGridHtml();
  const count = $('#addCount');
  if (count) setText(count, addCountText(addVisiblePresets().length, PRESETS.length));
  mountAddPreviews();
  refreshAddLimitUI();
}
async function createPreset(key, btn) {
  if (state.creatingKey) return;
  if (state.widgets.length >= MAX_WIDGETS) { showToast(t('add.limitNote'), { kind: 'warn' }); return; }
  const preset = PRESETS.find((p) => p.key === key);
  if (!preset || !btn) return;
  state.creatingKey = key;
  const card = btn.closest('[data-preset-card]');
  const errEl = card ? card.querySelector('.preset-err') : null;
  if (errEl) { errEl.hidden = true; errEl.textContent = ''; }
  btn.dataset.busy = '1';
  btn.disabled = true;
  btn.classList.add('is-busy');
  btn.innerHTML = `${SPINNER}<span>${esc(t('add.creating'))}</span>`;
  refreshAddLimitUI();
  try {
    const cfg = await invoke('create_widget', { presetKey: key });
    if (!cfg || typeof cfg !== 'object') throw new Error(t('common.unknownError'));
    if (!widgetById(cfg.id)) state.widgets.push(cfg);
    else applySavedWidget(cfg.id, cfg);
    state.creatingKey = null;
    pickSelected(cfg.id);
    const stamp = Date.now();
    state.addCreated.set(key, stamp);
    btn.dataset.busy = '0';
    btn.dataset.created = '1';
    btn.classList.remove('is-busy');
    btn.classList.add('is-created');
    btn.innerHTML = `${icon('check')}<span>${esc(t('add.created'))}</span>`;
    if (card) card.classList.add('is-created');
    setTimeout(() => {
      if (state.addCreated.get(key) === stamp) state.addCreated.delete(key);
      if (!btn.isConnected) return;
      btn.dataset.created = '0';
      btn.classList.remove('is-created');
      if (card) card.classList.remove('is-created');
      btn.innerHTML = `${icon('add')}<span>${esc(t('add.create'))}</span>`;
      refreshAddLimitUI();
    }, 1300);
    refreshAddLimitUI();
    updateRailTargets();
    showToast(t('add.toastCreated', { name: displayName(cfg) }), {
      kind: 'ok',
      duration: 5000,
      action: { label: t('common.open'), onClick: () => openWidget(cfg.id) },
    });
  } catch (err) {
    state.creatingKey = null;
    btn.dataset.busy = '0';
    btn.classList.remove('is-busy');
    btn.innerHTML = `${icon('add')}<span>${esc(t('add.create'))}</span>`;
    if (errEl) {
      errEl.hidden = false;
      errEl.innerHTML = `${icon('warn')}<span>${esc(t('add.error', { msg: errText(err) }))}</span>`;
    }
    showToast(t('add.error', { msg: errText(err) }), { kind: 'error' });
    refreshAddLimitUI();
  }
}
function initAggiungi() {
  bindSeg('add-filter', (value, seg) => {
    if (!ADD_FILTERS.some((f) => f.value === value)) return;
    state.addFilter = value;
    syncSeg(seg, value);
    renderAddGrid();
  });
  mountAddPreviews();
  refreshAddLimitUI();
  initSegThumbs();
  addCleanup(() => { destroyAddPreviews(); });
  requestAnimationFrame(() => { relayoutAddPreviews(); refreshAddLimitUI(); });
}

/* ============================================================================
 * 20. Aspetto
 * ========================================================================== */
Object.assign(STR, {
  'corners.detected': ['Rilevato: {source} · raggio {radius} px (piccolo {small} px)', 'Detected: {source} · radius {radius} px (small {small} px)'],
  'corners.auto': ['Automatico ({radius} px)', 'Automatic ({radius} px)'],
  'corners.manual': ['Personalizzato', 'Custom'],
  'corners.global': ['Angoli dei widget', 'Widget corners'],
  'corners.globalHelp': ['Per tutti i widget senza override. “Automatico” segue Windhawk/Windows e si aggiorna quando cambi la stondatura; “Personalizzato” fissa il raggio del pannello.', 'For every widget without an override. “Automatic” follows Windhawk/Windows and updates when you change the rounding; “Custom” fixes the panel radius.'],
  'corners.radius': ['Raggio angoli', 'Corner radius'],
  'corners.radiusHelp': ['In pixel. Il bordo combacia col vetro a {big}, {small} o 0 px; altri valori arrotondano solo il pannello (il vetro resta al raggio DWM più vicino).', 'In pixels. The border matches the glass at {big}, {small} or 0 px; other values only round the panel (the glass stays at the nearest DWM radius).'],
  'corners.warn': ['Il bordo combacia col vetro a {big} px, {small} px o 0 px; a {value} px il pannello si arrotonda a {value} px mentre il vetro resta a {dwm} px.', 'The border matches the glass at {big} px, {small} px or 0 px; at {value} px the panel rounds to {value} px while the glass stays at {dwm} px.'],
  'corners.clean': ['Bordo allineato al vetro di Windows ({radius} px).', 'Border aligned with the Windows glass ({radius} px).'],
  'aspect.title': ['Aspetto', 'Appearance'],
  'aspect.subtitle': ['Tema, accento, materiali, angoli e scala del Hub; i valori predefiniti valgono per i nuovi widget.', 'Hub theme, accent, materials, corners and scale; defaults apply to new widgets.'],
  'aspect.theme': ['Tema', 'Theme'],
  'aspect.themeHelp': ['Aspetto del Hub. Il campione mostra lo stesso tema sul widget; ogni widget può comunque avere il proprio.', 'Hub appearance. The sample previews the same theme on the widget; each widget can still keep its own.'],
  'aspect.accent': ['Accento', 'Accent'],
  'aspect.accentHelp': ['Colore di selezione, focus e controlli. I dati usano i colori delle metriche, indipendenti dall’accento.', 'Selection, focus and control colour. Data keeps metric colours, independent from the accent.'],
  'aspect.accentDefault': ['Predefinito', 'Default'],
  'aspect.widgetBackdrop': ['Materiale predefinito dei widget', 'Default widget material'],
  'aspect.widgetBackdropHelp': ['Applicato ai nuovi widget; quelli esistenti mantengono il proprio materiale.', 'Applied to new widgets; existing ones keep their material.'],
  'aspect.opacity': ['Opacità pannello predefinita', 'Default panel opacity'],
  'aspect.opacityHelp': ['Per i nuovi widget. 30% = molto trasparente, 80% = quasi pieno.', 'For new widgets. 30% = very transparent, 80% = nearly solid.'],
  'aspect.uiScale': ['Dimensione testo interfaccia', 'Interface text size'],
  'aspect.uiScaleHelp': ['Scala i testi del Hub; i target restano di almeno 32 px. I widget mantengono la propria scala.', 'Scales Hub text; targets stay at least 32 px. Widgets keep their own scale.'],
  'aspect.motion': ['Animazioni', 'Animations'],
  'aspect.motionHelp': ['“Riduci” elimina traslazioni e scale: restano dissolvenze brevi e i dati continuano ad aggiornarsi.', '“Reduce” removes movement and scale: brief fades remain and data keeps updating.'],
  'aspect.motionFollow': ['Segui Windows', 'Follow Windows'],
  'aspect.motionReduce': ['Riduci', 'Reduce'],
  'aspect.reset': ['Ripristina aspetto', 'Reset appearance'],
  'aspect.resetHint': ['Riporta tema, accento, materiali, opacità, angoli, testo e animazioni ai valori predefiniti. Lingua e avvio non cambiano.', 'Restores theme, accent, materials, opacity, corners, text and animations to defaults. Language and startup stay as they are.'],
  'aspect.resetTitle': ['Ripristinare l’aspetto predefinito?', 'Reset appearance to defaults?'],
  'aspect.resetBody': ['Tema scuro, accento blu, materiale Acrylic sfocato, opacità 45%, angoli automatici (Windhawk/Windows), testo 100% e animazioni di sistema. Le preferenze di lingua e avvio restano invariate.', 'Dark theme, blue accent, blurred acrylic material, 45% opacity, automatic corners (Windhawk/Windows), 100% text and system animations. Language and startup preferences are unchanged.'],
  'aspect.resetConfirm': ['Ripristina', 'Reset'],
  'aspect.resetToast': ['Aspetto ripristinato.', 'Appearance reset.'],
  'aspect.sample': ['Campione', 'Sample'],
  'aspect.sampleTag': ['Campione', 'Sample'],
  'aspect.sampleNote': ['Il campione usa il widget TUTTO reale con i dati correnti; i controlli sotto verificano accento, focus e stati.', 'The sample uses the real TUTTO widget with current data; the controls below check accent, focus and states.'],
  'aspect.sampleAria': ['Componenti campione', 'Sample components'],
  'aspect.sampleBtnPrimary': ['Azione primaria', 'Primary action'],
  'aspect.sampleBtnSecondary': ['Secondaria', 'Secondary'],
  'aspect.sampleSwitch': ['Notifiche campione', 'Sample notifications'],
  'aspect.sampleSlider': ['Slider campione', 'Sample slider'],
  'aspect.sampleInput': ['Campo di testo', 'Text field'],
  'aspect.sampleInputShort': ['Campo', 'Field'],
  'aspect.sampleSegLabel': ['Segmenti campione', 'Sample segments'],
  'aspect.sampleSegA': ['Uno', 'One'],
  'aspect.sampleSegB': ['Due', 'Two'],
  'aspect.sampleSegC': ['Tre', 'Three'],
});

function accentSwatchHtml(s) {
  const selected = String(state.prefs.accent || '').toUpperCase() === s.hex;
  const nm = langIndex() === 1 ? s.en : s.it;
  return `<button type="button" class="swatch" data-action="prefs-accent" data-color="${s.hex}" style="--sw:${s.hex}" aria-label="${esc(nm)} ${s.hex}" aria-pressed="${selected}" title="${esc(nm)} ${s.hex}">${selected ? icon('check') : ''}</button>`;
}
function updateAccentUI() {
  const cur = String(state.prefs.accent || '').toUpperCase();
  $$('.accent-swatches .swatch').forEach((b) => {
    const on = b.dataset.color === cur;
    b.setAttribute('aria-pressed', String(on));
    b.innerHTML = on ? icon('check') : '';
  });
  const hex = $('#accentHex');
  if (hex) setText(hex, cur);
  const defBtn = $('[data-action="prefs-accent"].btn');
  if (defBtn) defBtn.setAttribute('aria-pressed', String(cur === '#4CC2FF'));
}
function setAccent(hex) {
  const v = String(hex || '').toUpperCase();
  if (!/^#[0-9A-F]{6}$/.test(v) || v === state.prefs.accent) return;
  state.prefs.accent = v;
  applyPrefs();
  updateAccentUI();
  savePrefs({ accent: v }, { immediate: true });
}

/* Coda preferenze (autosalvataggio) */
function savePrefs(patch, { immediate = false } = {}) {
  Object.assign(state.prefs, patch);
  applyPrefs();
  setPrefsSaveState('saving');
  prefsQueue.seq += 1;
  clearTimeout(prefsQueue.timer);
  return new Promise((resolve) => {
    prefsQueue.waiters.push(resolve);
    if (immediate) flushPrefs();
    else prefsQueue.timer = setTimeout(flushPrefs, 140);
  });
}
async function flushPrefs() {
  clearTimeout(prefsQueue.timer);
  prefsQueue.timer = null;
  const seq = prefsQueue.seq;
  const waiters = prefsQueue.waiters.splice(0);
  const payload = clone(state.prefs);
  try {
    const saved = await invoke('set_preferences', { prefs: payload });
    if (saved && typeof saved === 'object') {
      if (seq === prefsQueue.seq) {
        state.prefs = normalizePrefs({ ...state.prefs, ...saved });
        state.autostart = !!state.prefs.autostart;
        applyPrefs();
        setPrefsSaveState('saved');
        if (state.route.name === 'aspetto') updateSampleConfig();
        if (state.route.name === 'ai') refreshAiDynamic();
      }
      waiters.forEach((r) => r(saved));
    } else {
      waiters.forEach((r) => r(null));
    }
  } catch (err) {
    if (seq === prefsQueue.seq) setPrefsSaveState('error');
    showToast(t('toast.prefsError', { msg: errText(err) }), { kind: 'error' });
    waiters.forEach((r) => r(null));
  }
}

/* Campione Aspetto */
let sampleRO = null;

/* Raggio effettivo nelle anteprime (stessa regola del widget reale). */
function applyCornerToView(view, cfg) {
  const root = view && typeof view.getRoot === 'function' ? view.getRoot() : null;
  if (!root) return;
  const r = effectiveCornerRadius(cfg, state.prefs.widgetCornerRadius, state.cornerProfile);
  root.style.setProperty('--wv-radius', r + 'px');
}
function applySampleCorner() {
  applyCornerToView(state.sampleView, state.sampleConfig || null);
}
function refreshCornerPreviews() {
  const stageW = typeof activeStageWidget === 'function' ? activeStageWidget() : null;
  const stageView = typeof activeStageView === 'function' ? activeStageView() : null;
  if (stageW && stageView) applyCornerToView(stageView, stageW);
  for (const p of state.addPreviews) { if (p && p.view) applyCornerToView(p.view, p.config); }
  applySampleCorner();
}

function buildSampleConfig() {
  const preset = PRESETS.find((x) => x.key === 'tutto');
  // Il campione usa sempre il preset TUTTO (360×170, scala 1) con i dati reali correnti:
  // mostra tema, materiale e opacità in modifica senza ereditare personalizzazioni estreme
  // di un widget esistente (che resterebbero difficili da giudicare in 1:1).
  const cfg = configForPreset(preset, state.prefs);
  cfg.id = 'sample-tutto';
  cfg.name = 'TUTTO';
  cfg.theme = state.prefs.theme;
  cfg.backdrop = state.prefs.defaultBackdrop;
  cfg.panelOpacity = state.prefs.defaultPanelOpacity;
  cfg.cornerRadius = null; // il campione segue sempre il raggio globale/rilevato
  cfg.closed = false;
  cfg.width = 360;
  cfg.height = 170;
  cfg.order = [...DEFAULT_ROW_ORDER];
  return cfg;
}
function destroySampleView() {
  if (sampleRO) { try { sampleRO.disconnect(); } catch { /* */ } sampleRO = null; }
  if (state.sampleView) { try { state.sampleView.destroy(); } catch { /* */ } }
  state.sampleView = null;
}
function attachSampleObserver() {
  if (typeof ResizeObserver === 'undefined') return;
  if (sampleRO) { try { sampleRO.disconnect(); } catch { /* */ } }
  sampleRO = new ResizeObserver(() => { requestAnimationFrame(relayoutSample); });
  const poz = $('#samplePozzetto');
  if (poz) sampleRO.observe(poz);
}
function relayoutSample() {
  const view = state.sampleView;
  const host = $('#sampleWidget');
  const fitbox = $('#sampleFitbox');
  const vp = $('#sampleViewport');
  const cfg = state.sampleConfig;
  if (!view || !host || !fitbox || !vp || !cfg) return;
  let naturalH = 0;
  try { naturalH = Math.ceil(Number(view.getRequiredHeight?.()) || 0); } catch { naturalH = 0; }
  if (!Number.isFinite(naturalH) || naturalH <= 0) naturalH = Math.max(1, Number(cfg.height) || 170);
  const w = Math.max(1, Number(cfg.width) || 360);
  const availW = Math.max(40, vp.clientWidth);
  let k = Math.min(1, availW / w);
  if (!Number.isFinite(k) || k <= 0) k = 1;
  k = clamp(Math.round(k * 100) / 100, 0.2, 1);
  host.style.width = w + 'px';
  host.style.transformOrigin = 'top left';
  host.style.transform = `scale(${k})`;
  fitbox.style.width = Math.round(w * k) + 'px';
  fitbox.style.height = Math.round(naturalH * k) + 'px';
  const tag = $('#sampleTag');
  if (tag) setText(tag, `${t('aspect.sampleTag')} · TUTTO · ${k < 0.995 ? Math.round(k * 100) + '%' : '1:1'}`);
}
function mountSamplePreview() {
  destroySampleView();
  const host = $('#sampleWidget');
  if (!host) return;
  const cfg = buildSampleConfig();
  state.sampleConfig = cfg;
  host.style.width = Math.max(1, Number(cfg.width) || 360) + 'px';
  const view = createPreviewView();
  if (!view) {
    host.innerHTML = `<div class="preview-missing"><span class="ic" aria-hidden="true">${ICONS.monitor}</span><strong>${esc(t('preview.missingTitle'))}</strong><span>${esc(t('preview.missingBody'))}</span></div>`;
    const tag = $('#sampleTag'); if (tag) setText(tag, `${t('aspect.sampleTag')} · TUTTO`);
    return;
  }
  try {
    view.mount(host, { config: clone(cfg), ...previewData() });
  } catch (err) {
    console.warn('sample mount', err);
    host.innerHTML = `<div class="preview-missing"><span class="ic" aria-hidden="true">${ICONS.monitor}</span><strong>${esc(t('preview.missingTitle'))}</strong><span>${esc(t('preview.missingBody'))}</span></div>`;
    try { view.destroy(); } catch { /* */ }
    return;
  }
  state.sampleView = view;
  applySampleCorner();
  attachSampleObserver();
  requestAnimationFrame(() => { relayoutSample(); requestAnimationFrame(relayoutSample); });
  setTimeout(relayoutSample, 90);
}
function remountSamplePreview() {
  mountSamplePreview();
}
let sampleCfgRaf = 0;
function updateSampleConfig() {
  const view = state.sampleView;
  const host = $('#sampleWidget');
  if (!view || !host) { relayoutSample(); return; }
  const cfg = buildSampleConfig();
  state.sampleConfig = cfg;
  host.style.width = Math.max(1, Number(cfg.width) || 360) + 'px';
  if (sampleCfgRaf) return;
  sampleCfgRaf = requestAnimationFrame(() => {
    sampleCfgRaf = 0;
    const cur = state.sampleView;
    if (!cur || !state.sampleConfig) return;
    try { cur.setConfig(clone(state.sampleConfig)); } catch { remountSamplePreview(); return; }
    applySampleCorner();
    scheduleSampleRelayout();
  });
}
function scheduleSampleRelayout() {
  requestAnimationFrame(() => { relayoutSample(); });
  setTimeout(relayoutSample, 80);
}

function renderAspetto() {
  const p = state.prefs;
  const swatches = SWATCHES.map(accentSwatchHtml).join('');
  const backdropOpts = BACKDROPS.map((b) => ({ value: b.value, label: b.name[langIndex()] }));
  const opacityPct = Math.round(clamp(Number(p.defaultPanelOpacity ?? 0.45), 0.3, 1) * 100);
  const cornerProfile = cornerProfileNow();
  const cornerManual = normalizeGlobalCorner(p.widgetCornerRadius) >= 0;
  const cornerVal = cornerManual ? normalizeGlobalCorner(p.widgetCornerRadius) : Math.min(CORNER_MAX, Math.max(0, Math.round(cornerProfile.radius)));
  const cornerClean = !cornerManual || isCleanCorner(cornerVal, cornerProfile);
  const cornerBig = Math.round(cornerProfile.radius);
  const cornerAutoLabel = t('corners.auto', { radius: cornerBig });
  return `<div class="page aspetto">
    <header class="page-head">
      <div class="page-head-text">
        <h1 class="page-title">${esc(t('aspect.title'))}</h1>
        <p class="page-sub">${esc(t('aspect.subtitle'))}</p>
      </div>
      <div class="page-actions">${saveStateHtml()}</div>
    </header>
    <div class="aspect-grid">
      <section class="panel aspect-panel" aria-label="${esc(t('aspect.title'))}">
        <div class="setting-row">
          <div class="setting-text"><div class="setting-label">${esc(t('aspect.theme'))}</div><p class="setting-help">${esc(t('aspect.themeHelp'))}</p></div>
          <div class="setting-control">
            ${segHtml({ name: 'aspect-theme', label: t('aspect.theme'), options: [{ value: 'system', label: t('theme.system') }, { value: 'dark', label: t('theme.dark') }, { value: 'light', label: t('theme.light') }], value: p.theme })}
          </div>
        </div>
        <div class="setting-row is-stacked">
          <div class="setting-text"><div class="setting-label">${esc(t('aspect.accent'))}</div><p class="setting-help">${esc(t('aspect.accentHelp'))}</p></div>
          <div class="setting-control">
            <div class="accent-row">
              <div class="accent-swatches" role="group" aria-label="${esc(t('aspect.accent'))}">${swatches}</div>
              <div class="accent-meta">
                <span class="accent-hex mono" id="accentHex">${esc(String(p.accent || '#4CC2FF').toUpperCase())}</span>
                <button type="button" class="btn btn-ghost btn-sm" data-action="prefs-accent" data-color="#4CC2FF" aria-pressed="${String(p.accent).toUpperCase() === '#4CC2FF'}">${icon('undo')}${esc(t('aspect.accentDefault'))}</button>
              </div>
            </div>
          </div>
        </div>
        <div class="setting-row">
          <div class="setting-text"><div class="setting-label">${esc(t('aspect.widgetBackdrop'))}</div><p class="setting-help">${esc(t('aspect.widgetBackdropHelp'))}</p></div>
          <div class="setting-control wide">${selectHtml({ id: 'aspectBackdrop', value: p.defaultBackdrop, options: backdropOpts })}</div>
        </div>
        <div class="setting-row">
          <div class="setting-text"><div class="setting-label"><label for="aspectOpacity">${esc(t('aspect.opacity'))}</label></div><p class="setting-help">${esc(t('aspect.opacityHelp'))}</p></div>
          <div class="setting-control slider-ctl">
            <div class="slider-row" style="width:100%">
              <input class="slider" id="aspectOpacity" type="range" min="30" max="80" step="1" value="${opacityPct}" style="--val:${pctOf(opacityPct, 30, 80)}%" aria-label="${esc(t('aspect.opacity'))}">
              <span class="slider-val mono" id="aspectOpacityVal">${opacityPct}%</span>
            </div>
          </div>
        </div>
        <div class="setting-row">
          <div class="setting-text">
            <div class="setting-label"><label for="aspectCornerMode">${esc(t('corners.global'))}</label></div>
            <p class="setting-help">${esc(t('corners.globalHelp'))}</p>
            <p class="field-help" id="aspectCornerDetect" style="margin-top:4px">${esc(cornerDetectedText(cornerProfile))}</p>
          </div>
          <div class="setting-control wide">${selectHtml({ id: 'aspectCornerMode', value: cornerManual ? 'manual' : 'auto', options: [{ value: 'auto', label: cornerAutoLabel }, { value: 'manual', label: t('corners.manual') }] })}</div>
        </div>
        <div class="setting-row" id="aspectCornerRow"${cornerManual ? '' : ' hidden'}>
          <div class="setting-text">
            <div class="setting-label"><label for="aspectCornerRadius">${esc(t('corners.radius'))}</label></div>
            <p class="field-help" id="aspectCornerWarn"${cornerClean ? ' hidden' : ''}>${esc(cornerWarnText(cornerVal, cornerProfile))}</p>
          </div>
          <div class="setting-control slider-ctl">
            <div class="slider-row" style="width:100%">
              <input class="slider" id="aspectCornerRadius" type="range" min="0" max="${CORNER_MAX}" step="1" value="${cornerVal}" style="--val:${pctOf(cornerVal, 0, CORNER_MAX)}%" aria-label="${esc(t('corners.radius'))}">
              <span class="slider-val mono" id="aspectCornerRadiusVal">${cornerVal} px</span>
            </div>
          </div>
        </div>
        <div class="setting-row">
          <div class="setting-text"><div class="setting-label">${esc(t('aspect.uiScale'))}</div><p class="setting-help">${esc(t('aspect.uiScaleHelp'))}</p></div>
          <div class="setting-control">
            ${segHtml({ name: 'aspect-ui-scale', label: t('aspect.uiScale'), options: [0.9, 1, 1.1, 1.25].map((v) => ({ value: String(v), label: `${Math.round(v * 100)}%` })), value: String(p.uiScale) })}
          </div>
        </div>
        <div class="setting-row">
          <div class="setting-text"><div class="setting-label">${esc(t('aspect.motion'))}</div><p class="setting-help">${esc(t('aspect.motionHelp'))}</p></div>
          <div class="setting-control">
            ${segHtml({ name: 'aspect-motion', label: t('aspect.motion'), options: [{ value: 'follow', label: t('aspect.motionFollow') }, { value: 'reduce', label: t('aspect.motionReduce') }], value: p.reduceMotion ? 'reduce' : 'follow' })}
          </div>
        </div>
        <div class="aspect-actions">
          <button type="button" class="btn btn-ghost-danger" data-action="prefs-reset">${icon('undo')}${esc(t('aspect.reset'))}</button>
          <p class="field-help">${esc(t('aspect.resetHint'))}</p>
        </div>
      </section>
      <aside class="sample-panel" aria-label="${esc(t('aspect.sample'))}">
        <div class="sample-head"><h2>${esc(t('aspect.sample'))}</h2></div>
        <div class="sample-pozzetto" id="samplePozzetto">
          <span class="tick tl" aria-hidden="true"></span><span class="tick tr" aria-hidden="true"></span><span class="tick bl" aria-hidden="true"></span><span class="tick br" aria-hidden="true"></span>
          <div class="bench-tag" id="sampleTag">${esc(t('aspect.sampleTag'))} · TUTTO</div>
          <div class="sample-viewport" id="sampleViewport">
            <div class="sample-fitbox" id="sampleFitbox"><div class="sample-widget" id="sampleWidget" aria-hidden="true"></div></div>
          </div>
        </div>
        <div class="sample-controls" role="group" aria-label="${esc(t('aspect.sampleAria'))}">
          <button type="button" class="btn btn-primary btn-sm">${esc(t('aspect.sampleBtnPrimary'))}</button>
          <button type="button" class="btn btn-secondary btn-sm">${esc(t('aspect.sampleBtnSecondary'))}</button>
          <button type="button" class="switch" role="switch" aria-checked="${sampleState.switchOn}" aria-label="${esc(t('aspect.sampleSwitch'))}" id="sampleSwitch"></button>
          <input class="slider" id="sampleSlider" type="range" min="0" max="100" value="62" style="--val:62%" aria-label="${esc(t('aspect.sampleSlider'))}">
          <input class="input" id="sampleInput" type="text" placeholder="${esc(t('aspect.sampleInputShort'))}" aria-label="${esc(t('aspect.sampleInput'))}">
          ${segHtml({ name: 'aspect-sample', label: t('aspect.sampleSegLabel'), options: [{ value: 'a', label: t('aspect.sampleSegA') }, { value: 'b', label: t('aspect.sampleSegB') }, { value: 'c', label: t('aspect.sampleSegC') }], value: sampleState.seg, compact: true })}
        </div>
        <p class="sample-note">${esc(t('aspect.sampleNote'))}</p>
      </aside>
    </div>
  </div>`;
}

/** Riallinea i controlli degli angoli di Hub → Aspetto (modalità, slider, avviso, rilevato). */
function syncAspettoCorner() {
  const mode = $('#aspectCornerMode');
  const row = $('#aspectCornerRow');
  const slider = $('#aspectCornerRadius');
  const valEl = $('#aspectCornerRadiusVal');
  if (!mode || !row || !slider) return;
  const profile = cornerProfileNow();
  const big = Math.round(profile.radius);
  const manual = mode.value === 'manual';
  const manualVal = manual ? Math.round(clamp(Number(slider.value), 0, CORNER_MAX)) : Math.min(CORNER_MAX, Math.max(0, big));
  row.hidden = !manual;
  slider.disabled = !manual;
  slider.value = String(manualVal);
  slider.style.setProperty('--val', pctOf(manualVal, 0, CORNER_MAX) + '%');
  if (valEl) setText(valEl, `${manualVal} px`);
  const detect = $('#aspectCornerDetect');
  if (detect) setText(detect, cornerDetectedText(profile));
  const autoOpt = mode.querySelector('option[value="auto"]');
  if (autoOpt) setText(autoOpt, t('corners.auto', { radius: big }));
  const warn = $('#aspectCornerWarn');
  if (warn) {
    const clean = !manual || isCleanCorner(manualVal, profile);
    warn.hidden = clean;
    if (!clean) setText(warn, cornerWarnText(manualVal, profile));
  }
}

function initAspetto() {
  initSegThumbs();
  bindSeg('aspect-theme', (value, seg) => {
    if (!['system', 'dark', 'light'].includes(value)) return;
    syncSeg(seg, value);
    savePrefs({ theme: value }, { immediate: true });
    updateSampleConfig();
    requestAnimationFrame(() => { updateAllSegThumbs(); });
  });
  bindSeg('aspect-ui-scale', (value, seg) => {
    const v = Number(value);
    if (![0.9, 1, 1.1, 1.25].includes(v)) return;
    syncSeg(seg, value);
    savePrefs({ uiScale: v }, { immediate: true });
    requestAnimationFrame(() => { updateAllSegThumbs(); relayoutSample(); });
    setTimeout(() => { updateAllSegThumbs(); relayoutSample(); }, 90);
  });
  bindSeg('aspect-motion', (value, seg) => {
    syncSeg(seg, value);
    savePrefs({ reduceMotion: value === 'reduce' }, { immediate: true });
  });
  bindSeg('aspect-sample', (value, seg) => { sampleState.seg = value; syncSeg(seg, value); });

  const backdrop = $('#aspectBackdrop');
  if (backdrop) {
    backdrop.addEventListener('change', () => {
      savePrefs({ defaultBackdrop: backdrop.value }, { immediate: true });
      updateSampleConfig();
    });
  }
  const opacity = $('#aspectOpacity');
  if (opacity) {
    opacity.addEventListener('input', () => {
      const pct = clamp(Number(opacity.value) || 45, 30, 80);
      opacity.style.setProperty('--val', pctOf(pct, 30, 80) + '%');
      setText($('#aspectOpacityVal'), `${Math.round(pct)}%`);
      savePrefs({ defaultPanelOpacity: pct / 100 });
      updateSampleConfig();
    });
  }
  const cornerMode = $('#aspectCornerMode');
  const cornerSlider = $('#aspectCornerRadius');
  if (cornerMode) {
    cornerMode.addEventListener('change', () => {
      if (cornerMode.value === 'manual') {
        const current = Math.round(clamp(Number(cornerSlider ? cornerSlider.value : cornerProfileNow().radius), 0, CORNER_MAX));
        savePrefs({ widgetCornerRadius: current }, { immediate: true });
      } else {
        savePrefs({ widgetCornerRadius: -1 }, { immediate: true });
      }
      syncAspettoCorner();
      updateSampleConfig();
    });
  }
  if (cornerSlider) {
    cornerSlider.addEventListener('input', () => {
      const v = Math.round(clamp(Number(cornerSlider.value), 0, CORNER_MAX));
      savePrefs({ widgetCornerRadius: v });
      syncAspettoCorner();
      updateSampleConfig();
    });
  }
  syncAspettoCorner();
  const sw = $('#sampleSwitch');
  if (sw) {
    sw.addEventListener('click', () => {
      sampleState.switchOn = !sampleState.switchOn;
      sw.setAttribute('aria-checked', String(sampleState.switchOn));
    });
  }
  const sl = $('#sampleSlider');
  if (sl) {
    sl.addEventListener('input', () => {
      const pct = clamp(Number(sl.value) || 0, 0, 100);
      sl.style.setProperty('--val', pct + '%');
    });
  }
  mountSamplePreview();
  addCleanup(() => { destroySampleView(); });
  requestAnimationFrame(() => { relayoutSample(); setTimeout(relayoutSample, 90); });
}

async function resetAppearance() {
  const ok = await confirmAction({
    title: t('aspect.resetTitle'),
    messageHtml: esc(t('aspect.resetBody')),
    confirmLabel: t('aspect.resetConfirm'),
    cancelLabel: t('common.cancel'),
  });
  if (!ok) return;
  const saved = await savePrefs(clone(DEFAULT_APPEARANCE), { immediate: true });
  if (saved) showToast(t('aspect.resetToast'), { kind: 'ok', duration: 2600 });
  renderPage({ animate: false, keepScroll: true });
}

/* ============================================================================
 * 21. AI & provider
 * ========================================================================== */
Object.assign(STR, {
  'ai.title': ['AI & provider', 'AI & providers'],
  'ai.subtitle': ['Chiavi locali, verifica e stato delle letture. I segreti restano cifrati su questo PC.', 'Local keys, verification and reading status. Secrets stay encrypted on this PC.'],
  'ai.stripLabel': ['Stato dei provider AI', 'AI provider status'],
  'ai.stateNotConfigured': ['Non configurato', 'Not configured'],
  'ai.stateActiveAt': ['Attivo · {time}', 'Active · {time}'],
  'ai.stateError': ['Errore', 'Error'],
  'ai.stateTokenInvalid': ['Token non valido', 'Invalid token'],
  'ai.stateBalanceError': ['Saldo non letto', 'Balance not read'],
  'ai.stateWaiting': ['In attesa', 'Waiting'],
  'ai.statePartial': ['Configurazione parziale', 'Partial setup'],
  'ai.stateStale': ['Dati uso non aggiornati ({time})', 'Usage data not refreshed ({time})'],
  'ai.notConfiguredTitle': ['Nessun provider configurato.', 'No provider configured.'],
  'ai.notConfiguredBody': ['Scegli un provider, incolla la chiave e premi «Verifica e salva». Per DeepSeek servono chiave API e token di utilizzo.', 'Pick a provider, paste the key and press “Verify and save”. DeepSeek needs both the API key and the usage token.'],
  'ai.providerLabel': ['Provider', 'Provider'],
  'ai.keyDeepseek': ['Chiave API DeepSeek', 'DeepSeek API key'],
  'ai.tokenDeepseek': ['Token di utilizzo DeepSeek', 'DeepSeek usage token'],
  'ai.keyOpenai': ['Chiave amministratore OpenAI', 'OpenAI admin key'],
  'ai.keyAnthropic': ['Chiave amministratore Anthropic', 'Anthropic admin key'],
  'ai.placeholder': ['Lascia vuoto per mantenere la chiave salvata', 'Leave empty to keep the saved key'],
  'ai.statusSaved': ['Salvata', 'Saved'],
  'ai.statusMissing': ['Non salvata', 'Not saved'],
  'ai.helperKeyDeepseek': ['Serve per leggere il saldo DeepSeek: è la chiave API che inizia con «sk-» (platform.deepseek.com → API keys), non l’ID account. Lascia vuoto per mantenere la chiave salvata; per verificarla di nuovo incollala.', 'Used to read the DeepSeek balance: it is the API key starting with “sk-” (platform.deepseek.com → API keys), not the account ID. Leave empty to keep the saved key; paste it again to verify it.'],
  'ai.keyFormat': ['La chiave API DeepSeek deve iniziare con «sk-». Il valore inserito non sembra una API key: creala su platform.deepseek.com → API keys (non è l’ID account).', 'The DeepSeek API key must start with “sk-”. The entered value does not look like an API key: create one at platform.deepseek.com → API keys (it is not the account ID).'],
  'ai.helperTokenDeepseek': ['Serve per utilizzo, richieste e spesa della piattaforma. Lascia vuoto per mantenere il token salvato; per verificarlo di nuovo incollalo.', 'Used for platform usage, requests and spend. Leave empty to keep the saved token; paste it again to verify it.'],
  'ai.helperKeyOpenai': ['Chiave amministratore con permesso di lettura dei costi di fatturazione. Lascia vuoto per mantenere la chiave salvata.', 'Admin key allowed to read billing costs. Leave empty to keep the saved key.'],
  'ai.helperKeyAnthropic': ['Chiave amministratore con accesso ai report di costo. Lascia vuoto per mantenere la chiave salvata.', 'Admin key with access to cost reports. Leave empty to keep the saved key.'],
  'ai.helperOpenaiNote': ['La lettura copre la spesa del mese e della settimana (UTC).', 'Reads cover monthly and weekly spend (UTC).'],
  'ai.helperAnthropicNote': ['La lettura copre la spesa del mese e della settimana (UTC).', 'Reads cover monthly and weekly spend (UTC).'],
  'ai.warnToken': ['Credenziale di sessione del tuo account: non condividerla e non incollarla altrove. È cifrata con DPAPI sul tuo PC e puoi cancellarla in qualsiasi momento.', 'Session credential of your account: do not share it or paste it elsewhere. It is encrypted with DPAPI on your PC and you can delete it anytime.'],
  'ai.howTitle': ['Come ottenerlo', 'How to get it'],
  'ai.howStep1': ['Apri platform.deepseek.com nel browser e accedi al tuo account.', 'Open platform.deepseek.com in your browser and sign in to your account.'],
  'ai.howStep2': ['Apri gli strumenti per sviluppatori (F12), vai nella scheda Console ed esegui l’espressione qui sotto: copia il valore restituito.', 'Open developer tools (F12), go to the Console tab and run the expression below: copy the returned value.'],
  'ai.howStep3': ['Incollalo nel campo «Token di utilizzo DeepSeek» e premi «Verifica e salva».', 'Paste it into “DeepSeek usage token” and press “Verify and save”.'],
  'ai.copyExpr': ['Copia espressione', 'Copy expression'],
  'ai.exprCopied': ['Espressione copiata negli appunti (non è un segreto).', 'Expression copied to the clipboard (not a secret).'],
  'ai.exprError': ['Copia non riuscita: {msg}', 'Copy failed: {msg}'],
  'ai.exprNote': ['Copia solo l’espressione: il valore del token non viene mai copiato né mostrato dall’Hub.', 'Copy only the expression: the token value is never copied or shown by the Hub.'],
  'ai.legacyTitle': ['Chiavi dalla versione classica', 'Keys from the classic version'],
  'ai.legacyBody': ['La vecchia HWWidget ha salvato sul tuo PC delle chiavi API (DeepSeek, OpenAI, Anthropic). Importale per usare la chiave DeepSeek valida e leggere il saldo: una chiave «sk-» presente sostituisce una chiave mancante o non valida; il token di utilizzo attuale viene mantenuto.', 'The old HWWidget saved API keys (DeepSeek, OpenAI, Anthropic) on your PC. Import them to use the valid DeepSeek key and read the balance: an existing “sk-” key replaces a missing or invalid key; the current usage token is kept.'],
  'ai.legacyButton': ['Importa dalla versione classica', 'Import from the classic version'],
  'ai.legacyBusy': ['Importazione…', 'Importing…'],
  'ai.legacyImported': ['Chiavi importate dalla versione classica. Lettura dei dati AI in corso…', 'Keys imported from the classic version. Reading AI data…'],
  'ai.legacyError': ['Importazione non riuscita: {msg}', 'Import failed: {msg}'],
  'ai.verifySave': ['Verifica e salva', 'Verify and save'],
  'ai.verifying': ['Verifica in corso…', 'Verifying…'],
  'ai.saving': ['Salvataggio…', 'Saving…'],
  'ai.openExternal': ['Apri platform.deepseek.com', 'Open platform.deepseek.com'],
  'ai.openExternalError': ['Apertura del sito non riuscita: {msg}', 'Could not open the website: {msg}'],
  'ai.budgetOptional': ['Budget mensile (opzionale)', 'Monthly budget (optional)'],
  'ai.budgetZero': ['0 = non impostato.', '0 = not set.'],
  'ai.budgetAria': ['Budget mensile {provider}', '{provider} monthly budget'],
  'ai.budgetWidget': ['Il budget è per widget: viene salvato in “{name}”. 0 = non impostato.', 'Budgets are per widget: saved in “{name}”. 0 = not set.'],
  'ai.budgetNoWidget': ['Nessun widget include AI o DeepSeek: crea un widget AI per impostare un budget mensile.', 'No widget includes AI or DeepSeek: create an AI widget to set a monthly budget.'],
  'ai.budgetWidgetLink': ['Modifica widget', 'Edit widget'],
  'ai.budgetInvalid': ['Budget non valido: usa un valore tra 0 e 1.000.000.', 'Invalid budget: use a value between 0 and 1,000,000.'],
  'ai.clearSaved': ['Cancella chiavi salvate', 'Delete saved keys'],
  'ai.clearAll': ['Cancella tutte le chiavi', 'Delete all keys'],
  'ai.clearHelp': ['Rimuove tutte le chiavi salvate da questo PC (DeepSeek, OpenAI, Anthropic).', 'Removes all saved keys from this PC (DeepSeek, OpenAI, Anthropic).'],
  'ai.clearTitle': ['Cancellare tutte le chiavi salvate?', 'Delete all saved keys?'],
  'ai.clearBody': ['Verranno rimosse {n} chiavi salvate. I widget AI mostreranno “Non configurato” finché non inserisci nuove chiavi. L’operazione non è reversibile.', 'This removes {n} saved keys. AI widgets will show “Not configured” until you enter new keys. This cannot be undone.'],
  'ai.clearConfirm': ['Cancella chiavi', 'Delete keys'],
  'ai.clearedToast': ['Chiavi salvate cancellate.', 'Saved keys deleted.'],
  'ai.clearError': ['Cancellazione non riuscita: {msg}', 'Delete failed: {msg}'],
  'ai.needToken': ['Inserisci il token di utilizzo DeepSeek per verificare.', 'Enter the DeepSeek usage token to verify.'],
  'ai.needKey': ['Inserisci la chiave API DeepSeek.', 'Enter the DeepSeek API key.'],
  'ai.needAdmin': ['Inserisci la chiave amministratore per salvare.', 'Enter the admin key to save.'],
  'ai.needAny': ['Inserisci almeno un campo da salvare: le chiavi salvate restano attive.', 'Enter at least one field to save: saved keys stay active.'],
  'ai.verifiedSaved': ['Token verificato e chiavi salvate.', 'Token verified and keys saved.'],
  'ai.verifyOkSaveFail': ['Verifica riuscita, ma il salvataggio non è riuscito: {msg}', 'Verification succeeded, but saving failed: {msg}'],
  'ai.verifyFailToast': ['Verifica non riuscita: {msg}', 'Verification failed: {msg}'],
  'ai.verifyFailed': ['Verifica non riuscita.', 'Verification failed.'],
  'ai.verifyError': ['Verifica non riuscita: {msg}', 'Verification failed: {msg}'],
  'ai.saveError': ['Salvataggio non riuscito: {msg}', 'Save failed: {msg}'],
  'ai.savedToast': ['Chiavi DeepSeek salvate.', 'DeepSeek keys saved.'],
  'ai.savedToastOk': ['Chiavi salvate.', 'Keys saved.'],
  'ai.verifiedToast': ['Chiavi DeepSeek verificate e salvate.', 'DeepSeek keys verified and saved.'],
  'ai.openaiSaved': ['Chiave OpenAI salvata. La lettura dei costi parte al prossimo aggiornamento.', 'OpenAI key saved. Cost reading starts at the next refresh.'],
  'ai.anthropicSaved': ['Chiave Anthropic salvata. La lettura dei costi parte al prossimo aggiornamento.', 'Anthropic key saved. Cost reading starts at the next refresh.'],
  'ai.noChanges': ['Nessuna modifica: la chiave salvata resta attiva. Incollala di nuovo per sostituirla.', 'No changes: the saved key stays active. Paste it again to replace it.'],
  'ai.noKeys': ['Nessuna chiave salvata.', 'No saved keys.'],
  'ai.readingTitle': ['Stato lettura', 'Reading status'],
  'ai.lastRead': ['Ultima lettura', 'Last read'],
  'ai.nextRead': ['Prossimo aggiornamento', 'Next refresh'],
  'ai.interval': ['Intervallo', 'Interval'],
  'ai.never': ['Mai', 'Never'],
  'ai.inProgress': ['In corso…', 'In progress…'],
  'ai.soon': ['A breve', 'Shortly'],
  'ai.refreshNow': ['Aggiorna ora', 'Refresh now'],
  'ai.refreshing': ['Aggiornamento…', 'Refreshing…'],
  'ai.refreshError': ['Aggiornamento non avviato: {msg}', 'Refresh not started: {msg}'],
  'ai.refreshHelp': ['L’intervallo si imposta anche in Impostazioni → Generale.', 'The interval can also be set in Settings → General.'],
  'ai.noKeysHint': ['Configura almeno un provider per avviare le letture.', 'Configure at least one provider to start readings.'],
  'ai.privacyTitle': ['Privacy e sicurezza', 'Privacy and security'],
  'ai.privacyBody': ['Le chiavi sono cifrate con DPAPI e legate al tuo account Windows: restano su questo PC e non vengono mai mostrate nell’interfaccia.', 'Keys are encrypted with DPAPI and bound to your Windows account: they stay on this PC and are never shown in the interface.'],
  'ai.privacyNoBackup': ['Nessun backup: se cambi profilo Windows o reinstalli il sistema, dovrai reinserire le chiavi.', 'No backup: if you change Windows profile or reinstall the system, you will need to enter the keys again.'],
  'ai.secretsFile': ['File segreti', 'Secrets file'],
  'ai.openFolder': ['Apri cartella', 'Open folder'],
  'ai.howTitle2': ['Come funziona', 'How it works'],
  'ai.how1Title': ['Chiavi locali', 'Local keys'],
  'ai.how1Text': ['Cifrate con DPAPI sul tuo PC; nessun segreto lascia il confine dell’app.', 'Encrypted with DPAPI on your PC; no secret leaves the app.'],
  'ai.how2Title': ['Chiamate dirette', 'Direct calls'],
  'ai.how2Text': ['Le letture contattano solo i provider che configuri: DeepSeek, OpenAI, Anthropic.', 'Readings only contact the providers you configure: DeepSeek, OpenAI, Anthropic.'],
  'ai.how3Title': ['Nessuna telemetria', 'No telemetry'],
  'ai.how3Text': ['HWWidget non invia dati d’uso né analytics.', 'HWWidget sends no usage data or analytics.'],
  'ai.show': ['Mostra', 'Show'],
  'ai.hide': ['Nascondi', 'Hide'],
  'ai.refreshSafety': ['La lettura sta impiegando più del previsto: controlla lo stato tra poco.', 'The reading is taking longer than expected: check the status shortly.'],
});

let aiBudgetTimer = null;
let aiBudgetLastValue = '';
let aiRefreshSafety = null;

function savedKeyCount() {
  const s = state.secrets || {};
  return ['deepseekApiKey', 'deepseekUsageToken', 'openaiAdminKey', 'anthropicAdminKey'].filter((k) => !!s[k]).length;
}
function savedKeyNames() {
  const s = state.secrets || {};
  const out = [];
  if (s.deepseekApiKey) out.push(`${L('Chiave API', 'API key')} DeepSeek`);
  if (s.deepseekUsageToken) out.push(`${L('Token di utilizzo', 'Usage token')} DeepSeek`);
  if (s.openaiAdminKey) out.push(`${L('Chiave amministratore', 'Admin key')} OpenAI`);
  if (s.anthropicAdminKey) out.push(`${L('Chiave amministratore', 'Admin key')} Anthropic`);
  return out;
}
function budgetWidget() {
  const w = selectedWidget();
  if (w && (w.showAi || w.showDeepSeek)) return w;
  return state.widgets.find((x) => x.showAi || x.showDeepSeek) || null;
}

function aiStripHtml(active) {
  return ['deepseek', 'openai', 'anthropic'].map((key) => {
    const st = providerState(key);
    return `<a class="strip-cell${key === active ? ' is-active' : ''}" href="#/ai/${key}" data-level="${st.level}"${key === active ? ' aria-current="page"' : ''}>
      <span class="led" aria-hidden="true" style="--led:${st.color}"></span>
      <span class="strip-name">${esc(PROVIDER_LABELS[key])}</span>
      <span class="strip-state">${esc(st.short)}</span>
    </a>`;
  }).join('');
}
function secretFieldHtml({ key, inputId, label, saved, helperKey }) {
  return `<div class="secret-field">
    <div class="secret-head">
      <label class="field-label" for="${inputId}">${esc(label)}</label>
      <span class="secret-status${saved ? ' is-saved' : ''}" data-secret-chip="${key}"><span class="led" aria-hidden="true"></span>${esc(saved ? t('ai.statusSaved') : t('ai.statusMissing'))}</span>
    </div>
    <div class="input-group">
      <input class="input" id="${inputId}" type="password" autocomplete="off" autocapitalize="off" spellcheck="false" placeholder="${esc(t('ai.placeholder'))}" data-secret-input="${key}" aria-describedby="${inputId}Help">
      <button type="button" class="eye-btn" data-action="ai-eye" data-target="${inputId}" aria-label="${esc(t('ai.show'))}" aria-pressed="false" data-tip="${esc(t('ai.show'))}">${icon('eye')}</button>
    </div>
    <p class="field-help" id="${inputId}Help">${esc(t(helperKey))}</p>
    <div class="field-error" data-secret-err="${key}" hidden>${icon('warn')}<span></span></div>
  </div>`;
}
function budgetBlockHtml(provider) {
  const w = budgetWidget();
  const val = w && w.aiBudgets ? Number(w.aiBudgets[provider]) || 0 : 0;
  return `<div class="budget-block" id="aiBudgetBlock">
    <div class="budget-head">
      <label class="field-label" for="aiBudget">${esc(t('ai.budgetOptional'))}</label>
      ${w ? widgetSaveStateHtml(w.id) : ''}
    </div>
    <div class="budget-row">
      <span class="budget-cur" aria-hidden="true">${PROVIDER_CURRENCY[provider]}</span>
      <input class="input mono" id="aiBudget" data-budget-widget="${esc(w ? w.id : '')}" data-budget-provider="${provider}" type="number" min="0" max="1000000" step="0.01" inputmode="decimal" value="${val > 0 ? val : ''}" placeholder="0" aria-label="${esc(t('ai.budgetAria', { provider: PROVIDER_SEG_LABELS[provider] }))}"${w ? '' : ' disabled'}>
      <span class="field-help">${esc(t('ai.budgetZero'))}</span>
    </div>
    <div class="field-error" id="aiBudgetErr" hidden>${icon('warn')}<span>${esc(t('ai.budgetInvalid'))}</span></div>
    <div class="budget-widget" id="aiBudgetWidget">${budgetWidgetNoteHtml(w)}</div>
  </div>`;
}
function budgetWidgetNoteHtml(w) {
  if (!w) return `<span>${esc(t('ai.budgetNoWidget'))}</span><a class="link-btn" href="#/aggiungi">${esc(t('add.title'))}${icon('right')}</a>`;
  return `<span>${esc(t('ai.budgetWidget', { name: displayName(w) }))}</span><a class="link-btn" href="#/widget/${encodeURIComponent(w.id)}">${esc(t('ai.budgetWidgetLink'))}${icon('right')}</a>`;
}
function aiDangerHtml() {
  const n = savedKeyCount();
  return `<div class="ai-danger-zone">
    <button type="button" class="btn btn-danger btn-sm" data-action="ai-clear"${n ? '' : ' disabled'}>${icon('delete')}${esc(t('ai.clearSaved'))}</button>
    <span class="field-help">${esc(t('ai.clearHelp'))}</span>
  </div>`;
}
function aiLegacyImportHtml() {
  if (!state.legacyKeysAvailable) return '';
  return `<div class="callout callout-info legacy-import" id="aiLegacyBox">
    ${icon('key')}
    <div class="legacy-import-body">
      <div><strong>${esc(t('ai.legacyTitle'))}</strong> ${esc(t('ai.legacyBody'))}</div>
      <div><button type="button" class="btn btn-secondary btn-sm" data-action="ai-import-legacy" id="aiLegacyBtn">${icon('download')}<span class="btn-label">${esc(t('ai.legacyButton'))}</span></button></div>
    </div>
  </div>`;
}
function aiFormHtml(provider) {
  const s = state.secrets || {};
  const result = state.aiResult && state.aiResult.provider === provider ? state.aiResult : null;
  const resultHtml = result ? inlineResultInner(result.kind, result.text) : '';
  const resultClass = result ? `inline-result is-${result.kind}` : 'inline-result';
  if (provider === 'deepseek') {
    return `
      ${secretFieldHtml({ key: 'deepseekApiKey', inputId: 'secDeepseekApiKey', label: t('ai.keyDeepseek'), saved: !!s.deepseekApiKey, helperKey: 'ai.helperKeyDeepseek' })}
      ${secretFieldHtml({ key: 'deepseekUsageToken', inputId: 'secDeepseekUsageToken', label: t('ai.tokenDeepseek'), saved: !!s.deepseekUsageToken, helperKey: 'ai.helperTokenDeepseek' })}
      ${aiLegacyImportHtml()}
      <div class="callout callout-warn">${icon('warn')}<div>${esc(t('ai.warnToken'))}</div></div>
      <div class="ai-accordion" id="aiHow">
        <button type="button" class="ai-acc-head" data-action="ai-how-toggle" aria-expanded="false" aria-controls="aiHowBody"><span class="acc-title">${esc(t('ai.howTitle'))}</span>${icon('down', 'ai-acc-chevron')}</button>
        <div class="ai-acc-body" id="aiHowBody">
          <ol class="ai-steps">
            <li>${esc(t('ai.howStep1'))}</li>
            <li>${esc(t('ai.howStep2'))}</li>
            <li>${esc(t('ai.howStep3'))}</li>
          </ol>
          <div class="ai-code">
            <code id="aiExpr">JSON.parse(localStorage.userToken).value</code>
            <button type="button" class="btn btn-secondary btn-sm" data-action="ai-copy-expr">${icon('copy')}${esc(t('ai.copyExpr'))}</button>
          </div>
          <p class="acc-note" style="margin-top:8px">${esc(t('ai.exprNote'))}</p>
        </div>
      </div>
      <div class="ai-actions">
        <button type="button" class="btn btn-primary" data-action="ai-verify-save">${icon('check')}<span class="btn-label">${esc(t('ai.verifySave'))}</span></button>
        <button type="button" class="btn btn-secondary" data-action="ai-save">${esc(t('common.save'))}</button>
        <span class="spacer"></span>
        <button type="button" class="btn btn-ghost" data-action="ai-external">${esc(t('ai.openExternal'))}${icon('external')}</button>
      </div>
      <div class="${resultClass}" id="aiResult" role="status" aria-live="polite">${resultHtml}</div>
      ${budgetBlockHtml(provider)}
      ${aiDangerHtml()}`;
  }
  const isOpenai = provider === 'openai';
  return `
    ${secretFieldHtml({ key: isOpenai ? 'openaiAdminKey' : 'anthropicAdminKey', inputId: isOpenai ? 'secOpenaiAdminKey' : 'secAnthropicAdminKey', label: isOpenai ? t('ai.keyOpenai') : t('ai.keyAnthropic'), saved: !!(isOpenai ? s.openaiAdminKey : s.anthropicAdminKey), helperKey: isOpenai ? 'ai.helperKeyOpenai' : 'ai.helperKeyAnthropic' })}
    ${aiLegacyImportHtml()}
    <p class="acc-note">${esc(t(isOpenai ? 'ai.helperOpenaiNote' : 'ai.helperAnthropicNote'))}</p>
    <div class="ai-actions">
      <button type="button" class="btn btn-primary" data-action="ai-verify-save">${icon('check')}<span class="btn-label">${esc(t('ai.verifySave'))}</span></button>
      <button type="button" class="btn btn-secondary" data-action="ai-save">${esc(t('common.save'))}</button>
    </div>
    <div class="${resultClass}" id="aiResult" role="status" aria-live="polite">${resultHtml}</div>
    ${budgetBlockHtml(provider)}
    ${aiDangerHtml()}`;
}
function inlineResultInner(kind, text) {
  const ic = kind === 'ok' ? 'ok' : kind === 'error' ? 'error' : kind === 'warn' ? 'warn' : 'info';
  return `${icon(ic)}<div>${esc(text)}</div>`;
}
function aiSideHtml() {
  const interval = Number(state.prefs.aiRefreshMinutes) || 15;
  const secPath = state.paths?.secretsFile || '';
  const intOpts = AI_INTERVAL_OPTIONS.map((m) => ({ value: m, label: `${m} min` }));
  return `
    <section class="panel side-panel" aria-labelledby="aiReadingTitle">
      <div class="panel-head"><h2 class="panel-title" id="aiReadingTitle">${esc(t('ai.readingTitle'))}</h2></div>
      <div class="side-body">
        <div class="kv-list">
          <div class="kv-row"><span class="kv-k">${esc(t('ai.lastRead'))}</span><span class="kv-v" id="aiLastRead">—</span></div>
          <div class="kv-row"><span class="kv-k">${esc(t('ai.nextRead'))}</span><span class="kv-v" id="aiNextRead">—</span></div>
          <div class="kv-row"><span class="kv-k">${esc(t('ai.interval'))}</span><span class="kv-v" id="aiIntervalText">${interval} min</span></div>
        </div>
        <div class="side-actions">
          ${selectHtml({ id: 'aiInterval', value: interval, options: intOpts, attrs: `aria-label="${esc(t('ai.interval'))}"` })}
          <button type="button" class="btn btn-secondary btn-sm ai-refresh-btn" data-action="ai-refresh" id="aiRefreshBtn">${icon('refresh')}<span class="btn-label">${esc(t('ai.refreshNow'))}</span></button>
        </div>
        <div class="inline-result" id="aiStatusLine" role="status" aria-live="polite"></div>
        <p class="field-help">${esc(t('ai.refreshHelp'))}</p>
      </div>
    </section>
    <section class="panel side-panel" aria-labelledby="aiPrivacyTitle">
      <div class="panel-head"><h2 class="panel-title" id="aiPrivacyTitle">${esc(t('ai.privacyTitle'))}</h2></div>
      <div class="side-body">
        <p class="field-help">${esc(t('ai.privacyBody'))}</p>
        <div class="kv-row"><span class="kv-k">${esc(t('ai.secretsFile'))}</span></div>
        <div class="path-box"><code title="${esc(secPath)}">${esc(secPath || '—')}</code></div>
        <div class="side-actions">
          <button type="button" class="btn btn-ghost btn-sm" data-action="ai-open-dir">${icon('folderOpen')}${esc(t('ai.openFolder'))}</button>
          <button type="button" class="btn btn-danger btn-sm" data-action="ai-clear-all" style="margin-left:auto"${savedKeyCount() ? '' : ' disabled'}>${icon('delete')}${esc(t('ai.clearAll'))}</button>
        </div>
        <div class="callout callout-warn">${icon('shield')}<div>${esc(t('ai.privacyNoBackup'))}</div></div>
      </div>
    </section>
    <section class="panel side-panel" aria-labelledby="aiHowTitle2">
      <div class="panel-head"><h2 class="panel-title" id="aiHowTitle2">${esc(t('ai.howTitle2'))}</h2></div>
      <div class="side-body">
        <div class="steps3">
          <div class="step3"><span class="step3-num">01</span><div><strong>${esc(t('ai.how1Title'))}</strong> — ${esc(t('ai.how1Text'))}</div></div>
          <div class="step3"><span class="step3-num">02</span><div><strong>${esc(t('ai.how2Title'))}</strong> — ${esc(t('ai.how2Text'))}</div></div>
          <div class="step3"><span class="step3-num">03</span><div><strong>${esc(t('ai.how3Title'))}</strong> — ${esc(t('ai.how3Text'))}</div></div>
        </div>
      </div>
    </section>`;
}
function renderAiPage(provider) {
  const prov = AI_PROVIDERS.includes(provider) ? provider : 'deepseek';
  const noKeys = !AI_PROVIDERS.some(providerConfigured);
  return `<div class="page ai-page">
    <header class="page-head">
      <div class="page-head-text">
        <h1 class="page-title">${esc(t('ai.title'))}</h1>
        <p class="page-sub">${esc(t('ai.subtitle'))}</p>
      </div>
    </header>
    <div class="provider-strip" id="aiStrip" role="navigation" aria-label="${esc(t('ai.stripLabel'))}">${aiStripHtml(prov)}</div>
    <div class="ai-grid">
      <section class="panel ai-panel" aria-label="${esc(PROVIDER_SEG_LABELS[prov])}">
        ${segHtml({ name: 'ai-provider', label: t('ai.providerLabel'), options: AI_PROVIDERS.map((k) => ({ value: k, label: PROVIDER_SEG_LABELS[k] })), value: prov, cls: 'ai-provider-seg' })}
        ${noKeys ? `<div class="callout callout-info" id="aiNoKeys">${icon('info')}<div><strong>${esc(t('ai.notConfiguredTitle'))}</strong> ${esc(t('ai.notConfiguredBody'))}</div></div>` : ''}
        <div class="ai-form" id="aiForm">${aiFormHtml(prov)}</div>
      </section>
      <aside class="ai-side" aria-label="${esc(t('ai.readingTitle'))}">${aiSideHtml()}</aside>
    </div>
  </div>`;
}

/* ---- Stato dinamico pagina AI ---- */
function clearSecretErrors() {
  $$('[data-secret-err]').forEach((el) => { el.hidden = true; });
  $$('[data-secret-input]').forEach((i) => { i.classList.remove('is-invalid'); i.removeAttribute('aria-invalid'); });
}
function setSecretError(key, msg) {
  const el = $(`[data-secret-err="${cssEscape(key)}"]`);
  const input = $(`[data-secret-input="${cssEscape(key)}"]`);
  if (el) {
    el.hidden = !msg;
    const span = el.querySelector('span');
    if (span && msg) span.textContent = msg;
  }
  if (input) {
    input.classList.toggle('is-invalid', !!msg);
    if (msg) input.setAttribute('aria-invalid', 'true'); else input.removeAttribute('aria-invalid');
  }
}
function setAiResult(kind, text) {
  const provider = state.route.name === 'ai' ? (state.route.provider || 'deepseek') : null;
  if (!kind || !text) state.aiResult = null;
  else state.aiResult = { provider, kind, text };
  applyAiResultDom();
}
function applyAiResultDom() {
  const el = $('#aiResult');
  if (!el) return;
  const provider = state.route.provider || 'deepseek';
  const res = state.aiResult && state.aiResult.provider === provider ? state.aiResult : null;
  if (!res) { el.className = 'inline-result'; el.innerHTML = ''; return; }
  el.className = `inline-result is-${res.kind}`;
  el.innerHTML = inlineResultInner(res.kind, res.text);
}
function aiFieldValue(key) {
  const input = $(`[data-secret-input="${cssEscape(key)}"]`);
  return input ? String(input.value || '').trim() : '';
}
function clearAiFields() {
  $$('[data-secret-input]').forEach((i) => { i.value = ''; });
}
function syncAiButtons() {
  if (state.route.name !== 'ai') return;
  const prov = state.route.provider || 'deepseek';
  const busy = state.aiBusy;
  const verifyBtn = $('[data-action="ai-verify-save"]');
  const saveBtn = $('[data-action="ai-save"]');
  if (verifyBtn) {
    verifyBtn.disabled = busy;
    verifyBtn.classList.toggle('is-busy', busy);
    verifyBtn.setAttribute('aria-busy', String(busy));
    if (busy) {
      const label = prov === 'deepseek' ? t('ai.verifying') : t('ai.saving');
      verifyBtn.innerHTML = `${SPINNER}<span class="btn-label">${esc(label)}</span>`;
    } else {
      verifyBtn.innerHTML = `${icon('check')}<span class="btn-label">${esc(t('ai.verifySave'))}</span>`;
    }
  }
  if (saveBtn) {
    saveBtn.disabled = busy;
    if (busy && state.aiBusyKind === 'save') saveBtn.innerHTML = `${SPINNER}<span>${esc(t('ai.saving'))}</span>`;
    else saveBtn.textContent = t('common.save');
  }
  const refreshBtn = $('#aiRefreshBtn');
  if (refreshBtn) {
    refreshBtn.disabled = state.aiRefreshing;
    refreshBtn.classList.toggle('is-busy', state.aiRefreshing);
    refreshBtn.setAttribute('aria-busy', String(state.aiRefreshing));
    refreshBtn.innerHTML = state.aiRefreshing
      ? `${SPINNER}<span class="btn-label">${esc(t('ai.refreshing'))}</span>`
      : `${icon('refresh')}<span class="btn-label">${esc(t('ai.refreshNow'))}</span>`;
  }
  const legacyBtn = $('#aiLegacyBtn');
  if (legacyBtn) {
    legacyBtn.disabled = busy;
    legacyBtn.classList.toggle('is-busy', busy && state.aiBusyKind === 'import');
    if (busy && state.aiBusyKind === 'import') legacyBtn.innerHTML = `${SPINNER}<span class="btn-label">${esc(t('ai.legacyBusy'))}</span>`;
    else legacyBtn.innerHTML = `${icon('download')}<span class="btn-label">${esc(t('ai.legacyButton'))}</span>`;
  }
}
function updateAiReadingsUI() {
  if (state.route.name !== 'ai') return;
  const interval = Number(state.prefs.aiRefreshMinutes) || 15;
  const lastIso = lastReadIso();
  const lastMs = parseUtcMs(lastIso);
  setText($('#aiLastRead'), lastMs ? fmtClock(new Date(lastMs)) : t('ai.never'));
  let nextText = '—';
  if (state.aiRefreshing) nextText = t('ai.inProgress');
  else if (lastMs) {
    const target = lastMs + interval * 60000;
    if (target <= Date.now() + 1000) nextText = t('ai.soon');
    else nextText = fmtClock(new Date(target));
  } else if (!AI_PROVIDERS.some(providerConfigured)) {
    nextText = t('ai.never');
  }
  setText($('#aiNextRead'), nextText);
  setText($('#aiIntervalText'), `${interval} min`);
  const sel = $('#aiInterval');
  if (sel && document.activeElement !== sel && sel.value !== String(interval)) sel.value = String(interval);
  const statusEl = $('#aiStatusLine');
  if (statusEl) {
    const msg = String(state.ai?.status || '').trim();
    const hasKeys = AI_PROVIDERS.some(providerConfigured);
    if (msg) {
      const kind = classifyAiMessage(msg);
      statusEl.className = `inline-result ${kind === 'danger' ? 'is-error' : kind === 'warn' ? 'is-warn' : 'is-info'}`;
      statusEl.innerHTML = inlineResultInner(kind === 'danger' ? 'error' : kind === 'warn' ? 'warn' : 'info', msg);
    } else if (!hasKeys) {
      statusEl.className = 'inline-result is-info';
      statusEl.innerHTML = inlineResultInner('info', t('ai.noKeysHint'));
    } else {
      statusEl.className = 'inline-result';
      statusEl.innerHTML = '';
    }
  }
  syncAiButtons();
}
function updateAiBudgetUI() {
  if (state.route.name !== 'ai') return;
  const block = $('#aiBudgetBlock');
  if (!block) return;
  const prov = state.route.provider || 'deepseek';
  const w = budgetWidget();
  const input = $('#aiBudget');
  const wid = w ? w.id : '';
  if (!input || input.dataset.budgetWidget !== wid) {
    block.outerHTML = budgetBlockHtml(prov);
    hydrateSaveStates($('#aiBudgetBlock') || document);
    bindBudgetInput();
    return;
  }
  const val = w && w.aiBudgets ? Number(w.aiBudgets[prov]) || 0 : 0;
  if (document.activeElement !== input) input.value = val > 0 ? String(val) : '';
  input.disabled = !w;
  const note = $('#aiBudgetWidget');
  if (note) note.innerHTML = budgetWidgetNoteHtml(w);
}
function bindBudgetInput() {
  const input = $('#aiBudget');
  if (!input || input.dataset.bound === '1') return;
  input.dataset.bound = '1';
  const errEl = $('#aiBudgetErr');
  const showErr = (show) => {
    if (errEl) errEl.hidden = !show;
    input.classList.toggle('is-invalid', !!show);
    if (show) input.setAttribute('aria-invalid', 'true'); else input.removeAttribute('aria-invalid');
  };
  input.addEventListener('input', () => {
    const w = budgetWidget();
    if (!w) return;
    const raw = String(input.value || '').trim();
    if (raw === '') { showErr(false); scheduleBudgetCommit(w.id, 0); return; }
    const v = Number(raw);
    if (!Number.isFinite(v) || v < 0 || v > 1000000) { showErr(true); return; }
    showErr(false);
    scheduleBudgetCommit(w.id, Math.round(v * 100) / 100);
  });
  input.addEventListener('blur', () => {
    const w = budgetWidget();
    if (!w) return;
    const raw = String(input.value || '').trim();
    let v = raw === '' ? 0 : Number(raw);
    if (!Number.isFinite(v) || v < 0 || v > 1000000) { v = 0; showErr(false); input.value = ''; }
    const cur = w.aiBudgets ? Number(w.aiBudgets[state.route.provider]) || 0 : 0;
    if (v !== cur) scheduleBudgetCommit(w.id, v, true);
  });
  input.addEventListener('keydown', (e) => { if (e.key === 'Enter') { e.preventDefault(); input.blur(); } });
}
function scheduleBudgetCommit(widgetId, value, immediate = false) {
  const prov = state.route.provider || 'deepseek';
  clearTimeout(aiBudgetTimer);
  const commit = () => {
    aiBudgetTimer = null;
    const w = widgetById(widgetId);
    if (!w) return;
    if (!w.aiBudgets || typeof w.aiBudgets !== 'object') w.aiBudgets = {};
    const cur = Number(w.aiBudgets[prov]) || 0;
    if (cur === value && (value > 0) === Object.prototype.hasOwnProperty.call(w.aiBudgets, prov)) return;
    if (value > 0) w.aiBudgets[prov] = value; else delete w.aiBudgets[prov];
    queueWidgetSave(w.id);
  };
  if (immediate) commit();
  else { aiBudgetTimer = setTimeout(commit, 180); }
}
function refreshAiDynamic() {
  if (state.route.name !== 'ai') return;
  const strip = $('#aiStrip');
  if (strip) strip.innerHTML = aiStripHtml(state.route.provider || 'deepseek');
  const s = state.secrets || {};
  const map = { deepseekApiKey: !!s.deepseekApiKey, deepseekUsageToken: !!s.deepseekUsageToken, openaiAdminKey: !!s.openaiAdminKey, anthropicAdminKey: !!s.anthropicAdminKey };
  $$('[data-secret-chip]').forEach((chip) => {
    const on = !!map[chip.dataset.secretChip];
    chip.classList.toggle('is-saved', on);
    chip.innerHTML = `<span class="led" aria-hidden="true"></span>${esc(on ? t('ai.statusSaved') : t('ai.statusMissing'))}`;
  });
  const any = Object.values(map).some(Boolean);
  const noKeysEl = $('#aiNoKeys');
  if (noKeysEl && any) noKeysEl.remove();
  $$('[data-action="ai-clear"], [data-action="ai-clear-all"]').forEach((b) => { b.disabled = !any; });
  updateAiBudgetUI();
  updateAiReadingsUI();
  syncAiButtons();
  applyAiResultDom();
}

/* ---- Azioni AI ---- */
function toggleSecretVisibility(targetId, btn) {
  const input = $('#' + cssEscape(targetId));
  if (!input) return;
  const show = input.type === 'password';
  input.type = show ? 'text' : 'password';
  if (btn) {
    btn.setAttribute('aria-pressed', String(show));
    const lbl = show ? t('ai.hide') : t('ai.show');
    btn.setAttribute('aria-label', lbl);
    btn.dataset.tip = lbl;
    const ico = btn.querySelector('.ic');
    if (ico) setText(ico, show ? ICONS.eyeOff : ICONS.eye);
  }
}
async function refreshAiNow() {
  if (state.aiRefreshing) return;
  state.aiRefreshing = true;
  refreshAiDynamic();
  if (state.route.name === 'plancia') {
    const pl = $('#providerList'); if (pl) pl.innerHTML = providerRowsHtml();
  }
  clearTimeout(aiRefreshSafety);
  aiRefreshSafety = setTimeout(() => {
    if (state.aiRefreshing) {
      state.aiRefreshing = false;
      if (state.route.name === 'ai') { updateAiReadingsUI(); }
      if (state.route.name === 'plancia') { const pl = $('#providerList'); if (pl) pl.innerHTML = providerRowsHtml(); }
      showToast(t('ai.refreshSafety'), { kind: 'warn', duration: 5000 });
    }
  }, 120000);
  try {
    await invoke('refresh_ai');
  } catch (err) {
    state.aiRefreshing = false;
    refreshAiDynamic();
    showToast(t('ai.refreshError', { msg: errText(err) }), { kind: 'error' });
  }
}
async function openExternalDeepseek() {
  try {
    await invoke('open_external', { url: 'https://platform.deepseek.com/' });
  } catch (err) {
    showToast(t('ai.openExternalError', { msg: errText(err) }), { kind: 'error' });
  }
}
async function copyExpression() {
  try {
    await invoke('copy_text', { text: 'JSON.parse(localStorage.userToken).value' });
    showToast(t('ai.exprCopied'), { kind: 'ok', duration: 2800 });
  } catch (err) {
    showToast(t('ai.exprError', { msg: errText(err) }), { kind: 'error' });
  }
}
async function copyDataDir() {
  const dir = state.paths?.dataDir || '';
  if (!dir) return;
  try {
    await invoke('copy_text', { text: dir });
    showToast(t('toast.copiedPath'), { kind: 'ok', duration: 2400 });
  } catch (err) {
    showToast(t('toast.copyError', { msg: errText(err) }), { kind: 'error' });
  }
}
async function openDataDir() {
  try { await invoke('open_data_dir'); }
  catch (err) { showToast(t('toast.openDirError', { msg: errText(err) }), { kind: 'error' }); }
}
function toggleHowAccordion() {
  const acc = $('#aiHow');
  if (!acc) return;
  const open = !acc.classList.contains('is-open');
  acc.classList.toggle('is-open', open);
  const head = acc.querySelector('.ai-acc-head');
  if (head) head.setAttribute('aria-expanded', String(open));
}

function secretInputFor(provider, values) {
  return {
    deepseekApiKey: provider === 'deepseek' ? (values.key || '') : '',
    deepseekUsageToken: provider === 'deepseek' ? (values.token || '') : '',
    openaiAdminKey: provider === 'openai' ? (values.key || '') : '',
    anthropicAdminKey: provider === 'anthropic' ? (values.key || '') : '',
  };
}
async function aiSaveOnly() {
  if (state.aiBusy || state.route.name !== 'ai') return;
  const prov = state.route.provider || 'deepseek';
  clearSecretErrors();
  let input;
  let okMsg;
  if (prov === 'deepseek') {
    const key = aiFieldValue('deepseekApiKey');
    const token = aiFieldValue('deepseekUsageToken');
    if (!key && !token) { setAiResult('warn', t('ai.needAny')); return; }
    if (key && !key.startsWith('sk-')) {
      setSecretError('deepseekApiKey', t('ai.keyFormat'));
      const inp = $('[data-secret-input="deepseekApiKey"]');
      if (inp) inp.focus();
      setAiResult('error', t('ai.keyFormat'));
      showToast(t('ai.keyFormat'), { kind: 'error' });
      return;
    }
    input = secretInputFor('deepseek', { key, token });
    okMsg = t('ai.savedToastOk');
  } else {
    const field = prov === 'openai' ? 'openaiAdminKey' : 'anthropicAdminKey';
    const key = aiFieldValue(field);
    if (!key) {
      if (providerConfigured(prov)) { setAiResult('info', t('ai.noChanges')); return; }
      setSecretError(field, t('ai.needAdmin'));
      const inp = $(`[data-secret-input="${field}"]`);
      if (inp) inp.focus();
      setAiResult('error', t('ai.needAdmin'));
      return;
    }
    input = secretInputFor(prov, { key });
    okMsg = prov === 'openai' ? t('ai.openaiSaved') : t('ai.anthropicSaved');
  }
  state.aiBusy = true;
  state.aiBusyKind = 'save';
  syncAiButtons();
  applyAiResultDom();
  try {
    const status = await invoke('save_secrets', { input });
    state.secrets = normalizeSecrets(status);
    clearAiFields();
    clearSecretErrors();
    refreshAiDynamic();
    setAiResult('ok', okMsg);
    showToast(okMsg, { kind: 'ok' });
  } catch (err) {
    const msg = t('ai.saveError', { msg: errText(err) });
    setAiResult('error', msg);
    showToast(msg, { kind: 'error' });
  } finally {
    state.aiBusy = false;
    state.aiBusyKind = '';
    syncAiButtons();
  }
}

async function aiImportLegacy() {
  if (state.aiBusy || state.route.name !== 'ai') return;
  state.aiBusy = true;
  state.aiBusyKind = 'import';
  syncAiButtons();
  try {
    const status = await invoke('import_legacy_secrets');
    state.secrets = normalizeSecrets(status);
    clearAiFields();
    clearSecretErrors();
    const msg = t('ai.legacyImported');
    setAiResult('ok', msg);
    showToast(msg, { kind: 'ok' });
    refreshAiDynamic();
  } catch (err) {
    const msg = t('ai.legacyError', { msg: errText(err) });
    setAiResult('error', msg);
    showToast(msg, { kind: 'error' });
  } finally {
    state.aiBusy = false;
    state.aiBusyKind = '';
    syncAiButtons();
  }
}
async function aiVerifySave() {
  if (state.aiBusy || state.route.name !== 'ai') return;
  const prov = state.route.provider || 'deepseek';
  if (prov !== 'deepseek') { await aiSaveOnly(); return; }
  clearSecretErrors();
  const s = state.secrets || {};
  const key = aiFieldValue('deepseekApiKey');
  const token = aiFieldValue('deepseekUsageToken');
  let firstInvalid = null;
  if (key && !key.startsWith('sk-')) {
    // L'API di DeepSeek rifiuta con 401 ciò che non è una API key (es. un UUID copiato
    // per errore): meglio dirlo subito, con il rimando a platform.deepseek.com → API keys.
    setSecretError('deepseekApiKey', t('ai.keyFormat'));
    const inp = $('[data-secret-input="deepseekApiKey"]');
    if (inp) inp.focus();
    setAiResult('error', t('ai.keyFormat'));
    showToast(t('ai.keyFormat'), { kind: 'error' });
    return;
  }
  if (!token) {
    setSecretError('deepseekUsageToken', t('ai.needToken'));
    firstInvalid = $('[data-secret-input="deepseekUsageToken"]');
  }
  if (!key && !s.deepseekApiKey) {
    setSecretError('deepseekApiKey', t('ai.needKey'));
    if (!firstInvalid) firstInvalid = $('[data-secret-input="deepseekApiKey"]');
  }
  if (firstInvalid) {
    try { firstInvalid.focus(); } catch { /* */ }
    setAiResult('error', t('ai.needToken'));
    return;
  }
  state.aiBusy = true;
  state.aiBusyKind = 'verify';
  state.aiResult = null;
  applyAiResultDom();
  syncAiButtons();
  try {
    let verify;
    try {
      verify = await invoke('verify_deepseek', { apiKey: key, usageToken: token });
    } catch (err) {
      const msg = t('ai.verifyError', { msg: errText(err) });
      setAiResult('error', msg);
      showToast(msg, { kind: 'error' });
      return;
    }
    if (!verify || !verify.ok) {
      const msg = (verify && verify.message) ? String(verify.message) : t('ai.verifyFailed');
      setAiResult('error', msg);
      showToast(t('ai.verifyFailToast', { msg }), { kind: 'error' });
      // evidenzia il campo token se il problema lo riguarda
      if (/token/i.test(msg)) setSecretError('deepseekUsageToken', msg);
      else if (/api key|saldo|chiave/i.test(msg)) setSecretError('deepseekApiKey', msg);
      return;
    }
    const input = secretInputFor('deepseek', { key, token });
    let status;
    try {
      status = await invoke('save_secrets', { input });
    } catch (err) {
      const msg = t('ai.verifyOkSaveFail', { msg: errText(err) });
      setAiResult('error', msg);
      showToast(msg, { kind: 'error' });
      return;
    }
    state.secrets = normalizeSecrets(status);
    clearAiFields();
    clearSecretErrors();
    refreshAiDynamic();
    const detail = verify.message ? ` ${verify.message}` : '';
    setAiResult('ok', `${t('ai.verifiedSaved')}${detail}`);
    showToast(t('ai.verifiedToast'), { kind: 'ok' });
  } finally {
    state.aiBusy = false;
    state.aiBusyKind = '';
    syncAiButtons();
  }
}
async function clearAllKeys() {
  const n = savedKeyCount();
  if (!n) { showToast(t('ai.noKeys'), { kind: 'info' }); return; }
  const names = savedKeyNames();
  const body = `${esc(t('ai.clearBody', { n }))}<br><span style="color:var(--text-3);font-size:0.75rem">${names.map((x) => esc(x)).join(' · ')}</span>`;
  const ok = await confirmAction({
    title: t('ai.clearTitle'),
    messageHtml: body,
    confirmLabel: t('ai.clearConfirm'),
    danger: true,
  });
  if (!ok) return;
  try {
    const st = await invoke('clear_secrets');
    state.secrets = normalizeSecrets(st);
    state.ai = { ...(state.ai || {}), status: '', fetchedUtc: '' };
    state.aiResult = null;
    renderPage({ animate: false, keepScroll: true });
    showToast(t('ai.clearedToast'), { kind: 'ok' });
  } catch (err) {
    showToast(t('ai.clearError', { msg: errText(err) }), { kind: 'error' });
  }
}

function initAiPage() {
  const prov = state.route.provider || 'deepseek';
  if (state.aiResult && state.aiResult.provider !== prov) state.aiResult = null;
  bindSeg('ai-provider', (value) => {
    if (!AI_PROVIDERS.includes(value)) return;
    if (state.route.provider === value) return;
    navigate(`#/ai/${value}`);
  });
  initSegThumbs();
  bindBudgetInput();
  const form = $('#aiForm');
  if (form) {
    form.addEventListener('input', (e) => {
      const inp = e.target.closest ? e.target.closest('[data-secret-input]') : null;
      if (inp) setSecretError(inp.dataset.secretInput, null);
    });
  }
  const intervalSel = $('#aiInterval');
  if (intervalSel) {
    intervalSel.addEventListener('change', async () => {
      const v = Number(intervalSel.value);
      if (!AI_INTERVAL_OPTIONS.includes(v)) return;
      await savePrefs({ aiRefreshMinutes: v }, { immediate: true });
      updateAiReadingsUI();
    });
  }
  refreshAiDynamic();
  addCleanup(() => { clearTimeout(aiBudgetTimer); aiBudgetTimer = null; });
  // focus sul primo campo DeepSeek quando non c'è alcuna chiave
  if (prov === 'deepseek' && !AI_PROVIDERS.some(providerConfigured)) {
    requestAnimationFrame(() => {
      const inp = $('#secDeepseekApiKey');
      if (inp && !isModalOpen()) { try { inp.focus({ preventScroll: true }); } catch { /* */ } }
    });
  }
}

/* ============================================================================
 * 22. Impostazioni app
 * ========================================================================== */
Object.assign(STR, {
  'toast.copiedPath': ['Percorso copiato negli appunti.', 'Path copied to the clipboard.'],
  'toast.copyError': ['Copia non riuscita: {msg}', 'Copy failed: {msg}'],
  'toast.openDirError': ['Apertura della cartella non riuscita: {msg}', 'Could not open the folder: {msg}'],
  'shortcut.title': ['Scorciatoie da tastiera', 'Keyboard shortcuts'],
  'shortcut.intro': ['Scorciatoie attive nel Hub. Le frecce funzionano quando il focus è su segmented, layout o rotaia.', 'Shortcuts active in the Hub. Arrow keys work when focus is on a segmented control, layout strip or the rail.'],
  'shortcut.nav': ['Vai a Plancia, Widget, Aggiungi, Aspetto, AI, Impostazioni', 'Go to Overview, Widget, Add, Appearance, AI, Settings'],
  'shortcut.add': ['Aggiungi widget', 'Add widget'],
  'shortcut.pause': ['Metti in pausa o riprendi le letture', 'Pause or resume readings'],
  'shortcut.help': ['Mostra queste scorciatoie', 'Show these shortcuts'],
  'shortcut.esc': ['Chiudi popover, tooltip o modale', 'Close popover, tooltip or dialog'],
  'shortcut.rows': ['Sposta la selezione in segmented, layout o rotaia', 'Move selection in segmented controls, layout or rail'],
  'settings.title': ['Impostazioni', 'Settings'],
  'settings.subtitle': ['Preferenze dell’app, avvio, manutenzione e informazioni.', 'App preferences, startup, maintenance and information.'],
  'settings.indexTitle': ['Sezioni', 'Sections'],
  'settings.sec.general': ['Generale', 'General'],
  'settings.sec.updates': ['Aggiornamenti', 'Updates'],
  'settings.sec.startup': ['Avvio e accesso', 'Startup & access'],
  'settings.sec.maintenance': ['Manutenzione', 'Maintenance'],
  'settings.sec.info': ['Informazioni', 'About'],
  'settings.language': ['Lingua', 'Language'],
  'settings.languageHelp': ['Lingua del Hub e dei widget. Alcuni messaggi del backend restano in italiano.', 'Language of the Hub and widgets. Some backend messages stay in Italian.'],
  'settings.langIt': ['Italiano', 'Italian'],
  'settings.langEn': ['English', 'English'],
  'settings.aiInterval': ['Intervallo lettura AI', 'AI reading interval'],
  'settings.aiIntervalHelp': ['Ogni quanto rileggere saldo e costi dei provider, se le chiavi sono salvate.', 'How often to re-read provider balances and costs when keys are saved.'],
  'settings.aiProviders': ['Chiavi e provider AI', 'AI keys and providers'],
  'settings.aiProvidersHelp': ['Configura chiavi, verifica e budget in AI & provider.', 'Configure keys, verification and budgets in AI & providers.'],
  'settings.openAi': ['Apri AI & provider', 'Open AI & providers'],
  'settings.checkStartup': ['Aggiornamenti automatici', 'Automatic updates'],
  'settings.checkStartupHelp': ['Controlla all’avvio e ogni 6 ore; scarica l’aggiornamento, ne verifica la firma e lo installa riavviando l’app.', 'Checks at startup and every 6 hours; downloads the update, verifies its signature and installs it by restarting the app.'],
  'settings.channelChip': ['Canale GitHub · release firmate', 'GitHub channel · signed releases'],
  'settings.channelNote': ['Le release arrivano da github.com/renegadeFree/HWWidget e sono firmate con ECDSA P-256: la firma viene verificata prima di installare.', 'Releases come from github.com/renegadeFree/HWWidget and are signed with ECDSA P-256: the signature is verified before installing.'],
  'settings.checkNow': ['Controlla ora', 'Check now'],
  'settings.checkNowTip': ['Controlla se è disponibile una nuova release', 'Check whether a new release is available'],
  'settings.updateStatus': ['Stato aggiornamenti', 'Update status'],
  'settings.updateInstall': ['Installa aggiornamento', 'Install update'],
  'settings.updateCurrent': ['Versione attuale: v{v}', 'Current version: v{v}'],
  'settings.updateChecking': ['Controllo aggiornamenti…', 'Checking for updates…'],
  'settings.updateAvailable': ['Aggiornamento disponibile: v{v}', 'Update available: v{v}'],
  'settings.updateDownloading': ['Download aggiornamento v{v}… {p}%', 'Downloading update v{v}… {p}%'],
  'settings.updateUpToDate': ['Aggiornato: v{v} è l’ultima versione.', 'Up to date: v{v} is the latest version.'],
  'settings.updateIdle': ['Versione attuale v{v}: nessun controllo automatico ancora eseguito.', 'Current version v{v}: no automatic check run yet.'],
  'settings.updateError': ['Controllo non riuscito: {msg}', 'Update check failed: {msg}'],
  'settings.updateCheckError': ['Controllo aggiornamenti non riuscito: {msg}', 'Update check failed: {msg}'],
  'settings.updateInstallError': ['Installazione aggiornamento non riuscita: {msg}', 'Update installation failed: {msg}'],
  'settings.updateNotes': ['Note della release', 'Release notes'],
  'settings.autostart': ['Avvia con Windows', 'Start with Windows'],
  'settings.autostartHelp': ['Avvia HWWidget all’accesso con Windows. L’impostazione è gestita nel registro di sistema.', 'Start HWWidget when you sign in to Windows. Managed in the system registry.'],
  'settings.tray': ['Hub dal tray', 'Hub from tray'],
  'settings.trayVal': ['Attivo', 'Active'],
  'settings.trayHelp': ['Chiudendo l’Hub resta nel tray; i widget continuano a funzionare.', 'Closing the Hub keeps it in the tray; widgets keep running.'],
  'settings.hud': ['Scorciatoia HUD', 'HUD shortcut'],
  'settings.hudHelp': ['Premi questa scorciatoia per attivare o disattivare HUD (clic attraverso) sui widget.', 'Press this shortcut to toggle HUD (click-through) on widgets.'],
  'settings.hudUnavailable': ['non disponibile', 'unavailable'],
  'settings.closeAll': ['Chiudi tutti i widget', 'Close all widgets'],
  'settings.closeAllHelp': ['Nasconde tutte le finestre widget; configurazioni e posizioni restano salvate.', 'Hides all widget windows; configurations and positions stay saved.'],
  'settings.closeAllEmpty': ['Nessun widget aperto', 'No open widgets'],
  'settings.closeAllToast': ['{n} widget chiusi.', '{n} widgets closed.'],
  'settings.closeAllError': ['Chiusura non riuscita: {msg}', 'Close failed: {msg}'],
  'settings.closedList': ['Widget chiusi', 'Closed widgets'],
  'settings.closedNone': ['Nessun widget chiuso.', 'No closed widgets.'],
  'settings.closedMeta': ['{layout} · {n} {el}', '{layout} · {n} {el}'],
  'settings.exit': ['Esci da HWWidget', 'Quit HWWidget'],
  'settings.exitHelp': ['Chiude l’app e tutte le finestre widget.', 'Closes the app and all widget windows.'],
  'settings.exitTitle': ['Uscire da HWWidget?', 'Quit HWWidget?'],
  'settings.exitBody': ['I widget verranno chiusi. Potrai riavviare l’app dal menu Start o dal tray.', 'Widgets will be closed. You can relaunch the app from the Start menu or the tray.'],
  'settings.exitConfirm': ['Esci', 'Quit'],
  'settings.dataDir': ['Cartella dati', 'Data folder'],
  'settings.dataDirHelp': ['Configurazioni, preferenze e segreti cifrati. Seleziona il percorso o copialo.', 'Configurations, preferences and encrypted secrets. Select or copy the path.'],
  'settings.copyPath': ['Copia', 'Copy'],
  'settings.openDir': ['Apri cartella', 'Open folder'],
  'settings.version': ['Versione', 'Version'],
  'settings.versionHelp': ['Riscrittura Rust/Tauri; i widget mantengono l’estetica della versione desktop.', 'Rust/Tauri rewrite; widgets keep the desktop version’s look.'],
  'settings.separation': ['Separazione dalla vecchia HWWidget', 'Separation from the old HWWidget'],
  'settings.separationBody': ['Questa versione usa una cartella dati propria (%LOCALAPPDATA%\\HWWidgetRs o --data-dir) e non legge né modifica la vecchia installazione.', 'This version uses its own data folder (%LOCALAPPDATA%\\HWWidgetRs or --data-dir) and neither reads nor modifies the old installation.'],
  'settings.autostartFailed': ['Avvio automatico non aggiornato: {msg}', 'Startup setting not updated: {msg}'],
});

function settingsSections() {
  return [
    { id: 'set-generale', label: t('settings.sec.general') },
    { id: 'set-aggiornamenti', label: t('settings.sec.updates') },
    { id: 'set-avvio', label: t('settings.sec.startup') },
    { id: 'set-manutenzione', label: t('settings.sec.maintenance') },
    { id: 'set-info', label: t('settings.sec.info') },
  ];
}
function settingsClosedListHtml(closed) {
  if (!closed.length) return `<div class="maint-empty">${esc(t('settings.closedNone'))}</div>`;
  return closed.map((w) => {
    const n = elementsOf(w).length;
    const meta = t('settings.closedMeta', { layout: layoutLabel(w.layout), n, el: n === 1 ? t('common.element') : t('common.elements') });
    return `<div class="maint-row">
      <span class="led led-neutral" aria-hidden="true"></span>
      <div class="maint-info"><span class="maint-name">${esc(displayName(w))}</span><span class="maint-meta">${esc(meta)}</span></div>
      <button type="button" class="btn btn-secondary btn-sm" data-action="reopen-widget" data-id="${esc(w.id)}">${icon('refresh')}${esc(t('plancia.reopen'))}</button>
    </div>`;
  }).join('');
}
function renderImpostazioni() {
  const closed = state.widgets.filter((w) => w.closed);
  const openCount = state.widgets.length - closed.length;
  const interval = Number(state.prefs.aiRefreshMinutes) || 15;
  const intOpts = AI_INTERVAL_OPTIONS.map((m) => ({ value: m, label: `${m} min` }));
  const dataDir = state.paths?.dataDir || '';
  const hotkey = state.prefs.hudHotkey || '';
  return `<div class="page settings-page">
    <header class="page-head">
      <div class="page-head-text">
        <h1 class="page-title">${esc(t('settings.title'))}</h1>
        <p class="page-sub">${esc(t('settings.subtitle'))}</p>
      </div>
      <div class="page-actions">${saveStateHtml()}</div>
    </header>
    <div class="settings-layout">
      <nav class="settings-index" aria-label="${esc(t('settings.indexTitle'))}">
        <div class="index-title">${esc(t('settings.indexTitle'))}</div>
        ${settingsSections().map((s) => `<button type="button" class="index-link" data-action="settings-scroll" data-target="${s.id}">${esc(s.label)}</button>`).join('')}
      </nav>
      <div class="settings-sections">
        <section class="settings-section" id="set-generale">
          <h2 class="section-title">${esc(t('settings.sec.general'))}</h2>
          <div class="panel settings-panel">
            <div class="setting-row">
              <div class="setting-text"><div class="setting-label"><label for="setLanguage">${esc(t('settings.language'))}</label></div><p class="setting-help">${esc(t('settings.languageHelp'))}</p></div>
              <div class="setting-control wide">${selectHtml({ id: 'setLanguage', value: state.prefs.language === 'en' ? 'en' : 'it', options: [{ value: 'it', label: t('settings.langIt') }, { value: 'en', label: t('settings.langEn') }] })}</div>
            </div>
            <div class="setting-row">
              <div class="setting-text"><div class="setting-label"><label for="setAiInterval">${esc(t('settings.aiInterval'))}</label></div><p class="setting-help">${esc(t('settings.aiIntervalHelp'))}</p></div>
              <div class="setting-control wide">${selectHtml({ id: 'setAiInterval', value: interval, options: intOpts })}</div>
            </div>
            <div class="setting-row">
              <div class="setting-text"><div class="setting-label">${esc(t('settings.aiProviders'))}</div><p class="setting-help">${esc(t('settings.aiProvidersHelp'))}</p></div>
              <div class="setting-control"><a class="btn btn-secondary btn-sm" href="#/ai/${esc(state.lastProvider || 'deepseek')}">${esc(t('settings.openAi'))}${icon('right')}</a></div>
            </div>
          </div>
        </section>

        <section class="settings-section" id="set-aggiornamenti">
          <h2 class="section-title">${esc(t('settings.sec.updates'))}</h2>
          <div class="panel settings-panel">
            <div class="setting-row">
              <div class="setting-text"><div class="setting-label"><label for="autoUpdateSwitch">${esc(t('settings.checkStartup'))}</label></div><p class="setting-help" id="setCheckStartupHelp">${esc(t('settings.checkStartupHelp'))}</p></div>
              <div class="setting-control">
                <button type="button" class="switch" id="autoUpdateSwitch" role="switch" aria-checked="${!!state.prefs.autoUpdate}" data-action="auto-update-toggle" aria-label="${esc(t('settings.checkStartup'))}" aria-describedby="setCheckStartupHelp"></button>
              </div>
            </div>
            <div class="setting-row">
              <div class="setting-text"><div class="setting-label">${esc(t('settings.updateStatus'))}</div><p class="setting-help" id="updateStatusHelp">${esc(t('settings.updateCurrent', { v: state.version || '—' }))}</p></div>
              <div class="setting-control"><span class="chip" id="updateStatusChip"><span class="led" aria-hidden="true"></span><span id="updateStatusText">${esc(t('settings.updateIdle', { v: state.version || '—' }))}</span></span></div>
            </div>
            <div class="setting-row" id="updateNotesRow" hidden>
              <div class="setting-text" style="width:100%"><div class="setting-label">${esc(t('settings.updateNotes'))}</div><p class="setting-help" id="updateNotesText" style="white-space:pre-wrap"></p></div>
            </div>
            <div class="settings-note">
              ${icon('info')}
              <div class="grow"><strong>${esc(t('settings.channelChip'))}</strong> — ${esc(t('settings.channelNote'))}</div>
              <button type="button" class="btn btn-secondary btn-sm" id="updateCheckBtn" data-action="check-update" data-tip="${esc(t('settings.checkNowTip'))}">${icon('refresh')}${esc(t('settings.checkNow'))}</button>
              <button type="button" class="btn btn-primary btn-sm" id="updateInstallBtn" data-action="install-update" hidden>${icon('refresh')}${esc(t('settings.updateInstall'))}</button>
            </div>
          </div>
        </section>

        <section class="settings-section" id="set-avvio">
          <h2 class="section-title">${esc(t('settings.sec.startup'))}</h2>
          <div class="panel settings-panel">
            <label class="setting-row" for="autostartSwitch">
              <div class="setting-text"><div class="setting-label">${esc(t('settings.autostart'))}</div><p class="setting-help">${esc(t('settings.autostartHelp'))}</p></div>
              <div class="setting-control">
                <button type="button" class="switch" id="autostartSwitch" role="switch" aria-checked="${!!state.autostart}" data-action="autostart-toggle" aria-label="${esc(t('settings.autostart'))}"></button>
              </div>
            </label>
            <div class="setting-row">
              <div class="setting-text"><div class="setting-label">${esc(t('settings.tray'))}</div><p class="setting-help">${esc(t('settings.trayHelp'))}</p></div>
              <div class="setting-control"><span class="chip chip-ok"><span class="led" aria-hidden="true"></span>${esc(t('settings.trayVal'))}</span></div>
            </div>
            <div class="setting-row">
              <div class="setting-text"><div class="setting-label">${esc(t('settings.hud'))}</div><p class="setting-help">${esc(t('settings.hudHelp'))}</p></div>
              <div class="setting-control"><span class="kbd">${esc(hotkey || t('settings.hudUnavailable'))}</span></div>
            </div>
          </div>
        </section>

        <section class="settings-section" id="set-manutenzione">
          <h2 class="section-title">${esc(t('settings.sec.maintenance'))}</h2>
          <div class="panel settings-panel">
            <div class="setting-row">
              <div class="setting-text"><div class="setting-label">${esc(t('settings.closeAll'))}</div><p class="setting-help">${esc(t('settings.closeAllHelp'))}</p></div>
              <div class="setting-control">
                <button type="button" class="btn btn-secondary btn-sm" id="maintCloseAll" data-action="close-all-widgets"${openCount === 0 ? ' disabled' : ''}>${icon('eyeOff')}${esc(t('settings.closeAll'))}</button>
              </div>
            </div>
            <div class="group-label" style="padding:10px 16px 4px">${esc(t('settings.closedList'))} <span class="count" data-maint-count>(${closed.length})</span></div>
            <div class="maint-list" id="maintClosed">${settingsClosedListHtml(closed)}</div>
            <div class="setting-row">
              <div class="setting-text"><div class="setting-label">${esc(t('settings.exit'))}</div><p class="setting-help">${esc(t('settings.exitHelp'))}</p></div>
              <div class="setting-control"><button type="button" class="btn btn-ghost-danger btn-sm" data-action="quit-app">${icon('power')}${esc(t('settings.exit'))}</button></div>
            </div>
          </div>
        </section>

        <section class="settings-section" id="set-info">
          <h2 class="section-title">${esc(t('settings.sec.info'))}</h2>
          <div class="panel settings-panel">
            <div class="setting-row is-stacked">
              <div class="setting-text"><div class="setting-label">${esc(t('settings.dataDir'))}</div><p class="setting-help">${esc(t('settings.dataDirHelp'))}</p></div>
              <div class="setting-control" style="width:100%">
                <div class="info-value-row">
                  <div class="path-box"><code title="${esc(dataDir)}">${esc(dataDir || '—')}</code></div>
                  <button type="button" class="icon-btn" data-action="copy-data-dir" aria-label="${esc(t('settings.copyPath'))}" data-tip="${esc(t('settings.copyPath'))}">${icon('copy')}</button>
                  <button type="button" class="icon-btn" data-action="open-data-dir" aria-label="${esc(t('settings.openDir'))}" data-tip="${esc(t('settings.openDir'))}">${icon('folderOpen')}</button>
                </div>
              </div>
            </div>
            <div class="setting-row">
              <div class="setting-text"><div class="setting-label">${esc(t('settings.version'))}</div><p class="setting-help">${esc(t('settings.versionHelp'))}</p></div>
              <div class="setting-control"><span class="mono" style="font-size:.75rem">v${esc(state.version || '—')}</span></div>
            </div>
            <div class="settings-note">${icon('info')}<div><strong>${esc(t('settings.separation'))}</strong> — ${esc(t('settings.separationBody'))}</div></div>
          </div>
        </section>
      </div>
    </div>
  </div>`;
}

function setSettingsActive(id) {
  $$('.index-link').forEach((l) => {
    const on = l.dataset.target === id;
    l.classList.toggle('is-active', on);
    if (on) l.setAttribute('aria-current', 'true'); else l.removeAttribute('aria-current');
  });
}
function scrollToSettingsSection(id) {
  const sec = document.getElementById(id);
  if (!sec) return;
  const reduce = state.prefs.reduceMotion || (window.matchMedia && window.matchMedia('(prefers-reduced-motion: reduce)').matches);
  try { sec.scrollIntoView({ behavior: reduce ? 'auto' : 'smooth', block: 'start' }); } catch { sec.scrollIntoView(); }
  setSettingsActive(id);
}
function refreshSettingsMaintenance({ stealFocus = false } = {}) {
  const list = $('#maintClosed');
  if (!list) return;
  const active = document.activeElement;
  const focusInList = !!(active && list.contains(active));
  const closed = state.widgets.filter((w) => w.closed);
  const openCount = state.widgets.length - closed.length;
  const cnt = $('[data-maint-count]');
  if (cnt) cnt.textContent = `(${closed.length})`;
  const btn = $('#maintCloseAll');
  if (btn) btn.disabled = openCount === 0;
  list.innerHTML = settingsClosedListHtml(closed);
  if (focusInList || stealFocus) {
    const next = list.querySelector('[data-action="reopen-widget"]') || $('#maintCloseAll');
    if (next && !next.disabled) requestAnimationFrame(() => { try { next.focus({ preventScroll: true }); } catch { /* */ } });
  }
}
function closeAllWidgets() {
  const open = state.widgets.filter((w) => !w.closed);
  if (!open.length) return;
  const btn = $('#maintCloseAll');
  if (btn) btn.disabled = true;
  Promise.allSettled(open.map((w) => invoke('close_widget', { id: w.id }))).then((results) => {
    let ok = 0;
    let firstErr = '';
    results.forEach((r, i) => {
      if (r.status === 'fulfilled') { const w = widgetById(open[i].id); if (w) w.closed = true; ok += 1; }
      else if (!firstErr) firstErr = errText(r.reason);
    });
    refreshSettingsMaintenance();
    if (ok) showToast(t('settings.closeAllToast', { n: ok }), { kind: 'ok', duration: 2800 });
    if (firstErr) showToast(t('settings.closeAllError', { msg: firstErr }), { kind: 'error' });
  });
}
async function toggleAutostart(el) {
  if (!el || el.disabled) return;
  const prev = !!state.prefs.autostart;
  const next = !prev;
  state.prefs.autostart = next;
  state.autostart = next;
  el.setAttribute('aria-checked', String(next));
  const saved = await savePrefs({ autostart: next }, { immediate: true });
  if (!saved) {
    state.prefs.autostart = prev;
    state.autostart = prev;
    if (el.isConnected) el.setAttribute('aria-checked', String(prev));
    setPrefsSaveState('error');
    return;
  }
  const finalVal = !!saved.autostart;
  state.autostart = finalVal;
  state.prefs.autostart = finalVal;
  if (el.isConnected) el.setAttribute('aria-checked', String(finalVal));
  if (finalVal !== next) {
    showToast(t('settings.autostartFailed', { msg: L('Windows ha rifiutato la modifica.', 'Windows rejected the change.') }), { kind: 'warn' });
    setPrefsSaveState('error');
  }
}
/* Aggiornamenti automatici: canale GitHub + firma ECDSA P-256 verificata dal backend. */
function normalizeUpdate(u) {
  const d = u && typeof u === 'object' ? u : {};
  return {
    state: String(d.state || 'idle'),
    currentVersion: String(d.currentVersion || state.version || ''),
    latestVersion: String(d.latestVersion || ''),
    notes: String(d.notes || ''),
    publishedAt: String(d.publishedAt || ''),
    error: String(d.error || ''),
    progress: Math.max(0, Math.min(100, Math.round(Number(d.progress) || 0))),
    auto: !!d.auto,
  };
}
function onUpdateStatus(payload) {
  state.update = normalizeUpdate(payload);
  refreshUpdateUI();
}
let updateBusy = false;
function updateView() {
  const u = state.update || normalizeUpdate(null);
  const ver = u.currentVersion || state.version || '—';
  if (u.state === 'checking') return { level: 'warn', text: t('settings.updateChecking'), busy: true, install: false };
  if (u.state === 'available') return { level: 'warn', text: t('settings.updateAvailable', { v: u.latestVersion || '—' }), busy: false, install: true };
  if (u.state === 'downloading') return { level: 'warn', text: t('settings.updateDownloading', { v: u.latestVersion || '—', p: u.progress }), busy: true, install: false };
  if (u.state === 'up_to_date') return { level: 'ok', text: t('settings.updateUpToDate', { v: u.latestVersion || ver }), busy: false, install: false };
  if (u.state === 'error') return { level: 'danger', text: t('settings.updateError', { msg: u.error || t('common.unknownError') }), busy: false, install: false };
  if (u.latestVersion) return { level: 'warn', text: t('settings.updateAvailable', { v: u.latestVersion }), busy: false, install: true };
  return { level: '', text: t('settings.updateIdle', { v: ver }), busy: false, install: false };
}
function refreshUpdateUI() {
  if (state.route.name !== 'impostazioni') return;
  const u = state.update || normalizeUpdate(null);
  const v = updateView();
  const chip = $('#updateStatusChip');
  const txt = $('#updateStatusText');
  const checkBtn = $('#updateCheckBtn');
  const installBtn = $('#updateInstallBtn');
  const notesRow = $('#updateNotesRow');
  const notesTxt = $('#updateNotesText');
  if (txt) txt.textContent = v.text;
  if (chip) {
    chip.classList.remove('chip-ok', 'chip-warn', 'chip-danger');
    if (v.level === 'ok') chip.classList.add('chip-ok');
    else if (v.level === 'warn') chip.classList.add('chip-warn');
    else if (v.level === 'danger') chip.classList.add('chip-danger');
  }
  if (checkBtn) checkBtn.disabled = !!v.busy || updateBusy;
  if (installBtn) { installBtn.hidden = !v.install; installBtn.disabled = !!v.busy || updateBusy; }
  if (notesRow && notesTxt) {
    const showNotes = !!u.notes && (u.state === 'available' || u.state === 'downloading');
    notesRow.hidden = !showNotes;
    notesTxt.textContent = showNotes ? u.notes : '';
  }
}
async function toggleAutoUpdate(el) {
  if (!el || el.disabled) return;
  const prev = !!state.prefs.autoUpdate;
  const next = !prev;
  state.prefs.autoUpdate = next;
  el.setAttribute('aria-checked', String(next));
  const saved = await savePrefs({ autoUpdate: next }, { immediate: true });
  if (!saved) {
    state.prefs.autoUpdate = prev;
    if (el.isConnected) el.setAttribute('aria-checked', String(prev));
    setPrefsSaveState('error');
    return;
  }
  const finalVal = saved.autoUpdate !== false;
  state.prefs.autoUpdate = finalVal;
  if (el.isConnected) el.setAttribute('aria-checked', String(finalVal));
}
async function checkUpdateNow() {
  if (updateBusy) return;
  updateBusy = true;
  state.update = normalizeUpdate({ ...(state.update || {}), state: 'checking', error: '' });
  refreshUpdateUI();
  try {
    const status = await invoke('check_update');
    if (status && typeof status === 'object') state.update = normalizeUpdate(status);
  } catch (err) {
    const raw = errText(err);
    state.update = normalizeUpdate({ ...(state.update || {}), state: 'error', error: raw });
    showToast(t('settings.updateCheckError', { msg: raw }), { kind: 'error' });
  } finally {
    updateBusy = false;
    refreshUpdateUI();
  }
}
async function installUpdateNow() {
  if (updateBusy) return;
  updateBusy = true;
  state.update = normalizeUpdate({ ...(state.update || {}), state: 'downloading', progress: 0 });
  refreshUpdateUI();
  try {
    const status = await invoke('install_update');
    if (status && typeof status === 'object') state.update = normalizeUpdate(status);
  } catch (err) {
    const raw = errText(err);
    state.update = normalizeUpdate({ ...(state.update || {}), state: 'error', error: raw });
    showToast(t('settings.updateInstallError', { msg: raw }), { kind: 'error' });
  } finally {
    updateBusy = false;
    refreshUpdateUI();
  }
}
function initSettingsScrollSpy() {
  const main = $('#main');
  const links = $$('.index-link');
  const secs = $$('.settings-section');
  if (!main || !links.length || !secs.length) return;
  let raf = 0;
  const compute = () => {
    raf = 0;
    const top = main.getBoundingClientRect().top + 96;
    let cur = secs[0].id;
    for (const s of secs) { if (s.getBoundingClientRect().top <= top) cur = s.id; }
    // in fondo alla pagina seleziona l'ultima sezione
    if (main.scrollTop + main.clientHeight >= main.scrollHeight - 4) cur = secs[secs.length - 1].id;
    setSettingsActive(cur);
  };
  const onScroll = () => { if (!raf) raf = requestAnimationFrame(compute); };
  main.addEventListener('scroll', onScroll, { passive: true });
  addCleanup(() => { main.removeEventListener('scroll', onScroll); if (raf) cancelAnimationFrame(raf); });
  requestAnimationFrame(compute);
}
function initImpostazioni() {
  const langSel = $('#setLanguage');
  if (langSel) {
    langSel.addEventListener('change', async () => {
      const v = langSel.value === 'en' ? 'en' : 'it';
      if (v === state.prefs.language) return;
      const prev = state.prefs.language;
      state.prefs.language = v;
      applyPrefs();
      setPrefsSaveState('saving');
      renderPage({ animate: false, keepScroll: true });
      const saved = await savePrefs({ language: v }, { immediate: true });
      if (!saved && state.prefs.language === v) {
        state.prefs.language = prev;
        applyPrefs();
        if (state.route.name === 'impostazioni') renderPage({ animate: false, keepScroll: true });
      }
    });
  }
  const aiSel = $('#setAiInterval');
  if (aiSel) {
    aiSel.addEventListener('change', () => {
      const v = Number(aiSel.value);
      if (!AI_INTERVAL_OPTIONS.includes(v)) return;
      savePrefs({ aiRefreshMinutes: v }, { immediate: true });
    });
  }
  refreshSettingsMaintenance();
  refreshUpdateUI();
  initSettingsScrollSpy();
}

/* ============================================================================
 * 23. Eventi Tauri (widget, preferenze, AI, segreti)
 * ========================================================================== */
function refreshEditorFromExternal(w) {
  if (!w) return;
  const insp = $('#inspector');
  const inspScroll = insp ? insp.scrollTop : 0;
  const main = $('#main');
  const mainScroll = main ? main.scrollTop : 0;
  const activeId = document.activeElement && document.activeElement.id ? document.activeElement.id : '';
  renderPage({ animate: false, keepScroll: true });
  const insp2 = $('#inspector');
  if (insp2) insp2.scrollTop = inspScroll;
  if (main) main.scrollTop = mainScroll;
  if (activeId) {
    const el = document.getElementById(activeId);
    if (el && typeof el.focus === 'function') { try { el.focus({ preventScroll: true }); } catch { /* */ } }
  }
}

function pendingLocalWidget(id) {
  const e = dirty.get(id);
  if (e && (e.timer || e.saving)) return true;
  const st = state.widgetSave.get(id);
  return st === 'saving' || st === 'error';
}

function onWidgetsChanged(payload) {
  if (!Array.isArray(payload)) return;
  const prevCurrent = state.route.name === 'widget' && !state.route.missing ? widgetById(state.route.id) : null;
  const prevCurrentJson = prevCurrent ? JSON.stringify(prevCurrent) : '';
  const localById = new Map(state.widgets.map((w) => [w.id, w]));
  const merged = payload.map((srv) => {
    if (!srv || typeof srv !== 'object' || !srv.id) return srv;
    const local = localById.get(srv.id);
    if (local && pendingLocalWidget(srv.id)) return local;
    return srv;
  }).filter(Boolean);
  state.widgets = merged;
  if (state.selectedId && !widgetById(state.selectedId)) {
    const open = merged.find((w) => !w.closed);
    state.selectedId = (open || merged[0] || {}).id || null;
    persistSelected();
  }
  updateRailTargets();
  if (state.route.name === 'widget' && !state.route.missing) {
    const cur = widgetById(state.route.id);
    if (!cur) { navigate('#/plancia'); return; }
    if (!pendingLocalWidget(cur.id) && JSON.stringify(cur) !== prevCurrentJson) {
      refreshEditorFromExternal(cur);
    } else {
      updateEditorChrome(cur);
    }
    return;
  }
  switch (state.route.name) {
    case 'plancia': schedulePlanciaRefresh(); break;
    case 'aggiungi': refreshAddLimitUI(); break;
    case 'impostazioni': refreshSettingsMaintenance(); refreshUpdateUI(); break;
    case 'ai': updateAiBudgetUI(); refreshAiDynamic(); break;
    default: break;
  }
}

function onWidgetConfig(cfg) {
  if (!cfg || typeof cfg !== 'object' || !cfg.id) return;
  const id = cfg.id;
  const local = widgetById(id);
  if (!local) {
    state.widgets.push(cfg);
    if (state.route.name === 'plancia') schedulePlanciaRefresh();
    else if (state.route.name === 'aggiungi') refreshAddLimitUI();
    else if (state.route.name === 'impostazioni') { refreshSettingsMaintenance(); refreshUpdateUI(); }
    else if (state.route.name === 'ai') { updateAiBudgetUI(); refreshAiDynamic(); }
    updateRailTargets();
    return;
  }
  if (pendingLocalWidget(id)) {
    if (state.route.name === 'plancia') schedulePlanciaRefresh();
    return;
  }
  if (JSON.stringify(local) === JSON.stringify(cfg)) return;
  applySavedWidget(id, cfg);
  if (state.route.name === 'widget' && !state.route.missing && state.route.id === id) {
    refreshEditorFromExternal(widgetById(id));
    return;
  }
  if (state.route.name === 'ai') {
    updateAiBudgetUI();
    refreshAiDynamic();
    return;
  }
  if (state.route.name === 'plancia') {
    schedulePlanciaRefresh();
    return;
  }
  refreshCurrentAfterWidgetsChange();
}

function syncAfterExternalPrefs() {
  const route = state.route.name;
  if (route === 'aspetto' || route === 'impostazioni' || route === 'plancia' || route === 'aggiungi') {
    renderPage({ animate: false, keepScroll: true });
  } else if (route === 'ai') {
    const sel = $('#aiInterval');
    if (sel) sel.value = String(state.prefs.aiRefreshMinutes || 15);
    refreshAiDynamic();
  } else if (route === 'widget') {
    const w = currentEditorWidget();
    if (w) {
      updateEditorChrome(w);
      if (state.editorStageView) {
        try {
          state.editorStageView.setLanguage(state.prefs.language === 'en' ? 'en' : 'it');
          state.editorStageView.setConfig(clone(w));
        } catch { /* */ }
      }
    }
  }
}

/** Windhawk/Windows ha cambiato i raggi (mod modificato, avviato o chiuso). */
function onCornerProfileChanged(payload) {
  state.cornerProfile = normalizeCornerProfile(payload);
  refreshCornerPreviews();
  if (state.route.name === 'aspetto') {
    syncAspettoCorner();
    updateSampleConfig();
  } else if (state.route.name === 'widget') {
    refreshCornerEditor();
  }
}

function onPreferencesChanged(payload) {
  const incoming = normalizePrefs(payload);
  const own = prefsEqual(incoming, state.prefs);
  state.prefs = incoming;
  state.autostart = !!incoming.autostart;
  applyPrefs();
  refreshCornerPreviews();
  if (state.route.name === 'widget') refreshCornerEditor();
  if (own) {
    if (state.route.name === 'aspetto') { syncAspettoCorner(); updateSampleConfig(); }
    if (state.route.name === 'ai') refreshAiDynamic();
    return;
  }
  syncAfterExternalPrefs();
}

function onAiUpdated(payload) {
  state.ai = payload && typeof payload === 'object' ? payload : {};
  state.aiRefreshing = false;
  clearTimeout(aiRefreshSafety);
  switch (state.route.name) {
    case 'plancia': {
      const pl = $('#providerList');
      if (pl) pl.innerHTML = providerRowsHtml();
      drawChannelSparks();
      if (state.stageView) { try { state.stageView.setAi(state.ai); } catch { /* */ } }
      break;
    }
    case 'widget':
      if (state.editorStageView) { try { state.editorStageView.setAi(state.ai); } catch { /* */ } }
      break;
    case 'aggiungi':
      for (const p of state.addPreviews) { try { p.view?.setAi(state.ai); } catch { /* */ } }
      break;
    case 'aspetto':
      if (state.sampleView) { try { state.sampleView.setAi(state.ai); } catch { /* */ } }
      break;
    case 'ai':
      refreshAiDynamic();
      break;
    default: break;
  }
}

function onAiRefreshing(flag) {
  state.aiRefreshing = !!flag;
  clearTimeout(aiRefreshSafety);
  if (state.aiRefreshing) {
    aiRefreshSafety = setTimeout(() => {
      if (state.aiRefreshing) {
        state.aiRefreshing = false;
        if (state.route.name === 'ai') refreshAiDynamic();
        else if (state.route.name === 'plancia') { const pl = $('#providerList'); if (pl) pl.innerHTML = providerRowsHtml(); }
      }
    }, 120000);
  }
  if (state.route.name === 'ai') refreshAiDynamic();
  else if (state.route.name === 'plancia') { const pl = $('#providerList'); if (pl) pl.innerHTML = providerRowsHtml(); }
}

function onSecretsChanged(payload) {
  state.secrets = normalizeSecrets(payload);
  if (state.route.name === 'ai') refreshAiDynamic();
  else if (state.route.name === 'plancia') { const pl = $('#providerList'); if (pl) pl.innerHTML = providerRowsHtml(); }
}

/* ============================================================================
 * 24. Azioni globali, scorciatoie, avvio
 * ========================================================================== */
async function safeWin(cmd) {
  try { await invoke(cmd); }
  catch (err) { showToast(t('toast.winError', { msg: errText(err) }), { kind: 'error' }); }
}
async function askQuit() {
  if (isModalOpen()) return;
  const ok = await confirmAction({
    title: t('settings.exitTitle'),
    messageHtml: esc(t('settings.exitBody')),
    confirmLabel: t('settings.exitConfirm'),
    danger: true,
  });
  if (!ok) return;
  try { await invoke('quit_app'); }
  catch (err) { showToast(t('toast.winError', { msg: errText(err) }), { kind: 'error' }); }
}
function openShortcutsModal() {
  if (isModalOpen()) return;
  const rows = [
    ['Ctrl+1…6', t('shortcut.nav')],
    ['Ctrl+N', t('shortcut.add')],
    ['Ctrl+P', t('shortcut.pause')],
    ['?', t('shortcut.help')],
    ['Esc', t('shortcut.esc')],
    [L('Frecce', 'Arrows'), t('shortcut.rows')],
  ];
  const body = `<p>${esc(t('shortcut.intro'))}</p><ul class="modal-list">${rows.map(([k, v]) => `<li><span class="kbd">${esc(k)}</span><span class="grow">${esc(v)}</span></li>`).join('')}</ul>`;
  openDialog({
    title: t('shortcut.title'),
    bodyHtml: body,
    iconName: 'keyboard',
    wide: true,
    actions: [{ label: t('common.closeDialog'), value: 'ok', kind: 'primary', initial: true }],
  });
}

function handleAction(action, el) {
  switch (action) {
    case 'toggle-pause':
    case 'plancia-pause': togglePause(); break;
    case 'win-min': safeWin('minimize_hub'); break;
    case 'win-hide': safeWin('hide_hub'); break;
    case 'win-quit': askQuit(); break;
    case 'retry-boot': boot(); break;
    case 'plancia-fit': toggleStageFit(); break;
    case 'open-widget': openWidget(el.dataset.id); break;
    case 'front-widget': bringFront(el.dataset.id); break;
    case 'select-widget': selectWidget(el.dataset.id); break;
    case 'toggle-widget': toggleWidgetVisibility(el.dataset.id); break;
    case 'open-closed-modal': openClosedWidgetsModal(); break;
    case 'editor-layout': editorSetLayout(el.dataset.value); break;
    case 'editor-section': toggleAccordion(el.dataset.section); break;
    case 'el-toggle': editorToggleElement(el.dataset.el); break;
    case 'el-move': editorMoveElement(el.dataset.el, Number(el.dataset.dir)); break;
    case 'el-reset': editorResetOrder(); break;
    case 'color-open': openColorPopover(el, el.dataset.el); break;
    case 'widget-close': editorCloseWidget(); break;
    case 'widget-duplicate': duplicateWidget(); break;
    case 'widget-front': { const w = currentEditorWidget(); if (w) bringFront(w.id); break; }
    case 'widget-fit': fitCurrentWidgetHeight(); break;
    case 'beh-toggle': editorToggleBehavior(el.dataset.key, el); break;
    case 'beh-corner-global': editorToggleCornerGlobal(el); break;
    case 'add-show-all': {
      state.addFilter = 'all';
      const seg = $('.seg[data-seg="add-filter"]');
      if (seg) syncSeg(seg, 'all');
      renderAddGrid();
      break;
    }
    case 'create-preset': createPreset(el.dataset.preset, el); break;
    case 'prefs-accent': setAccent(el.dataset.color); break;
    case 'prefs-reset': resetAppearance(); break;
    case 'settings-scroll': scrollToSettingsSection(el.dataset.target); break;
    case 'autostart-toggle': toggleAutostart(el); break;
    case 'auto-update-toggle': toggleAutoUpdate(el); break;
    case 'check-update': checkUpdateNow(); break;
    case 'install-update': installUpdateNow(); break;
    case 'close-all-widgets': closeAllWidgets(); break;
    case 'reopen-widget': reopenWidgetAction(el.dataset.id); break;
    case 'quit-app': askQuit(); break;
    case 'copy-data-dir': copyDataDir(); break;
    case 'open-data-dir': openDataDir(); break;
    case 'show-shortcuts': openShortcutsModal(); break;
    case 'ai-eye': toggleSecretVisibility(el.dataset.target, el); break;
    case 'ai-verify-save': aiVerifySave(); break;
    case 'ai-save': aiSaveOnly(); break;
    case 'ai-import-legacy': aiImportLegacy(); break;
    case 'ai-clear':
    case 'ai-clear-all': clearAllKeys(); break;
    case 'ai-refresh': refreshAiNow(); break;
    case 'ai-external': openExternalDeepseek(); break;
    case 'ai-copy-expr': copyExpression(); break;
    case 'ai-open-dir': openDataDir(); break;
    case 'ai-how-toggle': toggleHowAccordion(); break;
    default: break;
  }
}

function onDocumentClick(e) {
  if (!e.target || !e.target.closest) return;
  const segOpt = e.target.closest('.seg-opt');
  if (segOpt) {
    const seg = segOpt.closest('.seg');
    if (seg && !segOpt.disabled) handleSegSelection(seg, segOpt);
    return;
  }
  const rowLabel = e.target.closest('label.setting-row, label.switch-row');
  if (rowLabel && !e.target.closest('button, a, input, select, textarea')) {
    const btn = rowLabel.querySelector('button[data-action]');
    if (btn && !btn.disabled) { e.preventDefault(); btn.click(); return; }
  }
  const actEl = e.target.closest('[data-action]');
  if (actEl) {
    if (actEl.disabled || actEl.getAttribute('aria-disabled') === 'true') return;
    handleAction(actEl.dataset.action, actEl, e);
  }
}
function onDocumentDblClick(e) {
  if (!e.target || !e.target.closest) return;
  const ch = e.target.closest('.channel-main');
  if (ch && ch.dataset.id) openWidget(ch.dataset.id);
}
function isTypingTarget(el) {
  if (!el || !el.tagName) return false;
  const tag = el.tagName.toLowerCase();
  return tag === 'input' || tag === 'textarea' || tag === 'select' || el.isContentEditable === true;
}
function onDocumentKeydown(e) {
  if (isModalOpen()) return; // il modale gestisce Esc/Tab in capture
  const target = e.target;
  const segOpt = target && target.closest ? target.closest('.seg-opt') : null;
  if (segOpt && ['ArrowLeft', 'ArrowRight', 'ArrowUp', 'ArrowDown', 'Home', 'End'].includes(e.key)) {
    const seg = segOpt.closest('.seg');
    const opts = seg ? $$('.seg-opt', seg).filter((o) => !o.disabled) : [];
    const idx = opts.indexOf(segOpt);
    if (idx >= 0) {
      e.preventDefault();
      let next;
      if (e.key === 'Home') next = 0;
      else if (e.key === 'End') next = opts.length - 1;
      else if (e.key === 'ArrowLeft' || e.key === 'ArrowUp') next = (idx - 1 + opts.length) % opts.length;
      else next = (idx + 1) % opts.length;
      const el = opts[next];
      el.focus();
      el.click();
      return;
    }
  }
  const lay = target && target.closest ? target.closest('.layout-key') : null;
  if (lay && ['ArrowLeft', 'ArrowRight', 'ArrowUp', 'ArrowDown', 'Home', 'End'].includes(e.key)) {
    const group = lay.closest('.layout-strip');
    const keys = group ? $$('.layout-key', group) : [];
    const idx = keys.indexOf(lay);
    if (idx >= 0) {
      e.preventDefault();
      let next;
      if (e.key === 'Home') next = 0;
      else if (e.key === 'End') next = keys.length - 1;
      else if (e.key === 'ArrowLeft' || e.key === 'ArrowUp') next = (idx - 1 + keys.length) % keys.length;
      else next = (idx + 1) % keys.length;
      keys[next].focus();
      keys[next].click();
      return;
    }
  }
  const railItem = target && target.closest ? target.closest('.rail-item') : null;
  if (railItem && ['ArrowDown', 'ArrowUp', 'Home', 'End'].includes(e.key)) {
    const items = $$('.rail-item');
    const idx = items.indexOf(railItem);
    if (idx >= 0) {
      e.preventDefault();
      let next = idx;
      if (e.key === 'ArrowDown') next = (idx + 1) % items.length;
      else if (e.key === 'ArrowUp') next = (idx - 1 + items.length) % items.length;
      else if (e.key === 'Home') next = 0;
      else next = items.length - 1;
      items[next].focus();
      return;
    }
  }
  if (e.key === 'Escape') {
    hideTip();
    if (popoverState) { e.preventDefault(); closePopover(true); }
    return;
  }
  if (e.ctrlKey && !e.altKey && !e.metaKey) {
    const k = e.key;
    if (['1', '2', '3', '4', '5', '6'].includes(k)) {
      e.preventDefault();
      navigate(railTarget(Number(k)));
      return;
    }
    const lk = String(k).toLowerCase();
    if (lk === 'n') { e.preventDefault(); navigate('#/aggiungi'); return; }
    if (lk === 'p') { e.preventDefault(); togglePause(); return; }
  }
  if (e.key === '?' && !isTypingTarget(target)) {
    e.preventDefault();
    openShortcutsModal();
  }
}

let resizeRaf = 0;
function onWindowResize() {
  if (resizeRaf) return;
  resizeRaf = requestAnimationFrame(() => {
    resizeRaf = 0;
    updateAllSegThumbs();
    if (state.route.name === 'plancia') {
      drawReadoutSparks();
      drawChannelSparks();
      scheduleStageRelayout();
    } else if (state.route.name === 'widget') {
      scheduleStageRelayout();
    } else if (state.route.name === 'aggiungi') {
      relayoutAddPreviews();
    } else if (state.route.name === 'aspetto') {
      relayoutSample();
    }
  });
}

function initGlobalEvents() {
  document.addEventListener('click', onDocumentClick);
  document.addEventListener('dblclick', onDocumentDblClick);
  document.addEventListener('keydown', onDocumentKeydown);
  document.addEventListener('dragstart', onElDragStart);
  document.addEventListener('dragover', onElDragOver);
  document.addEventListener('drop', onElDrop);
  document.addEventListener('dragend', onElDragEnd);
  window.addEventListener('hashchange', onRoute);
  window.addEventListener('resize', onWindowResize);
  document.addEventListener('visibilitychange', () => {
    if (!document.hidden && state.ready) {
      state.lastMetricsAt = performance.now();
      updateLiveStatus();
    }
  });
  if (mqLight) {
    const onMq = () => {
      if (state.prefs.theme !== 'system') return;
      applyPrefs();
      if (state.route.name === 'plancia') {
        renderPage({ animate: false, keepScroll: true });
      } else if (state.route.name === 'aspetto') {
        updateSampleConfig();
      } else if (state.route.name === 'widget') {
        const w = currentEditorWidget();
        if (w) applyEditorPreviewConfig(w, {});
      }
    };
    if (mqLight.addEventListener) mqLight.addEventListener('change', onMq);
    else if (mqLight.addListener) mqLight.addListener(onMq);
  }
  if (document.fonts && document.fonts.ready && typeof document.fonts.ready.then === 'function') {
    document.fonts.ready.then(() => {
      updateAllSegThumbs();
      scheduleStageRelayout();
      relayoutAddPreviews();
      relayoutSample();
    }).catch(() => {});
  }
}

function initApp() {
  applyStaticI18n();
  initTooltipLayer();
  initGlobalEvents();
  if (!HAS_BRIDGE) {
    renderFatal(t('boot.noBridgeTitle'), t('boot.noBridgeBody'));
    return;
  }
  const initial = parseHash();
  if (initial.name === 'ai') state.lastProvider = initial.provider;
  applyPrefs();
  boot();
}

if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', initApp, { once: true });
else initApp();
