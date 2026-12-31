// Finestra popup del sottomenu del menu contestuale.
// Riceve le voci dal widget (`submenu-set` o `submenu_state` al caricamento), si fa
// posizionare dal backend accanto al menu principale (`submenu_fit`) e rimanda l'indice
// della voce scelta (`submenu_pick`); il widget esegue l'azione del proprio menu.

const tauri = window.__TAURI__ || null;
const invoke = tauri && tauri.core && typeof tauri.core.invoke === 'function'
  ? tauri.core.invoke.bind(tauri.core)
  : null;
const el = document.getElementById('submenu');

const CHECK_SVG = '<svg viewBox="0 0 16 16" aria-hidden="true" focusable="false" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round"><path d="M3.4 8.4 6.5 11.4 12.6 4.7"/></svg>';

function call(name, args) {
  if (!invoke) return Promise.resolve(null);
  return Promise.resolve(invoke(name, args || {})).catch((e) => {
    console.error('[submenu] ' + name, e);
    return null;
  });
}

function render(data) {
  if (!data || !Array.isArray(data.items) || !data.items.length) {
    el.hidden = true;
    return;
  }
  document.documentElement.dataset.theme = data.theme === 'light' ? 'light' : 'dark';
  document.documentElement.lang = data.lang === 'en' ? 'en' : 'it';
  // Stesso raggio del widget proprietario (la finestra popup è arrotondata da DWM
  // con la stessa preferenza): il pannello non deve creare un secondo arco interno.
  const corner = Number(data.cornerRadius);
  document.documentElement.style.setProperty('--wv-radius', (Number.isFinite(corner) ? Math.max(0, Math.round(corner)) : 8) + 'px');
  el.innerHTML = '';
  let itemIndex = 0;
  for (const item of data.items) {
    if (item.sep) {
      const sep = document.createElement('div');
      sep.className = 'wv-menu-sep';
      sep.setAttribute('role', 'separator');
      el.append(sep);
      continue;
    }
    const index = itemIndex++;
    const btn = document.createElement('button');
    btn.type = 'button';
    btn.className = 'wv-menu-item';
    btn.setAttribute('role', 'menuitem');
    if (item.checked) {
      btn.setAttribute('aria-checked', 'true');
      const mark = document.createElement('span');
      mark.className = 'wv-menu-mark';
      const ico = document.createElement('span');
      ico.className = 'wv-ico';
      ico.innerHTML = CHECK_SVG;
      mark.append(ico);
      btn.append(mark);
    } else {
      const mark = document.createElement('span');
      mark.className = 'wv-menu-mark';
      btn.append(mark);
    }
    const label = document.createElement('span');
    label.className = 'wv-menu-label';
    label.textContent = item.label || '';
    btn.append(label);
    btn.addEventListener('click', (e) => {
      e.preventDefault();
      e.stopPropagation();
      call('submenu_pick', { index });
    });
    el.append(btn);
  }
  el.hidden = false;
  // Il pannello è pronto: il backend lo posiziona accanto al menu e mostra la finestra.
  requestAnimationFrame(() => {
    const w = Math.ceil(el.offsetWidth);
    const h = Math.ceil(el.offsetHeight);
    if (w > 0 && h > 0) call('submenu_fit', { width: w, height: h });
  });
}

document.addEventListener('mouseenter', () => { call('submenu_hover', { inside: true }); });
document.addEventListener('mouseleave', () => { call('submenu_hover', { inside: false }); });
// Il focus del popup viene comunicato al widget: mostrandosi il popup lo riceve (il
// widget va in blur), e il widget non deve chiudere il menu per questo. Quando il focus
// esce davvero (clic sul desktop o su un'altra finestra) il widget chiude menu e popup.
window.addEventListener('focus', () => { call('submenu_focus', { focused: true }); });
window.addEventListener('blur', () => { call('submenu_focus', { focused: false }); });
window.addEventListener('keydown', (e) => {
  if (e.key === 'Escape') {
    e.preventDefault();
    call('submenu_dismiss');
  }
});

async function boot() {
  if (!invoke) return;
  try {
    if (tauri.event && typeof tauri.event.listen === 'function') {
      await tauri.event.listen('submenu-set', (ev) => render(ev && ev.payload));
    }
  } catch (e) {
    console.error('[submenu] listen', e);
  }
  const st = await call('submenu_state');
  if (st) render(st);
}

boot();
