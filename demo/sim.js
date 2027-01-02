// Выдуманный компьютер: раз в секунду отдаёт те же значения, что Host.cs собирает с датчиков.
// Названия ключей те же, поэтому страница панели работает без правок.

const HISTORY = 600, FRAMES = 150, FPS_HISTORY = 300;
const CHARTED = ['cpu.load', 'gpu.load', 'cpu.temp', 'gpu.temp', 'net.down', 'net.up', 'ram.pct', 'vram.pct', 'ram.temp', 'vram.temp'];
const EQ_BANDS = 28;

const rnd = (a, b) => a + Math.random() * (b - a);
const clamp = (v, a, b) => Math.min(b, Math.max(a, v));
const pick = list => list[Math.floor(Math.random() * list.length)];

/// Значение, которое бродит вокруг цели: цель время от времени меняется, шум небольшой.
class Walk {
  constructor(min, max, {inertia = .12, noise = .03, hold = [8, 30]} = {}){
    Object.assign(this, {min, max, inertia, noise, hold, left: 0});
    this.value = this.goal = rnd(min, max);
  }
  next(){
    if (--this.left <= 0){ this.goal = rnd(this.min, this.max); this.left = rnd(...this.hold); }
    const span = this.max - this.min;
    this.value += (this.goal - this.value) * this.inertia + rnd(-1, 1) * span * this.noise;
    return this.value = clamp(this.value, this.min, this.max);
  }
}

const TRACKS = [
  {title: {ru: 'Белый ветер', en: 'White Wind'}, artist: {ru: 'Тихая гавань', en: 'Quiet Harbour'}, dur: 214, color: '#4fa3d9', cover: '../covers/1.svg'},
  {title: {ru: 'Огни порта', en: 'Port Lights'}, artist: {ru: 'Последний трамвай', en: 'The Last Tram'}, dur: 187, color: '#e0774a', cover: '../covers/2.svg'},
  {title: {ru: 'Ясное утро', en: 'Slow Dawn'}, artist: {ru: 'Оранжерея', en: 'Glasshouse'}, dur: 243, color: '#9a7be0', cover: '../covers/3.svg'},
];

const PROCS = [
  {n: {ru: 'Рендер видео', en: 'Video render'}, c: 14, m: 3900}, {n: {ru: 'Браузер', en: 'Browser'}, c: 6, m: 4700},
  {n: {ru: 'Редактор кода', en: 'Code editor'}, c: 4, m: 2300}, {n: {ru: 'Мессенджер', en: 'Messenger'}, c: 1.6, m: 820},
  {n: {ru: 'Плеер', en: 'Music player'}, c: 1.2, m: 460}, {n: {ru: 'Синхронизация', en: 'Cloud sync'}, c: .9, m: 380},
  {n: {ru: 'Почта', en: 'Mail'}, c: .6, m: 610}, {n: {ru: 'Проводник', en: 'File manager'}, c: .5, m: 290},
  {n: {ru: 'Заметки', en: 'Notes'}, c: .3, m: 340}, {n: {ru: 'Резервная копия', en: 'Backup'}, c: .2, m: 150},
];

const SESSIONS = [
  {ru: 'Поиск утечки памяти', en: 'Memory leak hunt'}, {ru: 'Тесты для корзины', en: 'Cart tests'},
  {ru: 'Обновление зависимостей', en: 'Dependency update'}, {ru: 'Описание API', en: 'API docs'}, {ru: 'Тёмная тема', en: 'Dark theme'},
];

export class Computer {
  /// game — идёт игра: нагрузка выше, есть кадры.
  constructor(game){
    this.game = game;
    this.w = {
      cpuLoad: game ? new Walk(38, 66) : new Walk(6, 42),
      gpuLoad: game ? new Walk(88, 99, {noise: .08}) : new Walk(3, 34),
      fps: new Walk(118, 158, {noise: .06}),
      ram: new Walk(game ? 19 : 13, game ? 22 : 17, {inertia: .02, noise: .004}),
      vram: new Walk(game ? 10 : 3, game ? 12.5 : 4.6, {inertia: .03, noise: .005}),
      down: new Walk(0, 1, {inertia: .25, hold: [5, 25]}),
      up: new Walk(30, 420, {inertia: .3}),
      ping: new Walk(11, 24, {noise: .15}),
      disks: [0, 1, 2, 3].map(() => [new Walk(0, 1, {inertia: .3, hold: [4, 20]}), new Walk(0, 1, {inertia: .3, hold: [4, 20]})]),
    };
    this.cpuTemp = game ? 68 : 48; this.gpuTemp = game ? 66 : 41;
    this.ramTemp = game ? 47 : 42;
    this.hist = Object.fromEntries(CHARTED.map(k => [k, []]));
    this.frames = []; this.fpsHist = [];
    this.q = 0;
    this.track = 0; this.pos = 41; this.time = 0;
    this.h5 = 37; this.wk = 52;
    this.sessions = SESSIONS.map((name, i) => ({name, state: i === 0 ? 'busy' : i === 1 ? 'waiting' : 'idle', sec: [140, 260, 1500, 4300, 9100][i], left: rnd(12, 40)}));
    this.procs = PROCS.map(p => ({...p, w: new Walk(p.c * .5, p.c * 1.7, {inertia: .3})}));
    for (let i = 0; i < HISTORY; i++) this.step();
  }

  step(){
    const w = this.w, v = {};
    v['cpu.load'] = w.cpuLoad.next();
    v['gpu.load'] = w.gpuLoad.next();
    // температура догоняет нагрузку с запозданием, как у настоящего кулера
    this.cpuTemp += (40 + v['cpu.load'] * .52 - this.cpuTemp) * .06 + rnd(-.4, .4);
    this.gpuTemp += (36 + v['gpu.load'] * .34 - this.gpuTemp) * .04 + rnd(-.2, .2);
    this.ramTemp += (40 + v['cpu.load'] * .12 - this.ramTemp) * .02;
    v['cpu.temp'] = this.cpuTemp; v['cpu.ccd'] = this.cpuTemp + 5;
    v['gpu.temp'] = this.gpuTemp; v['gpu.hot'] = this.gpuTemp + 9;
    v['cpu.clock'] = 4.2 + v['cpu.load'] * .009 + rnd(-.04, .04);
    v['gpu.clock'] = .9 + v['gpu.load'] * .017 + rnd(-.02, .02);
    v['cpu.power'] = 24 + v['cpu.load'] * 1.05 + rnd(-2, 2);
    v['gpu.power'] = 26 + v['gpu.load'] * 2.5 + rnd(-4, 4);
    v['cpu.fan'] = 620 + this.cpuTemp * 7; v['gpu.fan'] = this.gpuTemp < 45 ? 0 : 500 + this.gpuTemp * 13;
    v['ram.used'] = w.ram.next(); v['ram.total'] = 32; v['ram.pct'] = v['ram.used'] / .32;
    v['ram.temp'] = this.ramTemp;
    v['vram.used'] = w.vram.next(); v['vram.total'] = 16; v['vram.pct'] = v['vram.used'] / .16;
    v['vram.temp'] = this.gpuTemp + 6; v['vram.volt'] = .78 + v['gpu.load'] * .0029;
    v['net.down'] = 40 + 7400 * w.down.next() ** 3; v['net.up'] = w.up.next();
    v['net.ping'] = Math.round(w.ping.next()); v['net.pinging'] = true;
    w.disks.forEach(d => d.forEach(x => x.next()));
    for (const k of CHARTED){ this.hist[k].push(v[k]); if (this.hist[k].length > HISTORY) this.hist[k].shift(); }

    if (this.game){
      const fps = w.fps.next();
      for (let i = 0; i < 5; i++){
        const spike = Math.random() < .03 ? rnd(1.6, 3) : 1;
        this.frames.push(Math.min(38, 1000 / fps * rnd(.93, 1.08) * spike));
      }
      this.frames.splice(0, this.frames.length - FRAMES);
      this.fpsHist.push(fps);
      if (this.fpsHist.length > FPS_HISTORY) this.fpsHist.shift();
      v.fps = fps;
    }

    if (++this.pos >= TRACKS[this.track].dur) this.nextTrack();
    this.h5 = this.h5 >= 88 ? 6 : this.h5 + .01;
    this.sessions.forEach((s, i) => {
      s.sec++;
      if (i < 3 && --s.left <= 0){
        s.state = s.state === 'busy' ? pick(['idle', 'waiting']) : 'busy';
        s.sec = 0; s.left = rnd(15, 45);
      }
    });
    this.procs.forEach(p => p.w.next());
    this.q++; this.time++;
    this.last = v;
  }

  nextTrack(){ this.track = (this.track + 1) % TRACKS.length; this.pos = 0; }

  /// Снимок для страницы. player — играет ли музыка для виджета по условию.
  snapshot(lang, player){
    const t = TRACKS[this.track], order = {busy: 0, waiting: 1, idle: 2};
    const procs = this.procs.map(p => ({n: p.n[lang], i: null, c: p.w.value, m: p.m}));
    const reset = h => { const d = new Date(Date.now() + h * 36e5); d.setMinutes(0); return d; };
    const hm = d => d.toLocaleTimeString('en-GB', {hour: '2-digit', minute: '2-digit'});
    const locale = lang === 'ru' ? 'ru-RU' : 'en-GB', week = reset(58);
    const s = {
      ...this.last, 'cpu.name': 'Ryzen 7 7800X3D', 'gpu.name': 'GeForce RTX 4080', q: this.q,
      dimm: [this.ramTemp, this.ramTemp - 1.4],
      disks: [{l: 'C', free: 212, total: 931, temp: 44}, {l: 'D', free: 640, total: 1863, temp: 41}, {l: 'E', free: 96, total: 466, temp: 37}, {l: 'F', free: 1290, total: 3726, temp: 35}]
        .map((d, i) => { const [r, w] = this.w.disks[i].map((x, j) => [620, 210][j] / (i * 2 + 1) * x.value ** 4); return {...d, r, w, a: Math.min(100, (r + w) * (i * 2 + 1) / 8)}; }),
      weather: weather(lang),
      bats: [{k: 'headset', p: 64, c: false}, {k: 'mouse', p: 82, c: true}], batLow: 20,
      claude: {
        h5: this.h5, wk: this.wk, h5reset: hm(reset(3)),
        wkreset: week.toLocaleDateString(locale, {weekday: 'short'}) + ' ' + hm(week),
        sessions: [...this.sessions].sort((a, b) => order[a.state] - order[b.state] || a.sec - b.sec)
          .map(x => ({name: x.name[lang], state: x.state, min: Math.floor(x.sec / 60)})),
        count: this.sessions.length,
      },
      media: {app: lang === 'ru' ? 'Музыка' : 'Music', title: t.title[lang], artist: t.artist[lang], pos: this.pos, dur: t.dur, playing: true, cover: t.cover, color: t.color},
      procs: {cpu: [...procs].sort((a, b) => b.c - a.c), mem: [...procs].sort((a, b) => b.m - a.m)},
      active: {player},
      game: null, scene: 'idle', ft: this.frames, fpsh: this.fpsHist, fpsq: this.q,
    };
    if (this.game){
      const low = this.last.fps * .74;
      s.scene = 'game';
      s.game = {name: lang === 'ru' ? 'Демо' : 'Demo', min: 42 + Math.floor(this.time / 60) - HISTORY / 60, fps: this.last.fps, low, ft: 1000 / this.last.fps};
    }
    return {s, hist: this.hist};
  }
}

/// Прогноз от текущего часа: дневной ход температуры, дождь к вечеру и неделя вперёд.
function weather(lang){
  const now = new Date(), deg = h => 8.5 + 5 * Math.cos((h - 15) / 12 * Math.PI), day = h => h > 7 && h < 20;
  const rain = h => Math.round(Math.max(0, 80 - 22 * Math.abs(h - 19)));
  const hours = Array.from({length: 25}, (_, i) => {
    const h = (now.getHours() + i) % 24, p = rain(h);
    return {h: String(h).padStart(2, '0') + ':00', t: deg(h), i: p > 50 ? 'rain' : p > 10 ? 'cloudy' : h > 9 && h < 15 ? 'partly' : 'clear', d: day(h), p};
  });
  const week = [[4, 13, 'rain'], [5, 14, 'partly'], [7, 17, 'clear'], [9, 18, 'clear'], [8, 15, 'cloudy'], [6, 11, 'storm'], [3, 10, 'partly']];
  const date = i => { const d = new Date(now); d.setDate(d.getDate() + i); return d.toLocaleDateString('sv-SE'); };
  const h = now.getHours() + now.getMinutes() / 60;
  return {temp: deg(h), feels: deg(h) - 2, text: lang === 'ru' ? 'Переменная облачность' : 'Partly cloudy', icon: 'partly', day: day(h),
    city: lang === 'ru' ? 'Москва' : 'London', wind: 4, hum: 62, rise: '07:12', set: '19:48', hours,
    days: week.map(([lo, hi, i], n) => ({d: date(n), lo, hi, i}))};
}

const BEAT = .53, GLOW_BANDS = 4;
const bars = Array(EQ_BANDS).fill(20), hits = Array(EQ_BANDS).fill(0);
let last = 0, step = -1, glow = 45;

/// Удар с центром в полосе at: соседние полосы подскакивают слабее.
function hit(at, width, power){
  for (let i = 0; i < EQ_BANDS; i++)
    hits[i] = Math.max(hits[i], power * rnd(.75, 1) * Math.exp(-(((i - at) / width) ** 2)));
}

/// Кадр спектра: бочка на каждую долю, малый барабан через одну, тарелки и ноты между ними.
/// Полоса взлетает сразу и опадает плавно. От среднего нижних полос зависит яркость пятна за
/// плеером, поэтому оно меняется медленно, а сами полосы прыгают относительно него.
export function spectrum(t){
  const dt = clamp(t - last, 0, .1);
  last = t;
  const now = Math.floor(t / (BEAT / 4));
  if (now !== step){
    step = now;
    const part = now % 8;
    if (part % 4 === 0) hit(rnd(.5, 2.5), 1.8, 48);
    if (part === 4) hit(12, 5, 36);
    if (part % 2 === 0) hit(rnd(21, 26), 3, rnd(14, 28));
    if (Math.random() < .65) hit(rnd(4, 19), 1.3, rnd(18, 42));
  }
  for (let i = 0; i < EQ_BANDS; i++){
    const base = 34 - 22 * i / EQ_BANDS + Math.sin(t * .9 + i * .6) * 5;
    const goal = base + hits[i] + rnd(-2, 2);
    bars[i] += (goal - bars[i]) * (1 - Math.exp(-dt / (goal > bars[i] ? .025 : .09)));
    hits[i] *= Math.exp(-dt / .16);
  }
  const mean = bars.slice(0, GLOW_BANDS).reduce((s, v) => s + v, 0) / GLOW_BANDS;
  glow += (mean - glow) * (1 - Math.exp(-dt / .9));
  return bars.map((v, i) => Math.round(clamp(i < GLOW_BANDS ? v + glow - mean : v, 3, 100) * 10) / 10);
}
