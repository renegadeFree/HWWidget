// Finestra widget HWWidget: bootstrap Tauri, eventi, trascinamento, ridimensionamento,
// menu contestuale HTML e HUD. Il rendering è tutto nel renderer condiviso
// (shared/widget-renderer.js); qui vive solo la logica di finestra.

import { createWidgetView } from './shared/widget-renderer.js';
import { effectiveCornerRadius, normalizeCornerProfile, normalizeGlobalCorner } from './shared/corners.js';

const MIN_W = 140;
const MIN_H = 70;

// ------------------------------------------------------------------ testi

const TEXT = {
  it: {
    resize: 'Ridimensiona widget',
    menu: {
      front: 'Porta in primo piano', fit: 'Adatta altezza', layout: 'Layout', graph: 'Grafica',
      theme: 'Tema', position: 'Posizione', topmost: 'Sempre in primo piano',
      corners: 'Angoli arrotondati', cornersGlobal: 'Come globale', cornersRound: 'Arrotondato',
      cornersSmall: 'Piccolo', cornersSquare: 'Squadrato',
      keepDesktop: 'Tieni sul desktop (Win+D)', locked: 'Blocca posizione e dimensioni',
      resetPos: 'Reimposta posizione', hud: 'HUD (clic attraverso)', hub: 'Apri Hub', close: 'Chiudi widget',
    },
    layouts: {
      rows: 'Righe compatte', cards: 'Card per elemento', tiles: 'Tessere (icona + barra)',
      panel: 'Pannello a sezioni (barre)', panelgraph: 'Pannello con grafici',
    },
    styles: { area: 'Area', line: 'Linea', bars: 'Barre', step: 'Scalini' },
    themes: { system: 'Come Windows', light: 'Chiaro', dark: 'Scuro' },
    fallbackNoTauri: 'Questa finestra va aperta dall’app HW Widget.',
    fallbackLoad: 'Widget non disponibile. Riprova dall’Hub.',
    fallbackConfig: 'Configurazione widget non valida.',
  },
  en: {
    resize: 'Resize widget',
    menu: {
      front: 'Bring to front', fit: 'Fit height', layout: 'Layout', graph: 'Graphs',
      theme: 'Theme', position: 'Position', topmost: 'Always on top',
      corners: 'Rounded corners', cornersGlobal: 'Same as global', cornersRound: 'Rounded',
      cornersSmall: 'Small', cornersSquare: 'Square',
      keepDesktop: 'Keep on desktop (Win+D)', locked: 'Lock position and size',
      resetPos: 'Reset position', hud: 'HUD (click-through)', hub: 'Open Hub', close: 'Close widget',
    },
    layouts: {
      rows: 'Compact rows', cards: 'Cards per element', tiles: 'Tiles (icon + bar)',
      panel: 'Panel sections (bars)', panelgraph: 'Panel with graphs',
    },
    styles: { area: 'Area', line: 'Line', bars: 'Bars', step: 'Step' },
    themes: { system: 'Follow Windows', light: 'Light', dark: 'Dark' },
    fallbackNoTauri: 'This window must be opened from the HW Widget app.',
    fallbackLoad: 'Widget unavailable. Try again from the Hub.',
    fallbackConfig: 'Invalid widget configuration.',
  },
};

const ICON_SVG = {
  check: '<svg viewBox="0 0 16 16" aria-hidden="true" focusable="false" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round"><path d="M3.4 8.4 6.5 11.4 12.6 4.7"/></svg>',
  chevron: '<svg viewBox="0 0 16 16" aria-hidden="true" focusable="false" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round"><path d="M6 3.8 10.2 8 6 12.2"/></svg>',
  resize: '<svg viewBox="0 0 16 16" aria-hidden="true" focusable="false" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round"><path d="M13.5 6.5 6.5 13.5M13.5 10.2l-3.3 3.3"/></svg>',
};

// ------------------------------------------------------------------ stato

const state = {
  id: 'main',
  config: null,
  snapshot: {},
  ai: {},
  language: 'it',
  hudActive: false,      // HUD globale (hotkey/tray/set_hud)
  hudMenu: false,        // menu contestuale aperto in HUD (clic attraverso sospeso)
  backdropApplied: true,
  widgetCornerRadius: -1,   // preferenza globale angoli: -1 = automatico, 0..40 = manuale
  cornerProfile: { radius: 8, smallRadius: 4, source: 'windows' },
  reduceMotion: false,
  refreshing: false,
  view: null,
  resize: null,
  edgeResize: false,
  menuEl: null,
  submenuGroup: null,   // gruppo del menu il cui sottomenu è nel popup separato
  submenuHover: false,  // il puntatore è dentro il popup del sottomenu
  submenuFocused: false, // il popup del sottomenu ha il focus (mostrandosi lo prende)
  submenuSeq: 0,        // numero di sequenza delle operazioni sul popup (open/close)
  unlisten: [],
  pendingSnapshot: null,
  raf: 0,
  booted: false,
  fitting: false,
  structureKey: '',
  lastAutoHeight: 0,
};

const tauri = window.__TAURI__ || null;
const invoke = tauri && tauri.core && typeof tauri.core.invoke === 'function'
  ? tauri.core.invoke.bind(tauri.core)
  : (tauri && typeof tauri.invoke === 'function' ? tauri.invoke.bind(tauri) : null);
const listen = tauri && tauri.event && typeof tauri.event.listen === 'function'
  ? tauri.event.listen.bind(tauri.event)
  : null;

const mqLight = typeof window.matchMedia === 'function' ? window.matchMedia('(prefers-color-scheme: light)') : null;

function T() {
  return TEXT[state.language === 'en' ? 'en' : 'it'];
}

function readId() {
  try {
    const raw = new URLSearchParams(window.location.search).get('id') || 'main';
    return /^[a-z0-9_-]{1,32}$/.test(raw) ? raw : 'main';
  } catch {
    return 'main';
  }
}
state.id = readId();

const winEl = document.getElementById('widget-window');
const mountEl = document.getElementById('widget-mount');

// ------------------------------------------------------------------ utility

function clamp01(v) {
  const n = Number(v);
  return Number.isFinite(n) ? Math.min(1, Math.max(0, n)) : 0;
}

function isHud() {
  const c = state.config;
  // Come la versione classica: lo stato HUD è per-widget (config.clickThrough).
  return !!(c && c.clickThrough);
}

function invokeSafe(name, args) {
  if (!invoke) return Promise.resolve(null);
  return Promise.resolve(invoke(name, args)).catch((e) => {
    console.error('[widget] ' + name, e);
    return null;
  });
}

function currentWindow() {
  const tw = tauri && tauri.window;
  if (!tw) return null;
  try {
    if (typeof tw.getCurrentWindow === 'function') return tw.getCurrentWindow();
    if (typeof tw.getCurrentWebviewWindow === 'function') return tw.getCurrentWebviewWindow();
  } catch { /* API non disponibile */ }
  return null;
}

function fallback(message) {
  if (!mountEl) return;
  mountEl.textContent = '';
  const box = document.createElement('div');
  box.className = 'wv-msg';
  box.textContent = message;
  mountEl.append(box);
}

// ------------------------------------------------------------------ tema / superficie / HUD

function resolvedTheme() {
  const mode = state.config && state.config.theme;
  if (mode === 'light') return 'light';
  if (mode === 'dark') return 'dark';
  return mqLight && mqLight.matches ? 'light' : 'dark';
}

// Formula C# (WidgetWindow.ApplySurface): blur → (0.01+0.89*op)*0.45 (max 0.9);
// mica/micaalt/acrylic → opacity; none → max(opacity, 0.85). Se il backdrop nativo non
// è stato applicato (backdrop-applied applied=false) l'alpha minima è 0.82.
function computePanelAlpha() {
  const c = state.config || {};
  const opacity = clamp01(c.panelOpacity === undefined ? 0.45 : c.panelOpacity);
  let alpha;
  switch (c.backdrop) {
    case 'blur': alpha = Math.min(0.9, Math.max(0, (0.01 + 0.89 * opacity) * 0.45)); break;
    case 'none': alpha = Math.max(opacity, 0.85); break;
    default: alpha = opacity; // mica, micaalt, acrylic
  }
  if (!state.backdropApplied) alpha = Math.max(alpha, 0.82);
  return Math.max(0, Math.min(1, alpha));
}

function rootEl() {
  return state.view && typeof state.view.getRoot === 'function' ? state.view.getRoot() : null;
}

function applySurface() {
  const root = rootEl();
  if (!root) return;
  root.style.setProperty('--wv-panel-alpha', computePanelAlpha().toFixed(3));
  root.classList.toggle('no-backdrop', !state.backdropApplied);
  // Regione di trascinamento sul pannello; i controlli restano esclusi dal drag JS.
  root.setAttribute('data-tauri-drag-region', '');
  root.tabIndex = -1;
}

// Raggio del pannello uguale a quello del vetro DWM (Windhawk/Windows): senza il
// valore giusto si vedono due archi (bordo CSS dentro il vetro arrotondato).
function applyCornerRadius() {
  const r = effectiveCornerRadius(state.config, state.widgetCornerRadius, state.cornerProfile);
  document.documentElement.style.setProperty('--wv-radius', r + 'px');
}

function applyHud() {
  const clickThrough = isHud();
  // In HUD il widget è trasparente al mouse; il menu contestuale aperto col tasto destro
  // (hook globale) sospende temporaneamente il clic attraverso per poterlo usare.
  const menuInteractive = clickThrough && state.hudMenu;
  const hud = clickThrough && !menuInteractive;
  document.documentElement.classList.toggle('hud', hud);
  document.documentElement.classList.toggle('reduce-motion', !!state.reduceMotion);
  const root = rootEl();
  if (root) {
    root.classList.toggle('hud', hud);
    if (hud || (state.config && state.config.locked)) {
      delete root.dataset.resizeEdge;
      if (!state.edgeResize) root.style.cursor = '';
    }
  }
  if (state.resize) state.resize.hidden = hud || !!(state.config && state.config.locked);
  if (hud) closeMenu(false);
  else if (state.hudMenu && !clickThrough) state.hudMenu = false;
}

function applyWindowTheme() {
  document.documentElement.dataset.theme = resolvedTheme();
  applySurface();
  applyHud();
}

function structureKey(cfg) {
  return JSON.stringify([
    cfg.layout, cfg.order || [], cfg.showNetwork, cfg.showCpu, cfg.showGpu, cfg.showRam,
    cfg.showDisk, cfg.showAi, cfg.showDeepSeek, cfg.showSecondary, cfg.showTitle,
  ]);
}

function applyConfig(cfg) {
  if (!cfg || typeof cfg !== 'object') return;
  if (cfg.id && cfg.id !== state.id) return;
  state.config = cfg;
  const key = structureKey(cfg);
  const changed = key !== state.structureKey;
  state.structureKey = key;
  applyCornerRadius();
  if (state.view) state.view.setConfig(cfg);
  applyWindowTheme();
  if (changed && state.booted) {
    state.lastAutoHeight = 0;
    scheduleAutoGrow();
  }
}

// Come il "grow" della finestra C#: se il contenuto è più alto della finestra,
// la si allunga fino all'altezza naturale (limitata all'area di lavoro), poi il
// renderer applica il proprio fit se serve ancora.
let autoGrowTimer = 0;
function scheduleAutoGrow() {
  clearTimeout(autoGrowTimer);
  autoGrowTimer = setTimeout(autoGrow, 90);
}

function workAreaHeight() {
  const avail = window.screen && Number.isFinite(window.screen.availHeight) && window.screen.availHeight > 0
    ? window.screen.availHeight : 1080;
  return Math.max(MIN_H, Math.min(2000, Math.round(avail) - 40));
}

async function autoGrow() {
  if (!state.view || !invoke || state.fitting || isHud()) return;
  let need = 0;
  try { need = Math.ceil(state.view.getRequiredHeight() || 0); } catch { return; }
  const curH = Math.round(window.innerHeight || 0);
  const curW = Math.max(MIN_W, Math.round(window.innerWidth || (state.config && state.config.width) || 360));
  const target = Math.min(need, workAreaHeight());
  if (curH <= 0 || target <= curH + 4 || target === state.lastAutoHeight) return;
  state.lastAutoHeight = target;
  try {
    const saved = await invoke('resize_widget', { id: state.id, width: curW, height: target });
    if (saved && saved.id === state.id) applyConfig(saved);
  } catch (e) {
    console.error('[widget] resize_widget (grow)', e);
  }
}

// ------------------------------------------------------------------ menu contestuale

function iconSpan(name) {
  const s = document.createElement('span');
  s.className = 'wv-ico';
  s.innerHTML = ICON_SVG[name] || '';
  return s;
}

function menuModel() {
  const S = T();
  const c = state.config || {};
  const profile = normalizeCornerProfile(state.cornerProfile);
  const big = Math.round(profile.radius);
  const small = Math.round(profile.smallRadius);
  const ownRaw = c.cornerRadius;
  const own = ownRaw === null || ownRaw === undefined || !Number.isFinite(Number(ownRaw)) ? null : Math.round(Number(ownRaw));
  const globalEff = Math.round(effectiveCornerRadius({ ...c, cornerRadius: null }, state.widgetCornerRadius, profile));
  // Solo i raggi che il vetro DWM sa fare: 0, il raggio piccolo, il raggio grande.
  // "Come globale" segue l'impostazione di Hub → Aspetto (e i futuri cambi di Windhawk).
  const cornerItems = [
    { label: `${S.menu.cornersGlobal} (${globalEff} px)`, checked: own === null, action: () => updateConfig({ cornerRadius: null }) },
  ];
  if (big > 0) {
    cornerItems.push({ label: `${S.menu.cornersRound} (${big} px)`, checked: own === big, action: () => updateConfig({ cornerRadius: big }) });
  }
  if (small > 0 && small !== big) {
    cornerItems.push({ label: `${S.menu.cornersSmall} (${small} px)`, checked: own === small, action: () => updateConfig({ cornerRadius: small }) });
  }
  cornerItems.push({ label: `${S.menu.cornersSquare} (0 px)`, checked: own === 0, action: () => updateConfig({ cornerRadius: 0 }) });
  return [
    { label: S.menu.front, action: () => { invokeSafe('bring_widget_front', { id: state.id }).then((cfg) => { if (cfg && cfg.id === state.id) applyConfig(cfg); }); } },
    { label: S.menu.fit, action: () => { invokeSafe('fit_widget', { id: state.id }); } },
    // Voce rapida per sbloccare i widget importati con Locked=true dalla classica.
    { label: S.menu.locked, checked: !!c.locked, action: () => updateConfig({ locked: !c.locked }) },
    { sep: true },
    {
      label: S.menu.layout,
      sub: [
        { label: S.layouts.rows, checked: c.layout === 'rows', action: () => updateConfig({ layout: 'rows' }) },
        { label: S.layouts.cards, checked: c.layout === 'cards', action: () => updateConfig({ layout: 'cards' }) },
        { label: S.layouts.tiles, checked: c.layout === 'tiles', action: () => updateConfig({ layout: 'tiles' }) },
        { label: S.layouts.panel, checked: c.layout === 'panel', action: () => updateConfig({ layout: 'panel' }) },
        { label: S.layouts.panelgraph, checked: c.layout === 'panelgraph', action: () => updateConfig({ layout: 'panelgraph' }) },
      ],
    },
    {
      label: S.menu.graph,
      sub: [
        { label: S.styles.area, checked: c.graphStyle === 'area', action: () => updateConfig({ graphStyle: 'area' }) },
        { label: S.styles.line, checked: c.graphStyle === 'line', action: () => updateConfig({ graphStyle: 'line' }) },
        { label: S.styles.bars, checked: c.graphStyle === 'bars', action: () => updateConfig({ graphStyle: 'bars' }) },
        { label: S.styles.step, checked: c.graphStyle === 'step', action: () => updateConfig({ graphStyle: 'step' }) },
      ],
    },
    {
      label: S.menu.theme,
      sub: [
        { label: S.themes.system, checked: c.theme === 'system', action: () => updateConfig({ theme: 'system' }) },
        { label: S.themes.light, checked: c.theme === 'light', action: () => updateConfig({ theme: 'light' }) },
        { label: S.themes.dark, checked: c.theme === 'dark', action: () => updateConfig({ theme: 'dark' }) },
      ],
    },
    {
      label: S.menu.position,
      sub: [
        { label: S.menu.topmost, checked: !!c.topmost, action: () => updateConfig({ topmost: !c.topmost }) },
        { label: S.menu.keepDesktop, checked: !!c.keepOnDesktop, action: () => updateConfig({ keepOnDesktop: !c.keepOnDesktop }) },
        { sep: true },
        {
          label: S.menu.resetPos,
          action: () => {
            invokeSafe('reset_widget_position', { id: state.id }).then((cfg) => { if (cfg && cfg.id === state.id) applyConfig(cfg); });
          },
        },
      ],
    },
    { label: S.menu.corners, sub: cornerItems },
    { label: S.menu.hud, checked: isHud(), action: () => toggleHud() },
    { sep: true },
    { label: S.menu.hub, action: () => { invokeSafe('open_hub'); } },
    { label: S.menu.close, danger: true, action: () => { invokeSafe('close_widget', { id: state.id }); } },
  ];
}

function makeMenuItem(item, hasSub) {
  const btn = document.createElement('button');
  btn.type = 'button';
  btn.className = 'wv-menu-item' + (item.danger ? ' danger' : '');
  btn.setAttribute('role', 'menuitem');
  if (item.checked !== undefined) btn.setAttribute('aria-checked', item.checked ? 'true' : 'false');
  const mark = document.createElement('span');
  mark.className = 'wv-menu-mark';
  if (item.checked) mark.append(iconSpan('check'));
  const label = document.createElement('span');
  label.className = 'wv-menu-label';
  label.textContent = item.label;
  btn.append(mark, label);
  if (hasSub) {
    const arrow = document.createElement('span');
    arrow.className = 'wv-menu-arrow';
    arrow.append(iconSpan('chevron'));
    btn.append(arrow);
  }
  btn._action = item.action;
  return btn;
}

function buildMenuEl(items, isSub) {
  const menu = document.createElement('div');
  menu.className = 'wv-menu' + (isSub ? ' wv-menu-sub' : '');
  menu.setAttribute('role', 'menu');
  if (!isSub) menu.tabIndex = -1;
  for (const item of items) {
    if (item.sep) {
      const sep = document.createElement('div');
      sep.className = 'wv-menu-sep';
      sep.setAttribute('role', 'separator');
      menu.append(sep);
      continue;
    }
    if (Array.isArray(item.sub)) {
      const group = document.createElement('div');
      group.className = 'wv-menu-group';
      const btn = makeMenuItem(item, true);
      btn.setAttribute('aria-haspopup', 'menu');
      btn.setAttribute('aria-expanded', 'false');
      const sub = buildMenuEl(item.sub, true);
      group.append(btn, sub);
      menu.append(group);
    } else {
      const btn = makeMenuItem(item, false);
      menu.append(btn);
    }
  }
  return menu;
}

let subCloseTimer = 0;
let subBlurTimer = 0;

// Ogni apertura/chiusura del popup riceve un numero crescente: il backend applica solo
// l'operazione più recente (aperture e chiusure possono incrociarsi tra i due comandi).
function nextSubmenuSeq() {
  state.submenuSeq = (state.submenuSeq | 0) + 1;
  return state.submenuSeq;
}

function triggerOf(group) {
  for (const child of group.children) {
    if (child.classList && child.classList.contains('wv-menu-item')) return child;
  }
  return null;
}

function subOf(group) {
  for (const child of group.children) {
    if (child.classList && child.classList.contains('wv-menu-sub')) return child;
  }
  return null;
}

function closeSub(group, keepPopup) {
  if (!group) return;
  const sub = subOf(group);
  const btn = triggerOf(group);
  if (sub) sub.classList.remove('is-open');
  if (btn) btn.setAttribute('aria-expanded', 'false');
  // Il sottomenu del gruppo attivo vive in una finestra popup separata: chiudila.
  if (state.submenuGroup === group) {
    state.submenuGroup = null;
    state.submenuHover = false;
    state.submenuFocused = false;
    // `keepPopup`: si sta passando a un altro gruppo, il popup viene riusato subito da
    // `submenu_open`; chiuderlo qui potrebbe riuscire dopo l'apertura e nasconderlo.
    if (!keepPopup && invoke) invokeSafe('submenu_close', { seq: nextSubmenuSeq() });
  }
}

// Voci del sottomenu del gruppo (senza separatori, nell'ordine del DOM) → payload popup.
function submenuItemsOf(group) {
  const sub = subOf(group);
  const items = [];
  if (!sub) return items;
  for (const ch of sub.children) {
    if (ch.classList && ch.classList.contains('wv-menu-sep')) {
      items.push({ label: '', sep: true });
      continue;
    }
    if (!ch.classList || !ch.classList.contains('wv-menu-item')) continue;
    const lab = ch.querySelector('.wv-menu-label');
    items.push({ label: lab ? lab.textContent : '', checked: ch.getAttribute('aria-checked') === 'true' });
  }
  return items;
}

// Ancoraggio in pixel fisici dello schermo: bordi del menu principale e riga del gruppo.
async function submenuAnchor(menu, group) {
  const btn = triggerOf(group);
  const mr = menu.getBoundingClientRect();
  const gr = (btn || group).getBoundingClientRect();
  let ox = 0;
  let oy = 0;
  const scale = window.devicePixelRatio || 1;
  const cur = currentWindow();
  try {
    if (cur && typeof cur.outerPosition === 'function') {
      const p = await cur.outerPosition();
      if (p && Number.isFinite(Number(p.x)) && Number.isFinite(Number(p.y))) {
        ox = Number(p.x);
        oy = Number(p.y);
      }
    }
  } catch { /* posizione non disponibile: si usano le coordinate client */ }
  return {
    menuLeft: Math.round(ox + mr.left * scale),
    menuRight: Math.round(ox + mr.right * scale),
    groupTop: Math.round(oy + gr.top * scale),
  };
}

function scheduleSubClose() {
  clearTimeout(subCloseTimer);
  subCloseTimer = setTimeout(() => {
    if (state.submenuGroup && !state.submenuHover) closeSub(state.submenuGroup);
  }, 300);
}

// Scelta di una voce nel popup: l'indice è tra le voci senza separatori; l'azione è la
// stessa del modello di menu del widget (come un clic sulla voce nel menu).
function onSubmenuPick(p) {
  clearTimeout(subBlurTimer);
  const group = state.submenuGroup;
  const index = p && Number(p.index);
  let action = null;
  if (group && Number.isInteger(index)) {
    const sub = subOf(group);
    const items = sub ? [...sub.querySelectorAll('.wv-menu-item')] : [];
    const btn = items[index];
    if (btn && typeof btn._action === 'function') action = btn._action;
  }
  closeMenu(false);
  if (action) {
    try { action(); } catch (err) { console.error('[widget] menu', err); }
  }
}

function positionSub(group, sub) {
  const br = group.getBoundingClientRect();
  const sr = sub.getBoundingClientRect();
  const vw = window.innerWidth || document.documentElement.clientWidth || 1024;
  const vh = window.innerHeight || document.documentElement.clientHeight || 768;
  const M = 6;
  // A destra del menu se c'è spazio; altrimenti a sinistra; se nemmeno a sinistra
  // c'è spazio (finestra stretta) si sovrappone al menu restando dentro la finestra.
  let left = br.right;
  if (left + sr.width > vw - M) {
    const flipped = br.left - sr.width;
    left = flipped >= M ? flipped : Math.max(M, Math.min(br.left, vw - M - sr.width));
  }
  // Riallinea verticalmente per restare dentro la finestra.
  const top = Math.max(M, Math.min(br.top - 5, vh - M - sr.height));
  sub.style.left = Math.round(left - br.left) + 'px';
  sub.style.top = Math.round(top - br.top) + 'px';
}

async function openSub(group, focusFirst) {
  const sub = subOf(group);
  const btn = triggerOf(group);
  if (!sub || !btn) return;
  const parent = group.parentElement;
  if (parent) {
    for (const other of parent.children) {
      if (other !== group && other.classList && other.classList.contains('wv-menu-group')) closeSub(other, true);
    }
  }
  // Niente focus DOM: la finestra è WS_EX_NOACTIVATE e il menu si usa col mouse.
  void focusFirst;
  const menu = state.menuEl;
  const items = submenuItemsOf(group);
  if (!menu || !invoke || !items.length) {
    // Ripiego senza Tauri (nessuna finestra popup): sottomenu dentro il menu.
    sub.classList.add('is-open');
    btn.setAttribute('aria-expanded', 'true');
    positionSub(group, sub);
    return;
  }
  // Il sottomenu si apre in una finestra popup separata accanto al menu: dentro il
  // widget (316–326 px) non c'è spazio e si sovrapporrebbe al menu principale.
  btn.setAttribute('aria-expanded', 'true');
  const seq = nextSubmenuSeq();
  state.submenuGroup = group;
  state.submenuHover = false;
  state.submenuFocused = false;
  const anchor = await submenuAnchor(menu, group);
  if (state.submenuGroup !== group || state.menuEl !== menu) return;
  try {
    const cornerRadius = effectiveCornerRadius(state.config, state.widgetCornerRadius, state.cornerProfile);
    await invoke('submenu_open', { id: state.id, theme: resolvedTheme(), lang: state.language, items, anchor, seq, cornerRadius });
  } catch (err) {
    console.error('[widget] submenu_open', err);
    if (state.submenuGroup === group && state.menuEl === menu) {
      state.submenuGroup = null;
      sub.classList.add('is-open');
      positionSub(group, sub);
    }
  }
}

function levelItems(menu) {
  const out = [];
  for (const child of menu.children) {
    if (child.classList.contains('wv-menu-item')) out.push(child);
    else if (child.classList.contains('wv-menu-group')) {
      const b = triggerOf(child);
      if (b) out.push(b);
    }
  }
  return out;
}

function onMenuClick(e) {
  const menu = state.menuEl;
  if (!menu) return;
  const btn = e.target && e.target.closest ? e.target.closest('.wv-menu-item') : null;
  if (!btn || !menu.contains(btn)) return;
  const group = btn.parentElement && btn.parentElement.classList.contains('wv-menu-group') ? btn.parentElement : null;
  if (group) {
    const sub = subOf(group);
    if (sub) {
      if (state.submenuGroup === group || sub.classList.contains('is-open')) closeSub(group);
      else openSub(group, false);
      return;
    }
  }
  const action = btn._action;
  closeMenu(false);
  if (typeof action === 'function') {
    try { action(); } catch (err) { console.error('[widget] menu', err); }
  }
}

function onMenuKeyDown(e) {
  const active = document.activeElement;
  const menu = active && active.closest ? active.closest('.wv-menu') : null;
  if (!menu) return;
  const items = levelItems(menu);
  const idx = items.indexOf(active);
  switch (e.key) {
    case 'ArrowDown':
      e.preventDefault();
      if (items.length) items[(idx + 1 + items.length) % items.length].focus();
      break;
    case 'ArrowUp':
      e.preventDefault();
      if (items.length) items[(idx - 1 + items.length) % items.length].focus();
      break;
    case 'Home':
      e.preventDefault();
      if (items.length) items[0].focus();
      break;
    case 'End':
      e.preventDefault();
      if (items.length) items[items.length - 1].focus();
      break;
    case 'ArrowRight':
      if (idx >= 0 && items[idx].getAttribute('aria-haspopup') === 'menu') {
        e.preventDefault();
        openSub(items[idx].parentElement, true);
      }
      break;
    case 'ArrowLeft':
      if (menu.classList.contains('wv-menu-sub')) {
        e.preventDefault();
        const group = menu.parentElement;
        const trigger = triggerOf(group);
        closeSub(group);
        if (trigger) trigger.focus();
      }
      break;
    case 'Tab':
      closeMenu(false);
      break;
    default:
      break;
  }
}

function openMenu(x, y) {
  // In HUD il menu si apre solo su richiesta dell'hook (state.hudMenu).
  if ((isHud() && !state.hudMenu) || !document.body) return;
  closeMenu(false, true);
  state.submenuGroup = null;
  state.submenuHover = false;
  state.submenuFocused = false;
  const menu = buildMenuEl(menuModel(), false);
  document.body.append(menu);
  state.menuEl = menu;
  menu.addEventListener('click', onMenuClick);
  menu.addEventListener('keydown', onMenuKeyDown);
  for (const group of menu.querySelectorAll('.wv-menu-group')) {
    group.addEventListener('mouseenter', () => {
      clearTimeout(subCloseTimer);
      openSub(group, false);
    });
    group.addEventListener('mouseleave', () => {
      clearTimeout(subCloseTimer);
      scheduleSubClose();
    });
  }
  const vw = window.innerWidth || document.documentElement.clientWidth || 1024;
  const vh = window.innerHeight || document.documentElement.clientHeight || 768;
  const rect = menu.getBoundingClientRect();
  const left = Math.max(6, Math.min(x, vw - rect.width - 6));
  const top = Math.max(6, Math.min(y, vh - rect.height - 6));
  menu.style.left = Math.round(left) + 'px';
  menu.style.top = Math.round(top) + 'px';
  requestAnimationFrame(() => {
    if (state.menuEl === menu) menu.classList.add('is-open');
  });
  // Nessun focus() programmatico: vedi openSub.
}

function closeMenu(restoreFocus, keepHud) {
  clearTimeout(subCloseTimer);
  clearTimeout(subBlurTimer);
  state.submenuGroup = null;
  state.submenuHover = false;
  state.submenuFocused = false;
  // Il sottomenu è in una finestra popup separata: va nascosto con il menu.
  if (invoke) invokeSafe('submenu_close', { seq: nextSubmenuSeq() });
  const menu = state.menuEl;
  const wasHudMenu = state.hudMenu && !keepHud;
  if (menu) {
    state.menuEl = null;
    if (menu.parentNode) menu.parentNode.removeChild(menu);
    if (restoreFocus) {
      const root = rootEl();
      if (root) { try { root.focus({ preventScroll: true }); } catch { /* */ } }
    }
  }
  if (wasHudMenu) {
    // Menu aperto in HUD: alla chiusura ripristina il clic attraverso (lato backend) e
    // l'aspetto HUD (classe .hud, maniglia nascosta).
    state.hudMenu = false;
    invokeSafe('hud_menu_closed', { id: state.id });
    applyHud();
  }
}

// ------------------------------------------------------------------ azioni

async function updateConfig(patch) {
  if (!state.config || !invoke) return;
  // Si parte sempre dalla configurazione corrente e si invia l'oggetto completo.
  const next = { ...state.config, ...patch };
  try {
    const saved = await invoke('update_widget', { config: next });
    if (saved && saved.id === state.id) applyConfig(saved);
  } catch (e) {
    console.error('[widget] update_widget', e);
  }
}

async function toggleHud() {
  const next = !isHud();
  closeMenu(false);
  await updateConfig({ clickThrough: next });
  applyHud();
}

// "Adatta altezza": calcola l'altezza naturale del renderer e ridimensiona la finestra.
async function fitNow() {
  if (state.fitting || !state.view || !invoke) return;
  state.fitting = true;
  try {
    const width = Math.max(MIN_W, Math.round(window.innerWidth || (state.config && state.config.width) || 360));
    const needed = state.view.getRequiredHeight();
    const natural = Math.max(MIN_H, Math.ceil(Number.isFinite(needed) ? needed : 0));
    const height = Math.min(natural, workAreaHeight());
    const saved = await invoke('resize_widget', { id: state.id, width, height });
    if (saved && saved.id === state.id) applyConfig(saved);
  } catch (e) {
    console.error('[widget] resize_widget (fit)', e);
  } finally {
    state.fitting = false;
  }
}

// ------------------------------------------------------------------ maniglia di ridimensionamento

function createResizeHandle() {
  if (state.resize) return;
  const btn = document.createElement('button');
  btn.type = 'button';
  btn.className = 'wv-resize';
  btn.setAttribute('aria-label', T().resize);
  btn.title = T().resize;
  btn.append(iconSpan('resize'));
  btn.hidden = isHud() || !!(state.config && state.config.locked);
  btn.addEventListener('pointerdown', beginResize);
  document.body.append(btn);
  state.resize = btn;
}

function beginResize(e) {
  if (e.button !== 0 || isHud() || (state.config && state.config.locked) || !invoke) return;
  const handle = state.resize;
  if (!handle) return;
  e.preventDefault();
  e.stopPropagation();
  const startW = Math.round(window.innerWidth || (state.config && state.config.width) || 360);
  const startH = Math.round(window.innerHeight || (state.config && state.config.height) || 170);
  const startX = e.screenX;
  const startY = e.screenY;
  let lastW = startW;
  let lastH = startH;
  let sentW = startW;
  let sentH = startH;
  let timer = 0;
  let active = true;
  let seq = 0;

  const send = async () => {
    if (!invoke) return;
    sentW = lastW;
    sentH = lastH;
    const mine = ++seq;
    try {
      const saved = await invoke('resize_widget', { id: state.id, width: lastW, height: lastH });
      if (mine === seq && saved && saved.id === state.id) applyConfig(saved);
    } catch (err) {
      console.error('[widget] resize_widget', err);
    }
  };

  const schedule = () => {
    if (timer) return;
    timer = setTimeout(() => {
      timer = 0;
      if (active) send();
    }, 45);
  };

  const onMove = (ev) => {
    if (!active) return;
    const w = Math.max(MIN_W, Math.min(4000, Math.round(startW + (ev.screenX - startX))));
    const h = Math.max(MIN_H, Math.min(2000, Math.round(startH + (ev.screenY - startY))));
    if (w === lastW && h === lastH) return;
    lastW = w;
    lastH = h;
    schedule();
  };

  const cleanup = () => {
    clearTimeout(timer);
    window.removeEventListener('pointermove', onMove);
    window.removeEventListener('pointerup', onUp);
    window.removeEventListener('pointercancel', onCancel);
    try { handle.releasePointerCapture(e.pointerId); } catch { /* */ }
  };

  const onUp = () => {
    if (!active) return;
    active = false;
    cleanup();
    if (lastW !== sentW || lastH !== sentH) send();
  };

  const onCancel = () => {
    if (!active) return;
    active = false;
    cleanup();
  };

  try { handle.setPointerCapture(e.pointerId); } catch { /* */ }
  window.addEventListener('pointermove', onMove);
  window.addEventListener('pointerup', onUp);
  window.addEventListener('pointercancel', onCancel);
}

// Ridimensionamento dai bordi/angoli della finestra (10 px), come la classica
// (Root_MouseLeftButtonDown → EdgeAt/StartResize). La finestra non è ridimensionabile
// a livello di sistema (nessuna cornice nativa Tauri): il resize è tutto qui, 0–10 px;
// la maniglia in basso a destra resta un'alternativa. Quando il puntatore è sui
// bordi, oltre al cursore a freccia si accende il lato/angolo (data-resize-edge).
const EDGE_Z = 10;

function edgeMaskAt(x, y) {
  const w = window.innerWidth || 0;
  const h = window.innerHeight || 0;
  if (w < 80 || h < 80) return 0;
  let m = 0;
  if (x <= EDGE_Z) m |= 1;
  else if (x >= w - EDGE_Z) m |= 2;
  if (y <= EDGE_Z) m |= 4;
  else if (y >= h - EDGE_Z) m |= 8;
  return m;
}

function edgeCursor(mask) {
  const lr = (mask & 1) ? 1 : (mask & 2) ? 2 : 0;
  const tb = (mask & 4) ? 4 : (mask & 8) ? 8 : 0;
  if (lr && tb) return (lr === 1) === (tb === 4) ? 'nwse-resize' : 'nesw-resize';
  if (lr) return 'ew-resize';
  if (tb) return 'ns-resize';
  return '';
}

function edgeName(mask) {
  const lr = (mask & 1) ? 'w' : (mask & 2) ? 'e' : '';
  const tb = (mask & 4) ? 'n' : (mask & 8) ? 's' : '';
  return tb + lr;
}

function onRootPointerMove(e) {
  const root = rootEl();
  if (!root || state.edgeResize) return;
  if (isHud() || (state.config && state.config.locked)) {
    root.style.cursor = '';
    delete root.dataset.resizeEdge;
    return;
  }
  const target = e.target;
  if (target && target.closest && target.closest('button, a, input, textarea, select, .wv-menu, .wv-detail')) {
    root.style.cursor = '';
    delete root.dataset.resizeEdge;
    return;
  }
  const mask = edgeMaskAt(e.clientX, e.clientY);
  root.style.cursor = edgeCursor(mask);
  if (mask) root.dataset.resizeEdge = edgeName(mask);
  else delete root.dataset.resizeEdge;
}

function onRootPointerLeave() {
  const root = rootEl();
  if (root && !state.edgeResize) {
    root.style.cursor = '';
    delete root.dataset.resizeEdge;
  }
}

function onEdgePointerDown(e) {
  if (e.button !== 0 || isHud() || (state.config && state.config.locked) || !invoke || state.edgeResize) return;
  const target = e.target;
  if (target && target.closest && target.closest('button, a, input, textarea, select, [role="menu"], .wv-detail, .wv-menu')) return;
  const mask = edgeMaskAt(e.clientX, e.clientY);
  if (!mask) return;
  e.preventDefault();
  e.stopPropagation();
  startEdgeResize(e, mask);
}

function startEdgeResize(e, mask) {
  const root = rootEl();
  if (!root || !invoke) return;
  state.edgeResize = true;
  delete root.dataset.resizeEdge;
  root.style.cursor = edgeCursor(mask);
  const startW = Math.round(window.innerWidth || (state.config && state.config.width) || 360);
  const startH = Math.round(window.innerHeight || (state.config && state.config.height) || 170);
  const startScreenX = Math.round(window.screenX || 0);
  const startScreenY = Math.round(window.screenY || 0);
  const startX = e.screenX;
  const startY = e.screenY;
  const left = (mask & 1) !== 0;
  const right = (mask & 2) !== 0;
  const top = (mask & 4) !== 0;
  const bottom = (mask & 8) !== 0;
  let lastW = startW, lastH = startH, lastX = startScreenX, lastY = startScreenY;
  let sentW = startW, sentH = startH, sentX = startScreenX, sentY = startScreenY;
  let timer = 0;
  let active = true;
  let seq = 0;

  const send = async () => {
    if (!invoke) return;
    sentW = lastW;
    sentH = lastH;
    sentX = lastX;
    sentY = lastY;
    const mine = ++seq;
    const args = { id: state.id, width: lastW, height: lastH };
    // Solo i bordi sinistro/superiore spostano la finestra; gli altri cambiano solo la dimensione.
    if (left) args.x = lastX;
    if (top) args.y = lastY;
    try {
      const saved = await invoke('resize_widget', args);
      if (mine === seq && saved && saved.id === state.id) applyConfig(saved);
    } catch (err) {
      console.error('[widget] resize_widget (edge)', err);
    }
  };

  const schedule = () => {
    if (timer) return;
    timer = setTimeout(() => { timer = 0; if (active) send(); }, 45);
  };

  const onMove = (ev) => {
    if (!active) return;
    const dx = ev.screenX - startX;
    const dy = ev.screenY - startY;
    let w = startW, h = startH, x = startScreenX, y = startScreenY;
    if (right) w = startW + dx;
    if (bottom) h = startH + dy;
    if (left) { w = startW - dx; x = startScreenX + dx; }
    if (top) { h = startH - dy; y = startScreenY + dy; }
    if (left && w < MIN_W) { x = startScreenX + (startW - MIN_W); w = MIN_W; }
    if (top && h < MIN_H) { y = startScreenY + (startH - MIN_H); h = MIN_H; }
    w = Math.round(w);
    h = Math.round(h);
    if (right) w = Math.max(MIN_W, Math.min(4000, w));
    if (bottom) h = Math.max(MIN_H, Math.min(2000, h));
    if (w === lastW && h === lastH && x === lastX && y === lastY) return;
    lastW = w; lastH = h; lastX = x; lastY = y;
    schedule();
  };

  const cleanup = () => {
    clearTimeout(timer);
    window.removeEventListener('pointermove', onMove);
    window.removeEventListener('pointerup', onUp);
    window.removeEventListener('pointercancel', onCancel);
    try { root.releasePointerCapture(e.pointerId); } catch { /* */ }
  };

  const finish = () => {
    active = false;
    cleanup();
    state.edgeResize = false;
    root.style.cursor = '';
    delete root.dataset.resizeEdge;
  };
  const onUp = () => {
    if (!active) return;
    finish();
    if (lastW !== sentW || lastH !== sentH || lastX !== sentX || lastY !== sentY) send();
  };
  const onCancel = () => { if (active) finish(); };

  try { root.setPointerCapture(e.pointerId); } catch { /* */ }
  window.addEventListener('pointermove', onMove);
  window.addEventListener('pointerup', onUp);
  window.addEventListener('pointercancel', onCancel);
}

// ------------------------------------------------------------------ eventi finestra / documento

function onRootPointerDown(e) {
  if (e.button !== 0) return;
  if (state.edgeResize) return;
  if (isHud() || (state.config && state.config.locked)) return;
  const target = e.target;
  if (!target || !target.closest) return;
  if (target.closest('button, a, input, textarea, select, [role="menu"], .wv-detail, .wv-resize')) return;
  // Se il bersaglio ha già data-tauri-drag-region lo gestisce Tauri; altrimenti trasciniamo via JS.
  if (target.hasAttribute && target.hasAttribute('data-tauri-drag-region')) return;
  const w = currentWindow();
  if (w && typeof w.startDragging === 'function') {
    e.preventDefault();
    Promise.resolve(w.startDragging()).catch((err) => console.error('[widget] startDragging', err));
  }
}

function onContextMenu(e) {
  if (e.target && e.target.closest && e.target.closest('.wv-menu')) {
    e.preventDefault();
    return;
  }
  e.preventDefault();
  if (isHud() && !state.hudMenu) return;
  if (state.view && typeof state.view.closePopups === 'function') state.view.closePopups();
  if (!state.hudMenu) closeMenu(false);
  openMenu(e.clientX, e.clientY);
}

function onDocPointerDownCapture(e) {
  const menu = state.menuEl;
  if (menu && !menu.contains(e.target)) closeMenu(false);
}

function onDocKeyDownCapture(e) {
  if (e.key !== 'Escape') return;
  if (state.menuEl) {
    e.preventDefault();
    e.stopPropagation();
    closeMenu(true);
  }
}

function onWindowResize() {
  closeMenu(false);
}

function onSystemThemeChange() {
  applyWindowTheme();
}

// ------------------------------------------------------------------ eventi Tauri

function onMetrics(snapshot) {
  if (!snapshot || typeof snapshot !== 'object') return;
  state.pendingSnapshot = snapshot;
  if (state.raf) return;
  state.raf = requestAnimationFrame(() => {
    state.raf = 0;
    const next = state.pendingSnapshot;
    state.pendingSnapshot = null;
    if (!next || !state.view) return;
    state.snapshot = next;
    state.view.setSnapshot(next);
  });
}

function onPreferences(prefs) {
  if (!prefs || typeof prefs !== 'object') return;
  state.reduceMotion = !!prefs.reduceMotion;
  document.documentElement.classList.toggle('reduce-motion', state.reduceMotion);
  state.widgetCornerRadius = normalizeGlobalCorner(prefs.widgetCornerRadius);
  applyCornerRadius();
  const lang = prefs.language === 'en' ? 'en' : 'it';
  if (lang !== state.language) {
    state.language = lang;
    document.documentElement.lang = lang;
    if (state.view) state.view.setLanguage(lang);
    if (state.resize) {
      state.resize.setAttribute('aria-label', T().resize);
      state.resize.title = T().resize;
    }
    closeMenu(false);
  }
}

async function setupEvents() {
  if (!listen) return;
  // Eventi di finestra (non broadcast): il backend usa `emit_to(webview_window(label))`,
  // quindi il listener va registrato sul target della propria WebViewWindow.
  const winTarget = { target: { kind: 'WebviewWindow', label: 'widget-' + state.id } };
  const on = async (name, handler, ownWindow) => {
    try {
      const un = await listen(name, (ev) => handler(ev && ev.payload), ownWindow ? winTarget : undefined);
      if (typeof un === 'function') state.unlisten.push(un);
    } catch (e) {
      console.error('[widget] listen ' + name, e);
    }
  };
  await on('metrics', onMetrics);
  await on('ai-updated', (ai) => {
    state.ai = ai && typeof ai === 'object' ? ai : {};
    if (state.view) state.view.setAi(state.ai);
  });
  await on('ai-refreshing', (flag) => {
    state.refreshing = !!flag;
    if (state.view && typeof state.view.setAiRefreshing === 'function') state.view.setAiRefreshing(state.refreshing);
  });
  await on('widget-config', (cfg) => {
    if (cfg && cfg.id === state.id) applyConfig(cfg);
  });
  await on('fit-request', () => { fitNow(); }, true);
  await on('backdrop-applied', (p) => {
    if (!p || p.id === undefined || p.id === state.id) {
      state.backdropApplied = !!(p && p.applied !== false);
      applySurface();
    }
  }, true);
  await on('preferences-changed', onPreferences);
  await on('corner-profile-changed', (p) => {
    state.cornerProfile = normalizeCornerProfile(p);
    applyCornerRadius();
  });
  // Menu contestuale in HUD: l'hook globale (tasto destro su widget in clic attraverso)
  // sospende il clic attraverso, apre il menu e lo richiude/ripristina.
  await on('hud-menu-open', (p) => {
    if (!isHud()) return;
    state.hudMenu = true;
    applyHud();
    openMenu(Number(p && p.x) || 0, Number(p && p.y) || 0);
  }, true);
  await on('hud-menu-close', () => { closeMenu(false); }, true);
  // Sottomenu in finestra popup separata: voce scelta, passaggio del puntatore, chiusura.
  await on('submenu-pick', (p) => { onSubmenuPick(p); }, true);
  await on('submenu-hover', (p) => {
    state.submenuHover = !!(p && p.inside);
    if (state.submenuHover) {
      clearTimeout(subCloseTimer);
      clearTimeout(subBlurTimer);
    } else if (state.submenuGroup) {
      scheduleSubClose();
    }
  }, true);
  // Focus del popup: quando il popup si mostra lo prende (il widget va in blur) e il menu
  // deve restare aperto; quando il focus esce dal popup senza tornare al widget (clic su
  // desktop/altra finestra) si chiude, con un attimo di margine per un eventuale clic su
  // una voce del menu principale (il focus torna al widget e lì lo gestisce il clic).
  await on('submenu-focus', (p) => {
    const focused = !!(p && p.focused);
    state.submenuFocused = focused;
    if (focused) {
      clearTimeout(subBlurTimer);
      clearTimeout(subCloseTimer);
      return;
    }
    if (!state.menuEl || !state.submenuGroup) return;
    if (document.hasFocus()) return;
    clearTimeout(subBlurTimer);
    subBlurTimer = setTimeout(() => {
      if (!state.menuEl || !state.submenuGroup || state.submenuFocused) return;
      if (document.hasFocus()) return;
      closeMenu(false);
    }, 140);
  }, true);
  // Esc nel popup: chiusura immediata di menu e sottomenu.
  await on('submenu-dismiss', () => { if (state.menuEl) closeMenu(false); }, true);
  // Lo stato HUD vive in config.clickThrough: ogni widget riceve il proprio
  // `widget-config` quando la hotkey/tray cambiano il clic attraverso.
}

// ------------------------------------------------------------------ bootstrap

async function boot() {
  // Tema iniziale prima del mount per evitare un lampo chiaro/scuro.
  document.documentElement.dataset.theme = mqLight && mqLight.matches ? 'light' : 'dark';
  if (!invoke || !listen) {
    fallback(T().fallbackNoTauri);
    return;
  }
  let data;
  try {
    data = await invoke('get_widget', { id: state.id });
  } catch (e) {
    console.error('[widget] get_widget', e);
    fallback(T().fallbackLoad);
    return;
  }
  const cfg = data && data.config;
  if (!cfg || typeof cfg !== 'object') {
    fallback(T().fallbackConfig);
    return;
  }
  state.config = cfg;
  state.snapshot = data.snapshot && typeof data.snapshot === 'object' ? data.snapshot : {};
  state.ai = data.ai && typeof data.ai === 'object' ? data.ai : {};
  state.language = data.language === 'en' ? 'en' : 'it';
  state.hudActive = !!data.hudActive;
  state.backdropApplied = data.backdropApplied !== undefined ? !!data.backdropApplied : true;
  state.widgetCornerRadius = normalizeGlobalCorner(data.widgetCornerRadius);
  state.cornerProfile = normalizeCornerProfile(data.cornerProfile);
  applyCornerRadius();
  document.documentElement.lang = state.language;

  state.view = createWidgetView({
    preview: false,
    onRefreshAi: () => { if (!state.refreshing) invokeSafe('refresh_ai'); },
  });
  state.view.mount(mountEl, {
    config: cfg,
    snapshot: state.snapshot,
    history: data.history || {},
    ai: state.ai,
    language: state.language,
  });

  // maniglia + listener
  createResizeHandle();
  winEl.addEventListener('mousedown', onRootPointerDown);
  winEl.addEventListener('pointermove', onRootPointerMove);
  winEl.addEventListener('pointerleave', onRootPointerLeave);
  winEl.addEventListener('pointerdown', onEdgePointerDown, true);
  document.addEventListener('contextmenu', onContextMenu);
  document.addEventListener('pointerdown', onDocPointerDownCapture, true);
  document.addEventListener('keydown', onDocKeyDownCapture, true);
  window.addEventListener('resize', onWindowResize);
  window.addEventListener('blur', () => {
    if (state.menuEl && state.submenuGroup) {
      // Il popup del sottomenu è un'altra finestra e, mostrandosi, prende il focus: il
      // blur del widget non deve chiudere il menu. Si concede un attimo; se il popup non
      // ha preso il focus (o il focus è andato altrove) si chiude.
      clearTimeout(subBlurTimer);
      subBlurTimer = setTimeout(async () => {
        if (!state.menuEl) return;
        if (state.submenuGroup && state.submenuFocused) return;
        // Rete di sicurezza: il popup potrebbe aver preso il focus a livello di sistema
        // senza che il suo documento lo abbia segnalato; si chiede al backend.
        if (state.menuEl && state.submenuGroup) {
          const hf = await invokeSafe('submenu_has_focus');
          if (!state.menuEl) return;
          if (hf === true) { state.submenuFocused = true; return; }
        }
        closeMenu(false);
      }, 160);
      return;
    }
    closeMenu(false);
  });
  if (mqLight && mqLight.addEventListener) mqLight.addEventListener('change', onSystemThemeChange);
  window.addEventListener('beforeunload', () => {
    state.unlisten.forEach((fn) => { try { fn(); } catch { /* */ } });
    state.unlisten = [];
  });

  applyWindowTheme();
  state.structureKey = structureKey(cfg);
  state.booted = true;
  await setupEvents();
  scheduleAutoGrow();
}

boot().catch((e) => {
  console.error('[widget] boot', e);
  fallback(T().fallbackLoad);
});
