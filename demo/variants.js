// Варианты панели в листалке. Сетки повторяют Layout.cs, цвета — палитру WidgetOptions.cs.

const COLORS = {blue: '#3987e5', green: '#0ca30c', aqua: '#199e70', violet: '#9085e9', yellow: '#c98500',
  orange: '#d95926', magenta: '#d55181', red: '#e66767', white: '#f0efec', grey: '#c3c2b7'};
const DEFAULT = {cpu: 'blue', gpu: 'green', mem: 'violet', disks: 'yellow', claude: 'orange', net: 'aqua', player: 'white', fps: 'grey', procs: 'magenta'};

/// Настройки виджетов в том виде, в каком их шлёт программа (WidgetOptions.ForPage).
export function widgets(colors = {}, options = {}){
  const c = {...DEFAULT, ...colors};
  return Object.fromEntries(Object.keys(DEFAULT).map(id => [id, {
    color: COLORS[c[id]], hot: c[id] === 'yellow' ? '#e04848' : '#fab219',
    chart: {fps: 'ft', mem: 'ram'}[id] || 'load', chartMini: 'temp', warn: id === 'gpu' ? 83 : 85,
    secondary: true, model: true, axis: id === 'fps', axisMini: false, xaxis: true, bars: false,
    sort: 'cpu', max: id === 'fps' ? 40 : 0, vram: id === 'mem' ? COLORS[c.vram || c.gpu] : null,
    ...options[id],
  }]));
}

const SPAN = {wide: {F: 6, W: 3, S: 2}, tall: {F: 2, W: 2, S: 1}, strip: {F: 1, W: 1, S: 1}};

/// Сетка из строки мест, как в Layout.cs: размер и, если нужно, число рядов.
function grid(w, h, header, cols, rows, places, kind = 'wide'){
  return {w, h, header, cols, rows, places: places.split(' ').map(p => ({k: p[0], c: SPAN[kind][p[0]], r: +p[1] || 1, split: false}))};
}

export const VARIANTS = [
  {id: 'main', grid: grid(1920, 1080, 'top', 6, 2, 'W W S S S'), slots: ['cpu', 'gpu', 'mem', ['disks', 'player'], 'claude'],
    title: {ru: 'Основной экран', en: 'Main screen'},
    text: {ru: 'Железо, диски и лимиты Claude. Когда играет музыка, на место дисков встаёт плеер.',
      en: 'Hardware, storage and Claude limits. While music plays, the player takes the place of storage.'}},
  {id: 'game', game: true, grid: grid(1920, 1080, 'top', 6, 2, 'F S S S'), slots: ['fps', 'cpu', 'gpu', 'mem'],
    title: {ru: 'Игра', en: 'Game'},
    text: {ru: 'Панель переходит на этот экран при запуске игры: FPS, 1% low и время кадра.',
      en: 'The panel switches to this screen when a game starts: FPS, 1% low and frame time.'}},
  {id: 'player', grid: grid(1920, 1080, 'top', 6, 2, 'F W W'), slots: ['player', 'cpu', 'gpu'], colors: {cpu: 'violet', gpu: 'aqua'},
    title: {ru: 'Плеер', en: 'Player'},
    text: {ru: 'Обложка, трек и эквалайзер в цвете обложки.', en: 'Cover, track and an equalizer in the colour of the cover.'}},
  {id: 'six', grid: grid(1920, 1080, 'top', 6, 2, 'S S S S S S'), slots: ['cpu', 'gpu', 'net', 'mem', 'player', 'claude'],
    colors: {cpu: 'red', gpu: 'orange', mem: 'magenta', vram: 'orange', net: 'blue', claude: 'yellow'},
    title: {ru: 'Шесть малых', en: 'Six small'},
    text: {ru: 'Шесть малых виджетов. Цвет у каждого свой, из палитры.', en: 'Six small widgets, each with its own colour from the palette.'}},
  {id: 'claude', grid: grid(1920, 1080, 'top', 6, 2, 'F W W'), slots: ['claude', 'cpu', 'net'],
    title: {ru: 'Claude Code', en: 'Claude Code'},
    text: {ru: 'Лимиты на 5 часов и неделю, сессии и их состояние.', en: 'Limits for 5 hours and the week, sessions and their status.'}},
  {id: 'procs', grid: grid(1920, 1080, 'top', 6, 2, 'F S S S'), slots: ['procs', 'cpu', 'mem', 'net'], colors: {procs: 'blue', cpu: 'aqua'},
    title: {ru: 'Процессы', en: 'Processes'},
    text: {ru: 'Программы, которые больше всего занимают процессор и память.', en: 'Programs that use the most processor time and memory.'}},
  {id: 'big', grid: grid(2560, 1440, 'top', 8, 2, 'W W S S S S S'), slots: ['cpu', 'gpu', 'mem', 'disks', 'net', 'player', 'claude'],
    title: {ru: 'Большой экран', en: 'Large screen'},
    text: {ru: 'Сетка для монитора 2560×1440: семь виджетов.', en: 'A grid for a 2560×1440 monitor: seven widgets.'}},
  {id: 'portrait', grid: grid(1080, 1920, 'two', 2, 4, 'W W S S S S', 'tall'), slots: ['cpu', 'gpu', 'mem', 'disks', 'net', 'claude'],
    title: {ru: 'Вертикальный 9:16', en: 'Portrait 9:16'},
    text: {ru: 'Экран, повёрнутый вертикально.', en: 'A screen turned upright.'}},
  {id: 'bar', game: true, grid: grid(2450, 612, 'top', 8, 1, 'F S'), slots: ['fps', 'gpu'], colors: {fps: 'aqua'}, options: {fps: {bars: true}},
    title: {ru: 'Полоса 4:1', en: 'Bar 4:1'},
    text: {ru: 'Узкая полоса во время игры, время кадра столбиками.', en: 'A narrow bar during a game, frame time as bars.'}},
  {id: 'strip', grid: grid(612, 2450, 'stack', 1, 4, 'W2 S S', 'strip'), slots: ['cpu', 'gpu', 'player'],
    title: {ru: 'Полоса 1:4', en: 'Strip 1:4'},
    text: {ru: 'Та же полоса вертикально.', en: 'The same bar standing upright.'}},
];
