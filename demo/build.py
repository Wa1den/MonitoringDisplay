"""Собирает демо для GitHub Pages: python demo/build.py [папка], по умолчанию demo/out.

Страница панели и её подписи берутся из программы, копий в репозитории нет. Если разметка
панели изменилась и правка сборщика больше не ложится, сборка падает с объяснением.
"""
import json
import re
import shutil
import sys
from pathlib import Path

DEMO = Path(__file__).resolve().parent
ROOT = DEMO.parent
APP = ROOT / "src" / "MonitoringDisplay"
OUT = Path(sys.argv[1]).resolve() if len(sys.argv) > 1 else DEMO / "out"

# В программе страница говорит с WebView2, в демо — с листалкой вокруг кадра.
BRIDGE = """<script>
addEventListener('message', e => { if (e.source === parent) onMessage(e.data); });
parent.postMessage('ready', '*');
</script>
</body>"""


def swap(text: str, old: str, new: str) -> str:
    if text.count(old) != 1:
        sys.exit(f"Panel/index.html: ожидалось одно вхождение {old!r}, найдено {text.count(old)}")
    return text.replace(old, new)


def strings() -> dict:
    """Строки panel.* из таблицы Loc.cs на двух языках, без приставки."""
    source = (APP / "Text" / "Loc.cs").read_text(encoding="utf-8-sig")
    literal = r'"((?:[^"\\]|\\.)*)"'
    rows = re.findall(r'\("panel\.([\w.]+)",\s*' + literal + r",\s*" + literal + r"\)", source)
    if len(rows) < 30:
        sys.exit(f"Loc.cs: найдено всего {len(rows)} строк панели, формат таблицы изменился")
    text = lambda s: json.loads(f'"{s}"')
    return {"ru": {k: text(ru) for k, ru, _ in rows}, "en": {k: text(en) for k, _, en in rows}}


def main() -> None:
    (OUT / "panel").mkdir(parents=True, exist_ok=True)
    (OUT / "covers").mkdir(exist_ok=True)

    page = (APP / "Panel" / "index.html").read_text(encoding="utf-8-sig")
    page = swap(page, "'cover?k=' + m.cover", "m.cover")   # обложки демо — файлы, а не ответ программы
    page = swap(page, "</body>", BRIDGE)
    (OUT / "panel" / "index.html").write_text(page, encoding="utf-8", newline="\n")

    (OUT / "strings.js").write_text("window.PANEL_STRINGS = " + json.dumps(strings(), ensure_ascii=False) + ";\n", encoding="utf-8", newline="\n")
    for name in ("index.html", "demo.js", "sim.js", "variants.js"):
        shutil.copy(DEMO / name, OUT / name)
    for cover in (DEMO / "covers").glob("*.svg"):
        shutil.copy(cover, OUT / "covers" / cover.name)
    shutil.copy(APP / "Icon.ico", OUT / "icon.ico")
    shutil.copy(ROOT / "docs" / "panel-en.png", OUT / "preview.png")
    print(f"Демо собрано: {OUT}")


if __name__ == "__main__":
    main()
