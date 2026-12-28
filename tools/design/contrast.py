"""Checks every VisaryNotes theme against its contrast targets.

Usage: python3 tools/design/contrast.py [themes.json]
Exits with status 1 if any pair is below its minimum.

A theme has three surfaces, as WinUI 3 does: the page behind everything (base), what lies on it (card), and the
paper a document is read on. Text and controls are checked on each surface they appear on.
"""
import json
import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))


def rgb(h):
    h = h.lstrip('#')
    return [int(h[i:i + 2], 16) / 255 for i in (0, 2, 4)]


def linear(c):
    return c / 12.92 if c <= 0.04045 else ((c + 0.055) / 1.055) ** 2.4


def luminance(c):
    r, g, b = [linear(x) for x in c]
    return 0.2126 * r + 0.7152 * g + 0.0722 * b


def ratio(a, b):
    la, lb = luminance(a), luminance(b)
    return (max(la, lb) + 0.05) / (min(la, lb) + 0.05)


def check(name, theme):
    c = {k: rgb(v) for k, v in theme.items()}
    rows = []
    for surface in ('paper', 'base', 'card'):
        rows += [(f'ink on {surface}', ratio(c['ink'], c[surface]), 7),
                 (f'soft on {surface}', ratio(c['soft'], c[surface]), 4.5),
                 (f'accent text on {surface}', ratio(c['accentText'], c[surface]), 4.5),
                 (f'accent control on {surface}', ratio(c['accent'], c[surface]), 3),
                 (f'control outline on {surface}', ratio(c['line'], c[surface]), 3)]
    rows += [(f'{kind} label on card', ratio(c[kind], c['card']), 4.5) for kind in ('word', 'sheet', 'slides', 'pdf')]
    rows += [('ink on desk', ratio(c['ink'], c['desk']), 7),
             ('soft on desk', ratio(c['soft'], c['desk']), 4.5),
             ('text on accent', ratio(c['onAccent'], c['accent']), 4.5),
             ('ink on highlight', ratio(c['ink'], c['hl']), 7),
             ('ink on selection', ratio(c['ink'], c['sel']), 7)]
    ok = all(v >= m for _, v, m in rows)
    print(f"\n{name}: {'PASS' if ok else 'FAIL'}")
    for label, v, m in rows:
        print(f"  {label:28s} {v:5.2f} (min {m}) {'ok' if v >= m else 'LOW'}")
    return ok


if __name__ == '__main__':
    themes = json.load(open(sys.argv[1] if len(sys.argv) > 1 else os.path.join(HERE, 'themes.json')))
    sys.exit(0 if all([check(n, t) for n, t in themes.items()]) else 1)
