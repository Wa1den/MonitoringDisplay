import {Computer, spectrum} from './sim.js';
import {VARIANTS, widgets} from './variants.js';

const PANEL = window.PANEL_STRINGS;   // подписи панели из Loc.cs, кладёт build.py
const UI = {
  ru: {title: 'MonitoringDisplay: живое демо', download: 'Скачать', prev: 'Предыдущий вариант', next: 'Следующий вариант', pager: 'Варианты панели',
    note: 'Это примеры раскладок и размещения виджетов на них.', panel: 'Панель мониторинга',
    full: 'На весь экран', fullTip: 'Показать раскладку на весь экран', exit: 'Выйти из полного экрана'},
  en: {title: 'MonitoringDisplay: live demo', download: 'Download', prev: 'Previous variant', next: 'Next variant', pager: 'Panel variants',
    note: 'These are examples of layouts and of widgets placed on them.', panel: 'Monitoring panel',
    full: 'Full screen', fullTip: 'Show this layout on the whole screen', exit: 'Leave full screen'},
};

const $ = id => document.getElementById(id);
const frame = $('panel'), device = $('device'), stage = $('stage'), pager = $('pager');
const still = matchMedia('(prefers-reduced-motion: reduce)');

// хранилище бывает закрыто настройками браузера
const store = {get: k => { try { return localStorage.getItem(k); } catch { return null; } }, set: (k, v) => { try { localStorage.setItem(k, v); } catch {} }};
let lang = new URLSearchParams(location.search).get('lang') || store.get('lang') || (navigator.language || '').slice(0, 2);
if (!UI[lang]) lang = 'en';

let at = VARIANTS.findIndex(v => '#' + v.id === location.hash);
// на телефоне горизонтальная панель мелкая, первым показывается вертикальный вариант
if (at < 0) at = innerHeight > innerWidth ? VARIANTS.findIndex(v => v.id === 'portrait') : 0;

const idle = new Computer(false), game = new Computer(true);
let ready = false, shownAt = performance.now(), swap = 0;

const post = m => { if (ready) frame.contentWindow.postMessage(m, '*'); };

/// Музыка для виджета по условию: десять секунд тишины, двадцать секунд плеер.
const music = () => (performance.now() - shownAt) / 1000 % 30 >= 10;

function send(full){
  const v = VARIANTS[at], {s, hist} = (v.game ? game : idle).snapshot(lang, music());
  post({hist});
  if (!full){ post({s}); return; }
  const screen = v.grid, places = v.slots.map(x => Array.isArray(x) ? {m: x[0], t: x.slice(1)} : {m: x, t: []});
  post({T: PANEL[lang]});
  post({s, L: {main: places, game: places}, G: {zoom: 100, header: screen.header, screens: {main: screen, game: screen}},
    W: widgets(v.colors, v.options), FX: {glow: true, spot: true, eq: !still.matches}});
}

const isFull = () => document.body.classList.contains('full');

/// Панель вписывается в свободное место; страница внутри сама подгоняет сцену под размер кадра.
/// Во весь экран она занимает его целиком, как в программе. Раскладка другой формы, например
/// 9:16 на широком мониторе, остаётся в своих пропорциях.
function fit(){
  const g = VARIANTS[at].grid, w = stage.clientWidth, h = stage.clientHeight, k = Math.min(w / g.w, h / g.h);
  if (isFull() && Math.abs(Math.log(w / h / (g.w / g.h))) < Math.log(1.5)){
    device.style.width = w + 'px';
    device.style.height = h + 'px';
    return;
  }
  device.style.width = Math.floor(g.w * k) + 'px';
  device.style.height = Math.floor(g.h * k) + 'px';
}

function caption(){
  const v = VARIANTS[at], ui = UI[lang];
  document.documentElement.lang = lang;
  document.title = ui.title;
  $('title').textContent = v.title[lang];
  $('text').textContent = v.text[lang];
  $('note').textContent = ui.note;
  $('download').textContent = ui.download;
  $('prev').ariaLabel = $('prev').title = ui.prev;
  $('next').ariaLabel = $('next').title = ui.next;
  $('full').lastElementChild.textContent = ui.full;
  $('full').ariaLabel = $('full').title = ui.fullTip;
  $('exit').ariaLabel = $('exit').title = ui.exit;
  pager.ariaLabel = ui.pager;
  frame.title = ui.panel + ': ' + v.title[lang];
  document.querySelectorAll('[data-lang]').forEach(b => b.setAttribute('aria-pressed', b.dataset.lang === lang));
  [...pager.children].forEach((b, i) => {
    b.ariaLabel = b.title = VARIANTS[i].title[lang];
    if (i === at) b.setAttribute('aria-current', 'true'); else b.removeAttribute('aria-current');
  });
}

/// Лента миниатюр прокручивается так, чтобы текущая стояла посередине.
function reveal(behavior){
  const b = pager.children[at];
  pager.scrollTo({left: b.offsetLeft - (pager.clientWidth - b.offsetWidth) / 2, behavior});
}

function go(i){
  at = (i + VARIANTS.length) % VARIANTS.length;
  shownAt = performance.now();
  history.replaceState(null, '', '#' + VARIANTS[at].id);
  caption();
  reveal(still.matches ? 'auto' : 'smooth');
  // форма и раскладка меняются, пока панель погашена
  device.classList.add('off');
  clearTimeout(swap);
  swap = setTimeout(() => { fit(); send(true); setTimeout(() => device.classList.remove('off'), 60); }, still.matches ? 0 : 180);
}

// кнопка варианта — его сетка в миниатюре
VARIANTS.forEach((v, i) => {
  const b = document.createElement('button'), m = document.createElement('span'), g = v.grid, k = Math.min(58 / g.w, 36 / g.h);
  b.type = 'button';
  m.className = 'mini';
  m.style.cssText = `width:${Math.round(g.w * k)}px;height:${Math.round(g.h * k)}px;grid-template-columns:repeat(${g.cols},1fr);grid-template-rows:repeat(${g.rows},1fr)`;
  g.places.forEach(p => { const c = document.createElement('i'); c.style.gridArea = `span ${p.r} / span ${p.c}`; m.append(c); });
  b.append(m);
  b.onclick = () => go(i);
  pager.append(b);
});

$('prev').onclick = () => go(at - 1);
$('next').onclick = () => go(at + 1);
document.querySelectorAll('[data-lang]').forEach(b => b.onclick = () => { lang = b.dataset.lang; store.set('lang', lang); caption(); send(true); });
addEventListener('keydown', e => {
  if (e.altKey || e.ctrlKey || e.metaKey) return;
  if (e.key === 'ArrowLeft') go(at - 1);
  else if (e.key === 'ArrowRight') go(at + 1);
  else if (e.key === 'Escape' && isFull()) leave();
});
addEventListener('hashchange', () => { const i = VARIANTS.findIndex(v => '#' + v.id === location.hash); if (i >= 0 && i !== at) go(i); });

let sleep = 0;
function wake(){
  document.body.classList.add('awake');
  clearTimeout(sleep);
  sleep = setTimeout(() => document.body.classList.remove('awake'), 2500);
}

/// Если браузер не даёт полный экран, как Safari на iPhone, панель занимает всю страницу.
function enter(){
  document.body.classList.add('full');
  wake();
  fit();
  document.documentElement.requestFullscreen?.().catch(() => {});
}

function leave(){
  if (!isFull()) return;
  document.body.classList.remove('full', 'awake');
  clearTimeout(sleep);
  if (document.fullscreenElement) document.exitFullscreen().catch(() => {});
  fit();
  reveal('auto');
  $('full').focus({preventScroll: true});
}

$('full').onclick = enter;
$('exit').onclick = leave;
document.addEventListener('fullscreenchange', () => { if (!document.fullscreenElement) leave(); });
for (const type of ['pointermove', 'pointerdown']) addEventListener(type, () => { if (isFull()) wake(); });

// перелистывание пальцем: поверх кадра лежит прозрачный слой, сам кадр касаний не отдаёт
let start = null;
stage.addEventListener('pointerdown', e => { if (e.pointerType !== 'mouse') start = {x: e.clientX, y: e.clientY}; });
stage.addEventListener('pointerup', e => {
  if (!start) return;
  const dx = e.clientX - start.x, dy = e.clientY - start.y;
  start = null;
  if (Math.abs(dx) > 40 && Math.abs(dx) > Math.abs(dy) * 1.5) go(at + (dx < 0 ? 1 : -1));
});
stage.addEventListener('pointercancel', () => start = null);

new ResizeObserver(fit).observe(stage);

addEventListener('message', e => {
  if (e.source !== frame.contentWindow || e.data !== 'ready') return;
  ready = true;
  send(true);
  device.classList.remove('off');
});

setInterval(() => { if (document.hidden) return; idle.step(); game.step(); send(false); }, 1000);
setInterval(() => {
  const v = VARIANTS[at];
  if (document.hidden || still.matches) return;
  if (v.slots.includes('player') || v.slots.some(x => Array.isArray(x) && x.includes('player')) && music()) post({eq: spectrum(performance.now() / 1000)});
}, 33);

caption();
fit();
reveal('auto');
// кадр мог загрузиться раньше этого скрипта, поэтому адрес ставится здесь
frame.src = 'panel/index.html';
